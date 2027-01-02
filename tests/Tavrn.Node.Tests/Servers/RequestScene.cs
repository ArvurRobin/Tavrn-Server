using Google.Protobuf;
using Tavrn.Node.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Content = Tavrn.Protocol.Messages.Request.ContentOneofCase;

namespace Tavrn.Node.Tests.Servers;

/// <summary>
/// A Server with one of everything that requests can name, and a valid request of every kind about it. New kinds of
/// requests must be added here, otherwise the tests that go through all of them fail.
/// </summary>
internal sealed class RequestScene
{
    private readonly TestServers _test;
    private readonly ByteString _server;
    private readonly AccountId _owner;

    public RequestScene(TestServers test, ByteString server, AccountId owner)
    {
        _test = test;
        _server = server;
        _owner = owner;
    }

    public AccountId Member { get; private set; }

    /// <summary>What a request needs beside being a member, and nothing if every member may do it.</summary>
    public static (Permission Permission, int Level)? FindNeeded(Content content)
    {
        return content switch
        {
            Content.LoadServer or Content.LeaveServer or Content.ListMembers or Content.LoadProfile => null,

            // Only the Owner can do these, whatever else someone may do.
            Content.DeleteServer or Content.RestoreServer or Content.HandOverServer => null,

            Content.ReadSettings => (Permission.ServerSettings, PermissionLevels.ServerSettingsView),
            Content.ChangeServer or Content.ChangeSetting or Content.SetServerIcon =>
                (Permission.ServerSettings, PermissionLevels.ServerSettingsChange),
            Content.ReadActionLog => (Permission.ActionLog, PermissionLevels.ActionLogView),

            Content.CreateInvite or Content.ListInvites or Content.CancelInvite =>
                (Permission.AddingMembers, PermissionLevels.AddingMembersInvite),
            Content.ListApplications or Content.AnswerApplication =>
                (Permission.AddingMembers, PermissionLevels.AddingMembersApprove),

            Content.ChangeChannel or Content.ChangeCategory or Content.SetChannelThumbnail or Content.SetForumTags =>
                (Permission.Channels, PermissionLevels.ChannelsEdit),
            Content.CreateChannel or Content.DeleteChannel or Content.CreateCategory or Content.DeleteCategory =>
                (Permission.Channels, PermissionLevels.ChannelsCreate),

            Content.ListChannelRules or Content.ListCategoryRules or Content.SetMemberRole or Content.SetGroupMember =>
                (Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsAssign),
            Content.SetChannelRule or Content.SetCategoryRule
                or Content.CreateRole or Content.ChangeRole or Content.DeleteRole
                or Content.CreateGroup or Content.ChangeGroup or Content.DeleteGroup =>
                (Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange),

            Content.TimeOutMember => (Permission.ModerateMembers, PermissionLevels.ModerateMembersTimeOut),
            Content.RemoveMember => (Permission.ModerateMembers, PermissionLevels.ModerateMembersRemove),
            Content.BanMember or Content.LiftBan or Content.ListBans =>
                (Permission.ModerateMembers, PermissionLevels.ModerateMembersBan),

            // Whoever can read a channel can do these, or only with their own messages.
            Content.EditMessage or Content.LoadMessages or Content.SearchMessages or Content.LoadPins
                or Content.ListReactions or Content.ListVoters or Content.ListPosts or Content.LoadPost
                or Content.ListOnline
                or Content.MarkRead or Content.LoadUnread or Content.Report
                or Content.SetNotifications or Content.SaveMessage
                or Content.ListScheduledMessages or Content.CancelScheduledMessage => null,

            Content.SendMessage or Content.ForwardMessage or Content.ScheduleMessage =>
                (Permission.Messages, PermissionLevels.MessagesSend),
            Content.React => (Permission.Expressions, PermissionLevels.ExpressionsUse),
            Content.Vote => (Permission.ThreadsAndPolls, PermissionLevels.ThreadsAndPollsTakePart),
            Content.CreatePost =>
                (Permission.ThreadsAndPolls, PermissionLevels.ThreadsAndPollsCreate),
            Content.PinMessage or Content.PinPost =>
                (Permission.ModerateMessages, PermissionLevels.ModerateMessagesPin),
            Content.DeleteMessage or Content.ClosePoll or Content.RenameThread or Content.DeleteThread
                or Content.SetPostTags or Content.ClosePost or Content.ListReports or Content.DecideReport =>
                (Permission.ModerateMessages, PermissionLevels.ModerateMessagesDelete),

            Content.StartUpload => (Permission.Files, PermissionLevels.FilesSend),
            Content.CancelUpload or Content.ListItems => null,
            Content.AddItem => (Permission.Repositories, PermissionLevels.RepositoriesAdd),
            Content.RemoveItem or Content.HideForeignItem =>
                (Permission.Repositories, PermissionLevels.RepositoriesManage),

            _ => throw new ArgumentOutOfRangeException(nameof(content), content, "Say here what it needs."),
        };
    }

    /// <summary>Fills the Server. The accounts get names that begin with the prefix.</summary>
    public async Task<Dictionary<Content, Request>> CreateAsync(string prefix, CancellationToken cancellationToken)
    {
        Member = await SignUpAsync(prefix + "-member", cancellationToken);
        AccountId applicant = await SignUpAsync(prefix + "-applicant", cancellationToken);
        AccountId banned = await SignUpAsync(prefix + "-banned", cancellationToken);
        await JoinAsync(Member);
        await JoinAsync(banned);
        ulong member = (ulong)Member.Value;
        var ban = new BanMemberRequest { AccountId = (ulong)banned.Value, Reason = "x" };
        await DoAsync(new Request { BanMember = ban });
        string name = prefix + "-server";
        var server = new ChangeServerRequest { Name = name, DisplayName = name, IsListed = true };
        server.JoinMode = JoinMode.Application;
        await DoAsync(new Request { ChangeServer = server });
        await JoinAsync(applicant);

        ulong category = (await DoAsync(Category(name: "first"))).CreatedId;
        Request createChannel = Channel(name: "first");
        createChannel.CreateChannel.CategoryId = category;
        ulong channel = (await DoAsync(createChannel)).CreatedId;
        ulong role = (await DoAsync(new Request { CreateRole = new CreateRoleRequest { Name = "first" } })).CreatedId;
        var createGroup = new Request { CreateGroup = new CreateGroupRequest { Name = "first" } };
        ulong group = (await DoAsync(createGroup)).CreatedId;
        var invite = new Request { CreateInvite = new CreateInviteRequest { ValidHours = 1 } };
        ulong inviteId = (await DoAsync(invite)).CreatedInvite.InviteId;

        // Without levels, a rule gives nothing, so the author needs no other permission for it.
        var rule = new ChannelRule { AccountId = member };
        Request[] requests =
        [
            new Request { LoadServer = new LoadServerRequest() },
            new Request { LeaveServer = new LeaveServerRequest() },
            new Request { ChangeServer = server },
            new Request { DeleteServer = new DeleteServerRequest() },
            new Request { RestoreServer = new RestoreServerRequest() },
            new Request { HandOverServer = new HandOverServerRequest { NewOwnerId = member } },
            new Request { ReadSettings = new ReadSettingsRequest() },
            new Request
            {
                ChangeSetting = new ChangeSettingRequest { Setting = ServerSetting.FileMegabytes, Value = 1 },
            },
            new Request { ReadActionLog = new ReadActionLogRequest() },

            new Request { CreateInvite = new CreateInviteRequest { ValidHours = 1 } },
            new Request { ListInvites = new ListInvitesRequest() },
            new Request { CancelInvite = new CancelInviteRequest { InviteId = inviteId } },
            new Request { ListApplications = new ListApplicationsRequest() },
            new Request { AnswerApplication = new AnswerApplicationRequest { AccountId = (ulong)applicant.Value } },

            Channel(name: "second"),
            new Request { ChangeChannel = new ChangeChannelRequest { ChannelId = channel, Name = "new" } },
            new Request { DeleteChannel = new DeleteChannelRequest { ChannelId = channel } },
            Category(name: "second"),
            new Request { ChangeCategory = new ChangeCategoryRequest { CategoryId = category, Name = "new" } },
            new Request { DeleteCategory = new DeleteCategoryRequest { CategoryId = category } },
            new Request { ListChannelRules = new ListChannelRulesRequest { ChannelId = channel } },
            new Request { SetChannelRule = new SetChannelRuleRequest { ChannelId = channel, Rule = rule } },
            new Request { ListCategoryRules = new ListCategoryRulesRequest { CategoryId = category } },
            new Request { SetCategoryRule = new SetCategoryRuleRequest { CategoryId = category, Rule = rule } },

            new Request { CreateRole = new CreateRoleRequest { Name = "second" } },
            new Request { ChangeRole = new ChangeRoleRequest { RoleId = role, Name = "new", Rank = 1 } },
            new Request { DeleteRole = new DeleteRoleRequest { RoleId = role } },
            new Request { CreateGroup = new CreateGroupRequest { Name = "second" } },
            new Request { ChangeGroup = new ChangeGroupRequest { GroupId = group, Name = "new" } },
            new Request { DeleteGroup = new DeleteGroupRequest { GroupId = group } },

            new Request { ListMembers = new ListMembersRequest() },
            new Request { LoadProfile = new LoadProfileRequest { AccountId = member } },
            new Request { SetMemberRole = new SetMemberRoleRequest { AccountId = member, RoleId = role } },
            new Request
            {
                SetGroupMember = new SetGroupMemberRequest { AccountId = member, GroupId = group, IsMember = true },
            },
            new Request { RemoveMember = new RemoveMemberRequest { AccountId = member } },
            new Request { TimeOutMember = new TimeOutMemberRequest { AccountId = member, Seconds = 60, Reason = "x" } },
            new Request { BanMember = new BanMemberRequest { AccountId = member, Reason = "x" } },
            new Request { LiftBan = new LiftBanRequest { AccountId = (ulong)banned.Value } },
            new Request { ListBans = new ListBansRequest() },
            .. await CreateChatAsync(),
            .. await CreatePersonalAsync(),
            .. await CreateFilesAsync(prefix),
            .. await CreateForumAsync(),
        ];
        foreach (Request request in requests)
        {
            request.ServerId = _server;
        }

        return requests.ToDictionary(request => request.ContentCase);
    }

    /// <summary>Fills a channel, and returns the requests about messages.</summary>
    private async Task<Request[]> CreateChatAsync()
    {
        LoadedServer server = (await DoAsync(new Request { LoadServer = new LoadServerRequest() })).LoadedServer;
        ulong channel = server.Access.Channels.Single(one => one.Name == "general").ChannelId;
        ulong message = await SendAsync(Member, new SendMessageRequest { ChannelId = channel, Text = "first" });
        ulong reported = await SendAsync(Member, new SendMessageRequest { ChannelId = channel, Text = "second" });
        ulong own = await SendAsync(_owner, new SendMessageRequest { ChannelId = channel, Text = "own" });
        var question = new NewPoll { Options = { "yes", "no" }, ShowsVoters = true };
        ulong poll = await SendAsync(
            _owner,
            new SendMessageRequest { ChannelId = channel, Text = "poll", Poll = question });
        (ulong forum, _) = await _test.CreateForumAsync("talks", [], _server);
        var post = new CreatePostRequest { ChannelId = forum, Title = "first", SourceMessageId = own };
        ulong thread = (await DoAsync(new Request { CreatePost = post })).CreatedId;
        ulong inThread = await SendAsync(
            _owner,
            new SendMessageRequest { ChannelId = forum, ThreadId = thread, Text = "in the thread" });
        await DoAsync(new Request { Report = new ReportRequest { MessageId = reported, Reason = "x" } });
        Reply reports = await DoAsync(new Request { ListReports = new ListReportsRequest() });
        ulong report = reports.ReportList.Reports.Single().ReportId;

        // Otherwise the tests would soon reach the limit for messages.
        _test.Accounts.Clock.Now += TimeSpan.FromSeconds(10);
        var send = new SendMessageRequest
        {
            ChannelId = forum,
            ThreadId = thread,
            ReplyToId = inThread,
            Text = "new",
        };
        var forward = new ForwardMessageRequest
        {
            ChannelId = forum,
            ThreadId = thread,
            SourceServerId = _server,
            SourceMessageId = message,
        };
        return
        [
            new Request { SendMessage = send },
            new Request { ForwardMessage = forward },
            new Request { EditMessage = new EditMessageRequest { MessageId = own, Text = "new" } },
            new Request { DeleteMessage = new DeleteMessageRequest { MessageId = message, Reason = "x" } },
            new Request { LoadMessages = new LoadMessagesRequest { ChannelId = forum, ThreadId = thread } },
            new Request { SearchMessages = new SearchMessagesRequest { ChannelId = channel, Words = "first" } },
            new Request { PinMessage = new PinMessageRequest { MessageId = message, IsPinned = true } },
            new Request { LoadPins = new LoadPinsRequest { ChannelId = forum, ThreadId = thread } },
            new Request { React = new ReactRequest { MessageId = message, Emoji = "👍", IsSet = true } },
            new Request { ListReactions = new ListReactionsRequest { MessageId = message, Emoji = "👍" } },
            new Request { Vote = new VoteRequest { MessageId = poll, Options = { 1 } } },
            new Request { ListVoters = new ListVotersRequest { MessageId = poll } },
            new Request { ClosePoll = new ClosePollRequest { MessageId = poll } },

            new Request { LoadPost = new LoadPostRequest { ThreadId = thread } },
            new Request { RenameThread = new RenameThreadRequest { ThreadId = thread, Name = "new" } },
            new Request { DeleteThread = new DeleteThreadRequest { ThreadId = thread, Reason = "x" } },
            new Request { PinPost = new PinPostRequest { ThreadId = thread, IsPinned = true } },
            new Request { ClosePost = new ClosePostRequest { ThreadId = thread, IsClosed = true } },

            new Request { ListOnline = new ListOnlineRequest() },
            new Request
            {
                MarkRead = new MarkReadRequest { ChannelId = forum, ThreadId = thread, MessageId = inThread },
            },
            new Request { LoadUnread = new LoadUnreadRequest() },

            new Request { Report = new ReportRequest { MessageId = message, Reason = "x" } },
            new Request { ListReports = new ListReportsRequest() },
            new Request { DecideReport = new DecideReportRequest { ReportId = report, Answer = "x" } },
        ];
    }

    /// <summary>Returns the requests about what belongs to one member alone.</summary>
    private async Task<Request[]> CreatePersonalAsync()
    {
        LoadedServer server = (await DoAsync(new Request { LoadServer = new LoadServerRequest() })).LoadedServer;
        ulong channel = server.Access.Channels.Single(one => one.Name == "general").ChannelId;
        ulong message = await SendAsync(Member, new SendMessageRequest { ChannelId = channel, Text = "to save" });
        long later = (_test.Accounts.Clock.Now + TimeSpan.FromDays(1)).ToUnixTimeMilliseconds();
        var schedule = new ScheduleMessageRequest
        {
            Message = new SendMessageRequest { ChannelId = channel, Text = "later" },
            SendAtMs = (ulong)later,
        };
        ulong scheduled = (await DoAsync(new Request { ScheduleMessage = schedule.Clone() })).CreatedId;
        _test.Accounts.Clock.Now += TimeSpan.FromSeconds(10);
        var mute = new NotificationSetting { Level = NotificationLevel.Nothing };
        return
        [
            new Request { SetNotifications = new SetNotificationsRequest { Setting = mute } },
            new Request { SaveMessage = new SaveMessageRequest { MessageId = message, IsSaved = true } },
            new Request { ScheduleMessage = schedule },
            new Request { ListScheduledMessages = new ListScheduledMessagesRequest() },
            new Request
            {
                CancelScheduledMessage = new CancelScheduledMessageRequest { ScheduledId = scheduled },
            },
        ];
    }

    /// <summary>Returns the requests about files and items.</summary>
    private async Task<Request[]> CreateFilesAsync(string prefix)
    {
        LoadedServer server = (await DoAsync(new Request { LoadServer = new LoadServerRequest() })).LoadedServer;
        ulong channel = server.Access.Channels.Single(one => one.Name == "general").ChannelId;
        ulong upload = await _test.AddUploadAsync(_owner, ItemKind.Sticker, _server);
        ulong cancelled = await _test.AddUploadAsync(_owner, ItemKind.Sticker, _server);
        ulong item = await _test.AddItemAsync(_owner, ItemKind.Sticker, "first", _server);

        ByteString source = await _test.CreateServerAsync(_owner, prefix + "-source");
        ulong foreign = await _test.AddItemAsync(_owner, ItemKind.Sticker, "foreign", source);
        await SendAsync(_owner, new SendMessageRequest { ChannelId = channel, ItemId = foreign });
        _test.Accounts.Clock.Now += TimeSpan.FromSeconds(10);
        return
        [
            new Request { StartUpload = new StartUploadRequest { ChannelId = channel, Name = "a.txt", Size = 1 } },
            new Request { CancelUpload = new CancelUploadRequest { UploadId = cancelled } },
            new Request { AddItem = new AddItemRequest { UploadId = upload, Name = "second" } },
            new Request { RemoveItem = new RemoveItemRequest { ItemId = item } },
            new Request { ListItems = new ListItemsRequest { Kind = ItemKind.Sticker } },
            new Request { HideForeignItem = new HideForeignItemRequest { ItemId = foreign, IsHidden = true } },
        ];
    }

    /// <summary>Returns the requests about forums, thumbnails and icons.</summary>
    private async Task<Request[]> CreateForumAsync()
    {
        (ulong forum, ulong[] tags) = await _test.CreateForumAsync("questions", ["Solved"], _server);
        var post = new CreatePostRequest { ChannelId = forum, Title = "first", Text = "first", TagIds = { tags } };
        ulong thread = (await _test.SucceedAsync(Member, new Request { ServerId = _server, CreatePost = post }))
            .CreatedId;
        LoadedServer server = (await DoAsync(new Request { LoadServer = new LoadServerRequest() })).LoadedServer;
        ulong channel = server.Access.Channels.Single(one => one.Name == "general").ChannelId;
        ulong source = await SendAsync(_owner, new SendMessageRequest { ChannelId = channel, Text = "source" });
        var second = new CreatePostRequest { ChannelId = forum, Title = "second", SourceMessageId = source };
        ulong thumbnail = await _test.AddThumbnailUploadAsync(_owner, _server);
        ulong icon = await _test.AddIconUploadAsync(_owner, _server);
        _test.Accounts.Clock.Now += TimeSpan.FromSeconds(10);
        return
        [
            new Request { CreatePost = second },
            new Request { SetPostTags = new SetPostTagsRequest { ThreadId = thread } },
            new Request { ListPosts = new ListPostsRequest { ChannelId = forum } },
            new Request
            {
                SetForumTags = new SetForumTagsRequest { ChannelId = forum, Tags = { new ForumTag { Name = "new" } } },
            },
            new Request
            {
                SetChannelThumbnail = new SetChannelThumbnailRequest { ChannelId = forum, UploadId = thumbnail },
            },
            new Request { SetServerIcon = new SetServerIconRequest { UploadId = icon } },
        ];
    }

    private async Task<ulong> SendAsync(AccountId author, SendMessageRequest message)
    {
        return (await _test.SucceedAsync(author, new Request { ServerId = _server, SendMessage = message })).CreatedId;
    }

    private static Request Channel(string name)
    {
        return new Request { CreateChannel = new CreateChannelRequest { Kind = ChannelKind.Text, Name = name } };
    }

    private static Request Category(string name)
    {
        return new Request { CreateCategory = new CreateCategoryRequest { Name = name } };
    }

    private async Task<AccountId> SignUpAsync(string username, CancellationToken cancellationToken)
    {
        return await _test.Accounts.SignUpAsync(username, cancellationToken);
    }

    private async Task JoinAsync(AccountId account)
    {
        await _test.SucceedAsync(account, new Request { ServerId = _server, JoinServer = new JoinServerRequest() });
    }

    private async Task<Reply> DoAsync(Request request)
    {
        request.ServerId = _server;
        return await _test.SucceedAsync(_owner, request);
    }
}
