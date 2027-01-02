using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>
/// What members do with uploads through the live connection. The content comes separately, see
/// <see cref="UploadReceiver"/>.
/// </summary>
internal static class UploadActions
{
    // Enough for three messages full of files. Without a limit, someone could keep the whole storage occupied.
    private const int MostPerAccount = 30;

    private const long BytesPerMegabyte = 1024 * 1024;

    /// <summary>Announces a file and keeps storage free for it.</summary>
    public static Reply Start(ServerContext context, StartUploadRequest request)
    {
        long largest = CheckPurpose(context, request);
        string? name = EnteredText.TidyName(request.Name, FileRules.LongestName);
        ServerContext.Require(name is not null && !name.AsSpan().ContainsAny('/', '\\'), ErrorCode.InvalidText);
        ServerContext.Require(request.Size > 0, ErrorCode.InvalidRequest);
        ServerContext.Require(request.Size <= (ulong)largest, ErrorCode.FileTooLarge);
        ServerContext.Require(
            UploadStore.Count(context.Connection, context.Server, context.Account) < MostPerAccount,
            ErrorCode.TooMany);

        long size = (long)request.Size;
        CheckSpace(context, size);
        long id = RandomId.Create();
        long? channel = request.ChannelId == 0 ? null : (long)request.ChannelId;
        ItemKind kind = request.IsServerIcon ? UploadPurpose.Icon : request.ItemKind;
        var upload = new NewUpload(context.Account, channel, kind, name!, size);
        UploadStore.Add(context.Connection, context.Server, id, upload, context.Now);
        return new Reply { CreatedId = (ulong)id };
    }

    /// <summary>Deletes an own upload. The content that has arrived so far is removed soon afterwards.</summary>
    public static Reply Cancel(ServerContext context, CancelUploadRequest request)
    {
        UploadRow upload = FindOwn(context, request.UploadId);
        UploadStore.Remove(context.Connection, context.Server, upload.Id);
        return new Reply();
    }

    /// <summary>Returns an upload of the member, whether or not it is complete.</summary>
    public static UploadRow FindOwn(ServerContext context, ulong id)
    {
        UploadRow? upload = UploadStore.Find(context.Connection, context.Server, context.Account, (long)id);
        ServerContext.Require(upload is not null, ErrorCode.NotFound);
        return upload!;
    }

    /// <summary>Returns the uploads for a message, after checking that the member may send them there.</summary>
    public static List<UploadRow> CheckForMessage(ServerContext context, long channel, IReadOnlyList<ulong> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        context.RequireInChannel(channel, Permission.Files, PermissionLevels.FilesSend);
        ServerContext.Require(ids.Count <= FileRules.MostPerMessage, ErrorCode.TooMany);
        ServerContext.Require(ids.Distinct().Count() == ids.Count, ErrorCode.InvalidRequest);
        var uploads = new List<UploadRow>(ids.Count);
        foreach (ulong id in ids)
        {
            UploadRow upload = FindOwn(context, id);

            // Another channel can have stricter rules.
            ServerContext.Require(upload.Channel == channel, ErrorCode.NotFound);
            ServerContext.Require(upload.FileNumber is not null, ErrorCode.UploadIncomplete);
            uploads.Add(upload);
        }

        return uploads;
    }

    /// <summary>
    /// Checks whether copies of files fit into a channel. They need no space on the disk, but count for the Server,
    /// because they stay there when the originals are deleted.
    /// </summary>
    public static void CheckCopies(ServerContext context, long channel, List<Attachment> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        context.RequireInChannel(channel, Permission.Files, PermissionLevels.FilesSend);
        long largest = ReadLimit(context, ServerSetting.FileMegabytes);
        ServerContext.Require(files.TrueForAll(file => file.Size <= (ulong)largest), ErrorCode.FileTooLarge);
        CheckStorage(context, files.Sum(file => (long)file.Size));
    }

    /// <returns>How large the file may be, in bytes.</returns>
    private static long CheckPurpose(ServerContext context, StartUploadRequest request)
    {
        bool isForItem = request.ItemKind != ItemKind.Unspecified;
        bool isForMessage = request.ChannelId != 0;
        bool[] purposes = [isForItem, isForMessage, request.IsChannelThumbnail, request.IsServerIcon];
        ServerContext.Require(purposes.Count(isChosen => isChosen) == 1, ErrorCode.InvalidRequest);
        if (request.IsChannelThumbnail)
        {
            context.Require(Permission.Channels, PermissionLevels.ChannelsEdit);
            return ItemRules.SmallPicture.LargestBytes;
        }

        if (request.IsServerIcon)
        {
            context.Require(Permission.ServerSettings, PermissionLevels.ServerSettingsChange);
            return ItemRules.SmallPicture.LargestBytes;
        }

        if (isForItem)
        {
            context.Require(Permission.Repositories, PermissionLevels.RepositoriesAdd);
            ItemRules? rules = ItemRules.Find(request.ItemKind);
            ServerContext.Require(rules is not null, ErrorCode.InvalidRequest);
            return rules!.LargestBytes;
        }

        long channel = (long)request.ChannelId;
        context.RequireReadable(channel);
        context.RequireInChannel(channel, Permission.Files, PermissionLevels.FilesSend);
        return ReadLimit(context, ServerSetting.FileMegabytes);
    }

    private static void CheckStorage(ServerContext context, long size)
    {
        long stored = FileStore.ReadStoredBytes(context.Connection, context.Server);
        ServerContext.Require(
            stored + size <= ReadLimit(context, ServerSetting.StorageMegabytes),
            ErrorCode.StorageFull);
    }

    private static void CheckSpace(ServerContext context, long size)
    {
        CheckStorage(context, size);

        // What others have announced has to fit as well.
        long missing = UploadStore.CountMissingBytes(context.Connection);
        ServerContext.Require(context.Services.Files.HasRoomFor(missing + size), ErrorCode.NodeFull);
    }

    private static long ReadLimit(ServerContext context, ServerSetting setting)
    {
        return SettingStore.Read(context.Connection, context.Server, setting).Value * BytesPerMegabyte;
    }
}
