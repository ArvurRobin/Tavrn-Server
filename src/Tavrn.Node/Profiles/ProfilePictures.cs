using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Files;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Profiles;

/// <summary>
/// Receives and removes the profile pictures of people. They belong to no Server, so they come in one piece instead of
/// being announced like other files. That is possible because they are small.
/// </summary>
internal sealed class ProfilePictures
{
    private readonly Database _database;
    private readonly ContentFolder _folder;
    private readonly RunningUploads _running;
    private readonly MessageLimits _limits;

    public ProfilePictures(
        Database database,
        ContentFolder folder,
        RunningUploads running,
        MessageLimits limits)
    {
        _database = database;
        _folder = folder;
        _running = running;
        _limits = limits;
    }

    /// <summary>Replaces the picture of an account.</summary>
    /// <param name="account">Whose picture.</param>
    /// <param name="content">The file. Nothing behind the largest allowed size is read.</param>
    /// <param name="cancellationToken">Ends when the connection does.</param>
    /// <exception cref="RefusedException">It is no picture that fits, or there is no room for it.</exception>
    public async Task SetAsync(AccountId account, Stream content, CancellationToken cancellationToken)
    {
        CountChange(account);
        ServerContext.Require(_folder.HasRoomFor(ItemRules.SmallPicture.LargestBytes), ErrorCode.NodeFull);
        long picture = RandomId.Create();

        // Also tells the clean-up that the file is still needed.
        using RunningUpload? running = await _running.TryBeginAsync(account, picture, cancellationToken);
        if (running is null)
        {
            throw new RefusedException(ErrorCode.TryAgain, TimeSpan.FromSeconds(1));
        }

        string path = _folder.PathOfUpload(picture);
        try
        {
            await SaveAsync(path, await ReadAsync(content, cancellationToken), account, picture);
        }
        finally
        {
            // Only still there if it was refused.
            File.Delete(path);
        }
    }

    /// <summary>Removes the picture. It is fine if there is none.</summary>
    /// <exception cref="RefusedException">It was changed too often.</exception>
    public async Task RemoveAsync(AccountId account, CancellationToken cancellationToken)
    {
        CountChange(account);
        await _database.WriteAsync(
            connection =>
            {
                if (ProfileStore.RemovePicture(connection, account))
                {
                    ProfileActions.AnnouncePicture(connection, account);
                }

                return true;
            },
            cancellationToken);
    }

    /// <summary>Each change is told to everyone on the same Servers, so it counts like a message.</summary>
    private void CountChange(AccountId account)
    {
        TimeSpan wait = _limits.Count(account);
        if (wait > TimeSpan.Zero)
        {
            throw new RefusedException(ErrorCode.TryAgain, wait);
        }
    }

    private static async Task<byte[]> ReadAsync(Stream content, CancellationToken cancellationToken)
    {
        int largest = (int)ItemRules.SmallPicture.LargestBytes;
        using var buffer = new MemoryStream();
        byte[] piece = new byte[16 * 1024];
        int length;
        while ((length = await content.ReadAsync(piece, cancellationToken)) > 0)
        {
            ServerContext.Require(buffer.Length + length <= largest, ErrorCode.FileTooLarge);
            buffer.Write(piece, 0, length);
        }

        return buffer.ToArray();
    }

    private async Task SaveAsync(string path, byte[] content, AccountId account, long picture)
    {
        FileFacts facts = Write(path, content);
        bool isAllowed = facts.IsPicture && ItemRules.SmallPicture.Fits(facts.Width, facts.Height);
        ServerContext.Require(isAllowed, ErrorCode.WrongFileType);
        byte[] hash = SHA256.HashData(content);

        // The file moves within the change, for the same reasons as in UploadReceiver.
        await _database.WriteAsync(
            connection =>
            {
                long file = FileStore.FindOrAdd(connection, hash, content.Length);
                ProfileStore.RemovePicture(connection, account);
                ProfileStore.AddPicture(connection, account, picture, file, facts.Type);
                ProfileActions.AnnouncePicture(connection, account);
                _folder.Keep(path, hash);
                return true;
            },
            CancellationToken.None);
    }

    private static FileFacts Write(string path, byte[] content)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite);
        RandomAccess.Write(file, content, fileOffset: 0);
        RandomAccess.FlushToDisk(file);
        return ContentInspector.Inspect(file);
    }
}
