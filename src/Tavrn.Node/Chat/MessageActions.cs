using Tavrn.Node.Events;
using Tavrn.Node.Files;
using Tavrn.Node.Reports;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>What members do with messages: send, edit, delete, read and pin.</summary>
internal static class MessageActions
{
    private const int MessagesPerPage = 50;
    private const int PinsPerPage = 50;

    /// <summary>Saves a message and tells everyone who can read the channel.</summary>
    public static Reply Send(ServerContext context, SendMessageRequest request)
    {
        Place place = FindPlaceForNew(context, request.ChannelId, request.ThreadId);
        SlowModeRule.Require(context, place);
        long id = Add(context, place, request);
        SlowModeRule.Note(context, place);
        return new Reply { CreatedId = (ulong)id };
    }

    /// <summary>Returns a channel or thread where the member can add messages. What kind of them comes later.</summary>
    public static Place FindPlaceForNew(ServerContext context, ulong channel, ulong thread)
    {
        Place place = FindPlace(context, channel, thread);

        // Nobody would find a message there that belongs to no post.
        ServerContext.Require(place.Thread != 0 || !context.Access.IsForum(place.Channel), ErrorCode.InvalidRequest);
        if (place.Thread != 0)
        {
            context.RequireInChannel(
                place.Channel,
                Permission.ThreadsAndPolls,
                PermissionLevels.ThreadsAndPollsTakePart);
            PostActions.RequireOpen(context, place.Thread);
        }

        return place;
    }

    /// <summary>Saves a message in a place that the member can read, and where this kind of message belongs.</summary>
    /// <param name="context">Who sends it.</param>
    /// <param name="place">Where it goes.</param>
    /// <param name="request">The message. The place that it names is not looked at.</param>
    /// <param name="canBeEmpty">Whether it makes sense without any content.</param>
    /// <returns>The number of the message.</returns>
    /// <exception cref="RefusedException">The member may not send it, or something about it is wrong.</exception>
    public static long Add(ServerContext context, Place place, SendMessageRequest request, bool canBeEmpty = false)
    {
        CheckedMessage content = Check(context, place, request, canBeEmpty);
        context.CountMessage();
        var message = new NewMessage(
            place,
            context.Account,
            content.Text,
            content.ReplyTo,
            context.Now,
            content.Uploads.Count,
            content.Item);
        long id = MessageStore.Add(context.Connection, context.Server, message);
        Mentions.Set(context, id, place, content.Mentions, isNew: true);
        if (content.Poll is not null)
        {
            PollStore.Add(context.Connection, context.Server, id, content.Poll);
        }

        for (int i = 0; i < content.Uploads.Count; i++)
        {
            AttachmentStore.Add(context.Connection, context.Server, id, i, content.Uploads[i].Id);
        }

        Finish(context, place, id);
        return id;
    }

    /// <summary>Checks a message without saving it.</summary>
    /// <param name="context">Who sends it.</param>
    /// <param name="place">Where it goes.</param>
    /// <param name="request">The message. The place that it names is not looked at.</param>
    /// <param name="canBeEmpty">Whether it makes sense without any content.</param>
    /// <exception cref="RefusedException">The member may not send it, or something about it is wrong.</exception>
    public static CheckedMessage Check(
        ServerContext context,
        Place place,
        SendMessageRequest request,
        bool canBeEmpty = false)
    {
        context.RequireInChannel(place.Channel, Permission.Messages, PermissionLevels.MessagesSend);
        List<UploadRow> uploads = UploadActions.CheckForMessage(context, place.Channel, request.UploadIds);
        RepositoryItem? item = CheckItem(context, place.Channel, (long)request.ItemId);

        // The text of a poll is its question.
        bool needsText = (uploads.Count == 0 && item is null && !canBeEmpty) || request.Poll is not null;
        string text = CheckText(context, request.Text, needsText);
        Poll? poll = request.Poll is null ? null : PollActions.Check(context, place, request.Poll);
        IReadOnlyCollection<Mention> mentions = Mentions.Find(context, place.Channel, text);
        long? replyTo = CheckReply(context, place, request.ReplyToId);
        CustomEmojis.UseAll(context, place.Channel, text);
        return new CheckedMessage(text, uploads, (long?)item?.ItemId, poll, mentions, replyTo);
    }

    /// <summary>Tells everyone about a message that was just saved.</summary>
    public static void Finish(ServerContext context, Place place, long message)
    {
        // Nobody has to read the own messages, and whoever answers has seen what was there before.
        ReadMarkerStore.Set(context.Connection, context.Server, context.Account, place, message);
        context.Announce(EventKind.MessageChanged, message);
    }

    public static Reply Edit(ServerContext context, EditMessageRequest request)
    {
        MessageRow message = FindReadable(context, request.MessageId);
        ServerContext.Require(message.Author == context.Account, ErrorCode.NotAllowed);
        context.RequireInChannel(message.Place.Channel, Permission.Messages, PermissionLevels.MessagesSend);

        // Otherwise, it would look as if someone else had written that.
        ServerContext.Require(message.ForwardedAt is null, ErrorCode.NotAllowed);

        // People have voted on the question as it was.
        ServerContext.Require(
            PollStore.Find(context.Connection, context.Server, message.Id) is null,
            ErrorCode.NotAllowed);
        string text = CheckText(context, request.Text, message.NeedsText);
        if (text == message.Text)
        {
            return new Reply();
        }

        IReadOnlyCollection<Mention> mentions = Mentions.Find(context, message.Place.Channel, text);
        CustomEmojis.UseAll(context, message.Place.Channel, text);
        context.CountMessage();
        MessageStore.Edit(context.Connection, context.Server, message.Id, text, context.Now);
        Mentions.Set(context, message.Id, message.Place, mentions, isNew: false);
        context.Announce(EventKind.MessageChanged, message.Id);
        return new Reply();
    }

    /// <summary>Deletes a message. Everyone can do that with the own ones, also during a time-out.</summary>
    public static Reply Delete(ServerContext context, DeleteMessageRequest request)
    {
        MessageRow message = FindReadable(context, request.MessageId);
        if (message.Author != context.Account)
        {
            context.RequireInChannel(
                message.Place.Channel,
                Permission.ModerateMessages,
                PermissionLevels.ModerateMessagesDelete);
            string? reason = EnteredText.TidyReason(request.Reason);
            ServerContext.Require(reason is not null, ErrorCode.InvalidReason);
            string channel = FindChannelName(context, message.Place.Channel);
            Notices.Add(
                context.Connection,
                message.Author,
                new NewNotice(NoticeKind.MessageDeleted, context.Server, channel, reason!),
                context.Now);
            context.Log(LoggedAction.MessageDeleted, message.Author, channel, reason!);
        }

        MessageStore.Delete(context.Connection, context.Server, message.Id);
        context.Announce(EventKind.MessageChanged, message.Id);
        return new Reply();
    }

    public static Reply Load(ServerContext context, LoadMessagesRequest request)
    {
        Place place = FindPlace(context, request.ChannelId, request.ThreadId);
        ServerContext.Require(
            request.BeforeMessageId == 0 || request.AfterMessageId == 0,
            ErrorCode.InvalidRequest);
        bool isAfter = request.AfterMessageId != 0;
        MessagePage page = MessageReader.ReadPage(
            context.Connection,
            context.Server,
            context.Account,
            place,
            isAfter ? (long)request.AfterMessageId : ReadLimit(request.BeforeMessageId),
            isAfter,
            MessagesPerPage);
        return new Reply { MessagePage = page };
    }

    public static Reply Pin(ServerContext context, PinMessageRequest request)
    {
        MessageRow message = FindReadable(context, request.MessageId);
        context.RequireInChannel(
            message.Place.Channel,
            Permission.ModerateMessages,
            PermissionLevels.ModerateMessagesPin);
        if (message.IsPinned == request.IsPinned)
        {
            return new Reply();
        }

        if (request.IsPinned)
        {
            RequireRoomForPin(context, MessageStore.CountPins(context.Connection, context.Server, message.Place));
        }

        MessageStore.SetPin(
            context.Connection,
            context.Server,
            message.Id,
            request.IsPinned ? context.Now : null);
        context.Announce(EventKind.MessageChanged, message.Id);
        return new Reply();
    }

    public static Reply LoadPins(ServerContext context, LoadPinsRequest request)
    {
        Place place = FindPlace(context, request.ChannelId, request.ThreadId);
        MessagePage page = MessageReader.ReadPinned(
            context.Connection,
            context.Server,
            context.Account,
            place,
            ReadLimit(request.BeforeMessageId),
            PinsPerPage);
        return new Reply { MessagePage = page };
    }

    /// <summary>Ends the request with an error if nothing more can be pinned in the same place.</summary>
    /// <param name="context">Who wants to pin something.</param>
    /// <param name="pinned">How much is pinned there already.</param>
    public static void RequireRoomForPin(ServerContext context, long pinned)
    {
        long most = SettingStore.Read(context.Connection, context.Server, ServerSetting.Pins).Value;
        ServerContext.Require(pinned < most, ErrorCode.TooMany);
    }

    /// <summary>Returns a channel or thread, unless the member cannot read it.</summary>
    public static Place FindPlace(ServerContext context, ulong channel, ulong thread)
    {
        context.RequireReadable((long)channel);
        if (thread != 0)
        {
            ThreadRow? row = ThreadStore.Find(context.Connection, context.Server, (long)thread);
            ServerContext.Require(row is not null && row.Channel == (long)channel, ErrorCode.NotFound);
        }

        return new Place((long)channel, (long)thread);
    }

    /// <summary>Returns a message that is not deleted, unless the member cannot read it.</summary>
    public static MessageRow FindReadable(ServerContext context, ulong id)
    {
        MessageRow? message = MessageStore.Find(context.Connection, context.Server, (long)id);
        ServerContext.Require(message is not null, ErrorCode.NotFound);
        context.RequireReadable(message!.Place.Channel);
        return message;
    }

    public static string FindChannelName(ServerContext context, long channel)
    {
        return ChannelStore.Find(context.Connection, context.Server, channel)?.Name ?? "";
    }

    /// <summary>Turns "before this message" into a number, where 0 stands for the newest messages.</summary>
    public static long ReadLimit(ulong before)
    {
        return before is 0 or > long.MaxValue ? long.MaxValue : (long)before;
    }

    /// <summary>Returns the sticker or GIF of a new message, or nothing if it has none.</summary>
    private static RepositoryItem? CheckItem(ServerContext context, long channel, long id)
    {
        if (id == 0)
        {
            return null;
        }

        context.RequireInChannel(channel, Permission.Expressions, PermissionLevels.ExpressionsUse);
        RepositoryItem? item = ItemActions.FindForUse(context, id);
        ServerContext.Require(item is not null, ErrorCode.NotFound);
        ServerContext.Require(item!.Kind is ItemKind.Sticker or ItemKind.Gif, ErrorCode.InvalidRequest);
        ItemActions.NoteUse(context, item);
        return item;
    }

    public static string CheckText(ServerContext context, string entered, bool isNeeded)
    {
        if (!isNeeded && string.IsNullOrWhiteSpace(entered))
        {
            return "";
        }

        long longest = SettingStore.Read(context.Connection, context.Server, ServerSetting.MessageCharacters).Value;
        string? text = EnteredText.TidyMessage(entered, longest);
        ServerContext.Require(text is not null, ErrorCode.InvalidText);
        return text!;
    }

    private static long? CheckReply(ServerContext context, Place place, ulong replyTo)
    {
        if (replyTo == 0)
        {
            return null;
        }

        MessageRow? answered = MessageStore.Find(context.Connection, context.Server, (long)replyTo);
        ServerContext.Require(answered is not null && answered.Place == place, ErrorCode.NotFound);
        return answered!.Id;
    }
}
