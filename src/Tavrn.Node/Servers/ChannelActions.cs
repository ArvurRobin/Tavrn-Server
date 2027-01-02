using Tavrn.Node.Chat;
using Tavrn.Node.Files;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>What members do with channels.</summary>
internal static class ChannelActions
{
    // This keeps the list of channels below the size that one message can have.
    private const int MostChannels = 200;

    // 6 hours.
    private const uint LongestSlowMode = 21_600;

    public static Reply Create(ServerContext context, CreateChannelRequest request)
    {
        context.Require(Permission.Channels, PermissionLevels.ChannelsCreate);
        ServerContext.Require(
            request.Kind is ChannelKind.Text or ChannelKind.Voice or ChannelKind.Forum,
            ErrorCode.InvalidRequest);
        ServerLayout layout = context.Permissions.GetLayout(context.Connection, context.Server);
        ServerContext.Require(layout.ChannelCount < MostChannels, ErrorCode.TooMany);
        var channel = new Channel
        {
            ChannelId = (ulong)RandomId.Create(),
            Kind = request.Kind,
            Name = TidyName(request.Name),
            Topic = TidyTopic(request.Topic),
            CategoryId = CheckCategory(context, request.CategoryId),
            SlowModeSeconds = CheckSlowMode(request.SlowModeSeconds),
        };

        List<long> order = ChannelStore.ListIdsInCategory(context.Connection, context.Server, channel.CategoryId);
        ChannelStore.Add(context.Connection, context.Server, channel);
        ChannelStore.SetOrder(context.Connection, context.Server, [.. order, (long)channel.ChannelId]);
        RuleActions.AddFirst(context, layout, new RulePlace((long)channel.ChannelId), request.Rules);

        context.Log(LoggedAction.ChannelCreated, subject: channel.Name);
        context.FinishAccessChange();
        return new Reply { CreatedId = channel.ChannelId };
    }

    public static Reply Change(ServerContext context, ChangeChannelRequest request)
    {
        context.Require(Permission.Channels, PermissionLevels.ChannelsEdit);
        Channel channel = FindVisible(context, request.ChannelId);
        channel.Name = TidyName(request.Name);
        channel.Topic = TidyTopic(request.Topic);
        channel.SlowModeSeconds = CheckSlowMode(request.SlowModeSeconds);
        ulong oldCategory = channel.CategoryId;
        channel.CategoryId = CheckCategory(context, request.CategoryId);
        ServerLayout before = context.Permissions.GetLayout(context.Connection, context.Server);
        ChannelStore.Change(context.Connection, context.Server, channel);
        if (channel.CategoryId != oldCategory)
        {
            RuleActions.CheckMove(context, before, oldCategory, channel.CategoryId);
        }

        List<long> order = ChannelStore.ListIdsInCategory(context.Connection, context.Server, channel.CategoryId);
        Move(order, (long)channel.ChannelId, request.Position);
        ChannelStore.SetOrder(context.Connection, context.Server, order);

        // Another category can have other rules.
        context.Log(LoggedAction.ChannelChanged, subject: channel.Name);
        context.FinishAccessChange();
        return new Reply();
    }

    /// <summary>Gives a channel another thumbnail, or takes it away.</summary>
    public static Reply SetThumbnail(ServerContext context, SetChannelThumbnailRequest request)
    {
        context.Require(Permission.Channels, PermissionLevels.ChannelsEdit);
        Channel channel = FindVisible(context, request.ChannelId);
        UploadRow? upload = request.UploadId == 0 ? null : UploadActions.FindOwn(context, request.UploadId);
        ServerContext.Require(upload is null or { IsForThumbnail: true }, ErrorCode.InvalidRequest);
        ServerContext.Require(upload is null or { FileNumber: not null }, ErrorCode.UploadIncomplete);
        ThumbnailStore.RemoveOfChannel(context.Connection, context.Server, (long)channel.ChannelId);
        if (upload is not null)
        {
            ThumbnailStore.Add(context.Connection, context.Server, (long)channel.ChannelId, upload.Id);
        }

        context.Log(LoggedAction.ChannelChanged, subject: channel.Name);
        context.Announce(Events.EventKind.AccessChanged);
        return new Reply();
    }

    public static Reply Delete(ServerContext context, DeleteChannelRequest request)
    {
        context.Require(Permission.Channels, PermissionLevels.ChannelsCreate);
        Channel channel = FindVisible(context, request.ChannelId);
        ChannelStore.Remove(context.Connection, context.Server, (long)channel.ChannelId);
        MessageRemovals.AddChannel(context.Connection, context.Server, (long)channel.ChannelId);
        context.Log(LoggedAction.ChannelDeleted, subject: channel.Name);
        context.FinishAccessChange();
        return new Reply();
    }

    /// <summary>Puts one entry at another place of a list. Places behind the end count as the end.</summary>
    public static void Move(List<long> order, long entry, uint place)
    {
        order.Remove(entry);
        order.Insert((int)Math.Min(place, (uint)order.Count), entry);
    }

    /// <summary>Returns a channel, unless the member must not know that it exists.</summary>
    public static Channel FindVisible(ServerContext context, ulong id)
    {
        Channel? channel = context.Access.CanSee((long)id)
            ? ChannelStore.Find(context.Connection, context.Server, (long)id)
            : null;
        ServerContext.Require(channel is not null, ErrorCode.NotFound);
        return channel!;
    }

    public static string TidyName(string entered)
    {
        string? name = EnteredText.TidyName(entered);
        ServerContext.Require(name is not null, ErrorCode.InvalidText);
        return name!;
    }

    private static string TidyTopic(string entered)
    {
        string? topic = EnteredText.TidyText(entered, EnteredText.LongestTopic);
        ServerContext.Require(topic is not null, ErrorCode.InvalidText);
        return topic!;
    }

    private static uint CheckSlowMode(uint seconds)
    {
        ServerContext.Require(seconds <= LongestSlowMode, ErrorCode.InvalidRequest);
        return seconds;
    }

    private static ulong CheckCategory(ServerContext context, ulong category)
    {
        ServerContext.Require(
            category == 0
                || ChannelStore.ListCategories(context.Connection, context.Server)
                    .Exists(one => one.CategoryId == category),
            ErrorCode.NotFound);
        return category;
    }
}
