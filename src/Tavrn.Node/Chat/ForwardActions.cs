using Tavrn.Node.Files;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>Copies messages to other places, also on other Servers of the Node.</summary>
internal static class ForwardActions
{
    /// <summary>Forwards a message that the member can read.</summary>
    public static Reply Forward(ServerContext context, ForwardMessageRequest request)
    {
        ServerContext source = FindSource(context, request);
        MessageRow original = MessageActions.FindReadable(source, request.SourceMessageId);
        ServerContext.Require(
            PollStore.Find(source.Connection, source.Server, original.Id) is null,
            ErrorCode.InvalidRequest);

        Place place = MessageActions.FindPlaceForNew(context, request.ChannelId, request.ThreadId);
        SlowModeRule.Require(context, place);
        context.RequireInChannel(place.Channel, Permission.Messages, PermissionLevels.MessagesSend);
        string text = MessageActions.CheckText(context, original.Text, isNeeded: false);
        List<Attachment> files = AttachmentStore.List(source.Connection, source.Server, original.Id);
        UploadActions.CheckCopies(context, place.Channel, files);
        long? item = UseItem(context, place.Channel, original.Item);
        CustomEmojis.UseAll(context, place.Channel, text);
        context.CountMessage();

        // Whoever forwards something again does not hide how old it is.
        var copy = new NewMessage(
            place,
            context.Account,
            text,
            ReplyTo: null,
            context.Now,
            files.Count,
            item,
            original.ForwardedAt ?? original.SentAt);
        long id = MessageStore.Add(context.Connection, context.Server, copy);
        foreach (Attachment file in files)
        {
            AttachmentStore.Copy(context.Connection, source.Server, (long)file.FileId, context.Server, id);
        }

        NoteSource(context, source, original, id);
        MessageActions.Finish(context, place, id);
        SlowModeRule.Note(context, place);
        return new Reply { CreatedId = (ulong)id };
    }

    /// <summary>Returns the same person on the Server of the original, with the rights that count there.</summary>
    private static ServerContext FindSource(ServerContext context, ForwardMessageRequest request)
    {
        if (request.SourceServerId.IsEmpty)
        {
            return context;
        }

        ServerContext.Require(
            ServerId.TryRead(request.SourceServerId.Span, out ServerId id),
            ErrorCode.InvalidRequest);
        ServerRow? server = ServerStore.Find(context.Connection, id);
        MemberAccess? access = server is null or { IsDeleted: true } or { IsSuspended: true }
            ? null
            : context.Permissions.Find(context.Connection, server.Number, context.Account);
        ServerContext.Require(access is not null, ErrorCode.NotFound);
        return context with { Row = server!, Access = access! };
    }

    private static long? UseItem(ServerContext context, long channel, long? id)
    {
        if (id is null)
        {
            return null;
        }

        context.RequireInChannel(channel, Permission.Expressions, PermissionLevels.ExpressionsUse);
        RepositoryItem? item = ItemActions.FindForUse(context, id.Value);

        // It was deleted in the meantime, or is hidden on this Server.
        ServerContext.Require(item is not null, ErrorCode.NotFound);
        ItemActions.NoteUse(context, item!);
        return id;
    }

    /// <summary>
    /// Remembers where the original is. Nobody learns of another Server that way, because its members may not want to
    /// be found.
    /// </summary>
    private static void NoteSource(ServerContext context, ServerContext source, MessageRow original, long copy)
    {
        if (source.Server != context.Server)
        {
            return;
        }

        if (original.ForwardedAt is null)
        {
            ForwardStore.Add(context.Connection, context.Server, copy, original.Id, original.Place);
        }
        else if (ForwardStore.Find(context.Connection, context.Server, original.Id) is (long first, Place place))
        {
            ForwardStore.Add(context.Connection, context.Server, copy, first, place);
        }
    }
}
