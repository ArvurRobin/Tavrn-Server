using Tavrn.Node.Chat;
using Tavrn.Node.Events;
using Tavrn.Node.Files;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>What members do with messages that the Node sends later. Nobody else knows about them until then.</summary>
internal static class ScheduleActions
{
    private const int MostPerServer = 50;

    private static readonly TimeSpan s_longestWait = TimeSpan.FromDays(30);

    /// <summary>
    /// Keeps a message for later. It is checked like one that is sent now, so that mistakes show while the person is
    /// still there.
    /// </summary>
    public static Reply Add(ServerContext context, ScheduleMessageRequest request)
    {
        SendMessageRequest? message = request.Message;
        ServerContext.Require(message is { Poll: null }, ErrorCode.InvalidRequest);
        long latest = (context.Time + s_longestWait).ToUnixTimeMilliseconds();
        ServerContext.Require(
            request.SendAtMs > (ulong)context.Now && request.SendAtMs <= (ulong)latest,
            ErrorCode.InvalidRequest);
        ServerContext.Require(
            ScheduledStore.Count(context.Connection, context.Server, context.Account) < MostPerServer,
            ErrorCode.TooMany);

        Place place = MessageActions.FindPlaceForNew(context, message!.ChannelId, message.ThreadId);
        CheckedMessage content = MessageActions.Check(context, place, message);
        long sendAt = (long)request.SendAtMs;
        foreach (UploadRow upload in content.Uploads)
        {
            UploadStore.Keep(context.Connection, context.Server, upload.Id, sendAt);
        }

        long id = ScheduledStore.Add(context.Connection, context.Server, context.Account, message, sendAt);
        Announce(context);
        return new Reply { CreatedId = (ulong)id };
    }

    public static Reply List(ServerContext context)
    {
        IEnumerable<ScheduledMessage> messages =
            ScheduledStore.List(context.Connection, context.Server, context.Account)
                .Select(row => Describe(context, row));
        return new Reply { ScheduledMessageList = new ScheduledMessageList { Messages = { messages } } };
    }

    /// <summary>Deletes a scheduled message together with its files.</summary>
    public static Reply Cancel(ServerContext context, CancelScheduledMessageRequest request)
    {
        ScheduledRow row = FindOwn(context, (long)request.ScheduledId);
        foreach (ulong upload in row.Message.UploadIds)
        {
            if (FindUpload(context, upload) is not null)
            {
                UploadStore.Remove(context.Connection, context.Server, (long)upload);
            }
        }

        ScheduledStore.Remove(context.Connection, context.Server, context.Account, row.Id);
        Announce(context);
        return new Reply();
    }

    /// <summary>Sends a message whose time has come. From then on, it is one like all others.</summary>
    /// <exception cref="RefusedException">The member may not send it any more, or not at the moment.</exception>
    public static Reply Send(ServerContext context, long scheduled)
    {
        ScheduledRow row = FindOwn(context, scheduled);
        Reply reply = MessageActions.Send(context, row.Message);
        ScheduledStore.Remove(context.Connection, context.Server, context.Account, row.Id);
        Announce(context);
        return reply;
    }

    private static ScheduledRow FindOwn(ServerContext context, long scheduled)
    {
        ScheduledRow? row = ScheduledStore.Find(context.Connection, context.Server, context.Account, scheduled);
        ServerContext.Require(row is not null, ErrorCode.NotFound);
        return row!;
    }

    private static UploadRow? FindUpload(ServerContext context, ulong upload)
    {
        return UploadStore.Find(context.Connection, context.Server, context.Account, (long)upload);
    }

    private static ScheduledMessage Describe(ServerContext context, ScheduledRow row)
    {
        IEnumerable<Attachment> files = row.Message.UploadIds
            .Select(upload => FindUpload(context, upload))
            .OfType<UploadRow>()
            .Select(upload => new Attachment
            {
                FileId = (ulong)upload.Id,
                Name = upload.Name,
                Size = (ulong)upload.Size,
                MediaType = MediaTypes.GetName(upload.Facts.Type),
                Width = (uint)upload.Facts.Width,
                Height = (uint)upload.Facts.Height,
            });
        return new ScheduledMessage
        {
            ScheduledId = (ulong)row.Id,
            Message = row.Message,
            SendAtMs = (ulong)row.SendAt,
            Error = row.Error,
            IsHeld = row.IsHeld,
            Attachments = { files },
        };
    }

    private static void Announce(ServerContext context)
    {
        EventLog.AddForMember(
            context.Connection,
            EventKind.ScheduledMessagesChanged,
            context.Server,
            context.Account);
    }
}
