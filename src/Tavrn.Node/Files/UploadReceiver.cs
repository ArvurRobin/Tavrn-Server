using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>
/// Receives the content of announced uploads. It goes to the disk in small pieces, so a file never lies in the memory
/// as a whole, and what has arrived stays there when the connection breaks.
/// </summary>
internal sealed class UploadReceiver
{
    private const int PieceBytes = 64 * 1024;

    private readonly Database _database;
    private readonly ServerRequests _servers;
    private readonly ContentFolder _folder;
    private readonly RunningUploads _running;

    public UploadReceiver(
        Database database,
        ServerRequests servers,
        ContentFolder folder,
        RunningUploads running)
    {
        _database = database;
        _servers = servers;
        _folder = folder;
        _running = running;
    }

    /// <summary>Returns how much of an upload the Node has, so that the app can continue from there.</summary>
    /// <exception cref="RefusedException">There is no such upload of this account.</exception>
    public async Task<long> ReadOffsetAsync(
        AccountId account,
        ServerId server,
        ulong upload,
        CancellationToken cancellationToken)
    {
        (_, UploadRow row) = await FindAsync(account, server, upload, cancellationToken);
        var file = new FileInfo(_folder.PathOfUpload(row.Id));
        return row.FileNumber is not null ? row.Size : file.Exists ? file.Length : 0;
    }

    /// <summary>Receives a part, or everything.</summary>
    /// <param name="account">Who sends it.</param>
    /// <param name="server">Where the upload was announced.</param>
    /// <param name="upload">Which upload.</param>
    /// <param name="offset">The first byte of the part.</param>
    /// <param name="limitLength">Is told how long the rest of the file is, before the first byte is read.</param>
    /// <param name="content">The part itself.</param>
    /// <param name="cancellationToken">Ends when the connection does.</param>
    /// <exception cref="RefusedException">The member may not send it, or it is not what was announced.</exception>
    /// <exception cref="OperationCanceledException">The app has continued on another connection.</exception>
    public async Task<ReceivedPart> ReceiveAsync(
        AccountId account,
        ServerId server,
        ulong upload,
        long offset,
        Action<long> limitLength,
        Stream content,
        CancellationToken cancellationToken)
    {
        // Checked first, so that nobody can stop the upload of someone else.
        await FindAsync(account, server, upload, cancellationToken);
        using RunningUpload? running = await _running.TryBeginAsync(account, (long)upload, cancellationToken);
        if (running is null)
        {
            throw new RefusedException(ErrorCode.TryAgain, TimeSpan.FromSeconds(1));
        }

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, running.Stopped);
        (ServerNumber number, UploadRow row) = await FindAsync(account, server, upload, ending.Token);
        if (row.FileNumber is not null)
        {
            return new ReceivedPart(row.Size, IsConflict: offset != row.Size);
        }

        using SafeFileHandle file = Open(_folder.PathOfUpload(row.Id));
        long arrived = RandomAccess.GetLength(file);
        if (arrived != offset)
        {
            return new ReceivedPart(arrived, IsConflict: true);
        }

        ServerContext.Require(_folder.HasRoomFor(row.Size - offset), ErrorCode.NodeFull);
        limitLength(row.Size - offset);

        // A file that arrives at once is hashed on the way. Otherwise it is read again at the end, but only then:
        // someone who sends it byte by byte would else let the Node read it thousands of times.
        using IncrementalHash? hash = offset == 0 ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        arrived = await WriteAsync(file, offset, row.Size, content, hash, ending.Token);
        if (arrived == row.Size)
        {
            // Goes on if the app is gone now, because everything is here.
            await FinishAsync(number, row, file, hash?.GetHashAndReset());
        }

        return new ReceivedPart(arrived);
    }

    private Task<(ServerNumber Server, UploadRow Upload)> FindAsync(
        AccountId account,
        ServerId server,
        ulong upload,
        CancellationToken cancellationToken)
    {
        return _servers.ReadAsync(
            account,
            server,
            context => (context.Server, UploadActions.FindOwn(context, upload)),
            cancellationToken);
    }

    private static SafeFileHandle Open(string path)
    {
        // Deleting works also while it is open, which Windows would otherwise refuse.
        return File.OpenHandle(
            path,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete,
            FileOptions.Asynchronous);
    }

    /// <returns>How much of the file is there now.</returns>
    private static async Task<long> WriteAsync(
        SafeFileHandle file,
        long offset,
        long size,
        Stream content,
        IncrementalHash? hash,
        CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PieceBytes);
        try
        {
            while (offset < size)
            {
                // Waits for a whole piece, because many small ones would need more work from the disk.
                Memory<byte> piece = buffer.AsMemory(0, (int)Math.Min(PieceBytes, size - offset));
                int length = await content.ReadAtLeastAsync(
                    piece,
                    piece.Length,
                    throwOnEndOfStream: false,
                    cancellationToken);
                hash?.AppendData(piece.Span[..length]);
                await RandomAccess.WriteAsync(file, piece[..length], offset, cancellationToken);
                offset += length;
                if (length < piece.Length)
                {
                    break;
                }
            }

            return offset;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task FinishAsync(
        ServerNumber server,
        UploadRow upload,
        SafeFileHandle file,
        byte[]? hash)
    {
        // Waiting for the disk would otherwise block a thread that answers requests.
        (FileFacts facts, byte[] finalHash) = await Task.Factory.StartNew(
            () =>
            {
                RandomAccess.FlushToDisk(file);
                return (ContentInspector.Inspect(file), hash ?? ComputeHash(file));
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        // Windows renames no open files.
        file.Dispose();
        if (!IsAllowed(upload, facts))
        {
            await _database.WriteAsync(connection => Remove(connection, server, upload), CancellationToken.None);
            throw new RefusedException(ErrorCode.WrongFileType);
        }

        // The file moves within the change. So nothing can delete the same content in between, and if the change
        // fails, the file is at most one that nobody knows, which the daily clean-up removes.
        bool isKept = await _database.WriteAsync(
            connection =>
            {
                long number = FileStore.FindOrAdd(connection, finalHash, upload.Size);
                if (!UploadStore.Finish(connection, server, upload.Id, number, facts))
                {
                    return false;
                }

                _folder.Keep(_folder.PathOfUpload(upload.Id), finalHash);
                return true;
            },
            CancellationToken.None);
        ServerContext.Require(isKept, ErrorCode.NotFound);
    }

    /// <summary>Messages can have any files, but everything else must be a picture that fits.</summary>
    private static bool IsAllowed(UploadRow upload, FileFacts facts)
    {
        if (upload.Channel is not null)
        {
            return true;
        }

        bool hasRightType = upload.ItemKind == ItemKind.Gif
            ? facts.Type is MediaType.Gif or MediaType.WebP
            : facts.IsPicture;
        ItemRules rules = upload.IsForItem ? ItemRules.Find(upload.ItemKind)! : ItemRules.SmallPicture;
        return hasRightType && rules.Fits(facts.Width, facts.Height);
    }

    private static bool Remove(SqliteConnection connection, ServerNumber server, UploadRow upload)
    {
        UploadStore.Remove(connection, server, upload.Id);
        return true;
    }

    private static byte[] ComputeHash(SafeFileHandle file)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PieceBytes);
        try
        {
            long offset = 0;
            int length;
            while ((length = RandomAccess.Read(file, buffer, offset)) > 0)
            {
                hash.AppendData(buffer, 0, length);
                offset += length;
            }

            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
