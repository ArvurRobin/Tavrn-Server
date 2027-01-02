using Google.Protobuf;
using Google.Protobuf.Reflection;
using Tavrn.Node.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;
using Content = Tavrn.Protocol.Messages.Request.ContentOneofCase;

namespace Tavrn.Node.Tests.Servers;

/// <summary>
/// Goes through every kind of request that members can send, and checks who gets an answer. This is also where the
/// separation of the Servers on a Node is checked.
/// </summary>
public sealed class EveryRequestTests : IAsyncLifetime
{
    /// <summary>Requests with a smaller number work without being a member.</summary>
    private const Content FirstOfMembers = Content.LoadServer;

    private readonly TestServers _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public static TheoryData<int> MemberRequests()
    {
        return [.. Enum.GetValues<Content>().Where(content => content >= FirstOfMembers).Select(one => (int)one)];
    }

    /// <summary>The requests that name something else than the Server, such as a channel or a member.</summary>
    public static TheoryData<int, string> NamedThings()
    {
        var data = new TheoryData<int, string>();
        foreach (FieldDescriptor content in Request.Descriptor.Oneofs.Single(one => one.Name == "content").Fields)
        {
            if (content.FieldNumber < (int)FirstOfMembers)
            {
                continue;
            }

            // The position in a list is no name, so that one may be anything. Whoever searches for messages of a
            // stranger finds nothing.
            IEnumerable<FieldDescriptor> names = content.MessageType.Fields.InDeclarationOrder()
                .Where(field => field.Name.EndsWith("_id", StringComparison.Ordinal))
                .Where(field => field.Name is not ("after_account_id" or "before_entry_id"
                    or "before_message_id" or "after_message_id" or "after_report_id" or "after_item_id"
                    or "author_id"));
            foreach (FieldDescriptor name in names)
            {
                data.Add(content.FieldNumber, name.Name);
            }
        }

        return data;
    }

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(MemberRequests))]
    public async Task Request_WithoutBeingAMember_IsAnsweredAsIfTheServerDidNotExist(int content)
    {
        var scene = new RequestScene(_test, _test.Tavern, _test.Owner);
        Request request = (await scene.CreateAsync("a", TestEnd))[(Content)content];

        // This person may do everything on a Server of their own.
        AccountId stranger = await _test.Accounts.SignUpAsync("Stranger", TestEnd);
        await _test.CreateServerAsync(stranger, "Elsewhere");

        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(stranger, request));

        Request unknown = request.Clone();
        unknown.ActionId = ByteString.Empty;
        unknown.ServerId = ByteString.CopyFrom(new byte[16]);
        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(stranger, unknown));

        unknown.ActionId = ByteString.Empty;
        unknown.ServerId = ByteString.CopyFromUtf8("nonsense");
        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(stranger, unknown));
    }

    [Theory]
    [MemberData(nameof(NamedThings))]
    public async Task Request_ThatNamesSomethingOfAnotherServer_DoesNotFindIt(int content, string field)
    {
        var tavern = new RequestScene(_test, _test.Tavern, _test.Owner);
        Request request = (await tavern.CreateAsync("a", TestEnd))[(Content)content];

        // Both Servers have the same Owner, so only the separation of the Servers can refuse it.
        ByteString inn = await _test.CreateServerAsync(_test.Owner, "Inn");
        var other = new RequestScene(_test, inn, _test.Owner);
        Request foreign = (await other.CreateAsync("b", TestEnd))[(Content)content];
        string before = await CountEverythingAsync();

        Request mixed = request.Clone();
        FieldDescriptor body = Request.Descriptor.FindFieldByNumber(content);
        FieldDescriptor name = body.MessageType.FindFieldByName(field);
        name.Accessor.SetValue(
            (IMessage)body.Accessor.GetValue(mixed),
            name.Accessor.GetValue((IMessage)body.Accessor.GetValue(foreign)));

        // Creating something without a category uses no other name, and neither does a message without a sticker.
        // Everything else is valid apart from this one name.
        if (!mixed.Equals(request))
        {
            Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(_test.Owner, mixed));
            Assert.Equal(before, await CountEverythingAsync());
        }
        else
        {
            Assert.True(field is "category_id" or "item_id", field);
        }
    }

    [Theory]
    [MemberData(nameof(MemberRequests))]
    public async Task Request_NeedsExactlyItsPermission(int content)
    {
        var scene = new RequestScene(_test, _test.Tavern, _test.Owner);
        await _test.SetJoinModeAsync(JoinMode.Open);
        AccountId author = await _test.AddMemberAsync("Author");
        Request request = (await scene.CreateAsync("a", TestEnd))[(Content)content];
        (Permission Permission, int Level)? needed = RequestScene.FindNeeded((Content)content);
        if (needed is null)
        {
            return;
        }

        // Everything else is allowed, and of the needed permission only the level below.
        List<PermissionLevel> tooFew = ListHighestLevels();
        tooFew.Single(entry => entry.Permission == needed.Value.Permission).Level = (uint)needed.Value.Level - 1;
        ulong role = await _test.CreateRoleAsync("Author", tooFew);
        await MoveToTheTopAsync(role, tooFew);
        await _test.SetRoleAsync(_test.Owner, author, role);
        Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, request.Clone()));

        // Nothing else is allowed, except for seeing the channel.
        List<PermissionLevel> exact =
        [
            TestServers.Level(needed.Value.Permission, needed.Value.Level),
        ];
        if (needed.Value.Permission != Permission.Messages)
        {
            exact.Add(TestServers.Level(Permission.Messages, PermissionLevels.MessagesRead));
        }

        if (request.ContentCase == Content.DeleteRole)
        {
            // The members of the role become normal users, and nobody can give them more than they have themselves.
            Assert.Equal(ErrorCode.NotAllowed, await FailWithAsync(role, exact, author, request));
            exact = [exact[0], .. ListUserLevels()];
        }

        await MoveToTheTopAsync(role, exact);
        Request own = await AdaptAsync(author, request.Clone());
        await _test.SucceedAsync(author, own);
    }

    [Theory]
    [InlineData((int)Content.DeleteServer)]
    [InlineData((int)Content.RestoreServer)]
    [InlineData((int)Content.HandOverServer)]
    public async Task Request_OnlyForTheOwner_IsRefusedForOtherAdmins(int content)
    {
        var scene = new RequestScene(_test, _test.Tavern, _test.Owner);
        Request request = (await scene.CreateAsync("a", TestEnd))[(Content)content];
        await _test.SetJoinModeAsync(JoinMode.Open);
        AccountId admin = await _test.AddMemberAsync("Admin");
        await _test.SetRoleAsync(_test.Owner, admin, await _test.FindRoleAsync(RoleKind.Admin));
        if (request.ContentCase == Content.RestoreServer)
        {
            await _test.SucceedAsync(_test.Owner, new Request { DeleteServer = new DeleteServerRequest() });
        }

        // To other Admins, a deleted Server looks as if it did not exist.
        ErrorCode expected = request.ContentCase == Content.RestoreServer ? ErrorCode.NotFound : ErrorCode.NotAllowed;
        Assert.Equal(expected, await _test.FailAsync(admin, request.Clone()));
        await _test.SucceedAsync(_test.Owner, request.Clone());
    }

    [Theory]
    [MemberData(nameof(MemberRequests))]
    public async Task Request_ToASuspendedServer_IsRefused(int content)
    {
        var scene = new RequestScene(_test, _test.Tavern, _test.Owner);
        Request request = (await scene.CreateAsync("a", TestEnd))[(Content)content];
        await _test.Accounts.RunAsync("UPDATE servers SET suspended_at = 1, suspension_reason = 'x'", TestEnd);

        Reply reply = await _test.AskAsync(_test.Owner, request);

        // Loading shows that it is suspended. The Owner can delete it, but not leave it.
        ErrorCode expected = request.ContentCase switch
        {
            Content.LoadServer or Content.DeleteServer => ErrorCode.Unspecified,
            Content.LeaveServer => ErrorCode.IsOwner,
            Content.RestoreServer => ErrorCode.InvalidRequest,
            _ => ErrorCode.ServerSuspended,
        };
        Assert.Equal(expected, reply.Error);
        Assert.Null(reply.LoadedServer?.Access);
    }

    [Theory]
    [MemberData(nameof(MemberRequests))]
    public async Task Change_SentAgainWithTheSameActionId_IsNotDoneTwice(int content)
    {
        var scene = new RequestScene(_test, _test.Tavern, _test.Owner);
        Request request = (await scene.CreateAsync("a", TestEnd))[(Content)content];
        if (request.ContentCase is Content.LeaveServer or Content.RestoreServer)
        {
            // Both have tests of their own, because the Owner cannot do them here.
            return;
        }

        Reply first = await _test.SucceedAsync(_test.Owner, request);
        string after = await CountEverythingAsync();
        Reply second = await _test.SucceedAsync(_test.Owner, request);

        Assert.Equal(after, await CountEverythingAsync());
        if (request.ContentCase == Content.CreateInvite)
        {
            // The Node does not know the code any more, so the invitation gets another one.
            Assert.Equal(first.CreatedInvite.InviteId, second.CreatedInvite.InviteId);
        }
        else if (first.CreatedId != 0)
        {
            Assert.Equal(first.CreatedId, second.CreatedId);
        }
    }

    /// <summary>
    /// Who may only invite cannot cancel the invitations of others, so the request gets an own one, and the same is
    /// true for uploads. Answering a post needs one more permission than writing into the channel.
    /// </summary>
    private async Task<Request> AdaptAsync(AccountId author, Request request)
    {
        if (request.SendMessage is not null)
        {
            Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, request.Clone()));
            request.SendMessage.ChannelId = await _test.FindFirstChannelAsync();
            request.SendMessage.ThreadId = 0;
            request.SendMessage.ReplyToId = 0;
        }

        if (request.ForwardMessage is not null)
        {
            Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, request.Clone()));
            request.ForwardMessage.ChannelId = await _test.FindFirstChannelAsync();
            request.ForwardMessage.ThreadId = 0;
        }

        if (request.CancelInvite is not null)
        {
            Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(author, request.Clone()));
            var create = new Request { CreateInvite = new CreateInviteRequest { ValidHours = 1 } };
            request.CancelInvite.InviteId = (await _test.SucceedAsync(author, create)).CreatedInvite.InviteId;
        }

        if (request.SetChannelThumbnail is not null)
        {
            Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(author, request.Clone()));
            request.SetChannelThumbnail.UploadId = await _test.AddThumbnailUploadAsync(author);
        }

        if (request.SetServerIcon is not null)
        {
            Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(author, request.Clone()));
            request.SetServerIcon.UploadId = await _test.AddIconUploadAsync(author);
        }

        if (request.CreatePost is not null)
        {
            // A post is a message as well.
            Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, request.Clone()));
            await _test.SetRuleAsync(
                request.CreatePost.ChannelId,
                new ChannelRule
                {
                    AccountId = (ulong)author.Value,
                    Levels = { TestServers.Level(Permission.Messages, PermissionLevels.MessagesSend) },
                });
        }

        if (request.AddItem is not null)
        {
            Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(author, request.Clone()));
            request.AddItem.UploadId = await _test.AddUploadAsync(author, ItemKind.Sticker);
        }

        return request;
    }

    private static List<PermissionLevel> ListHighestLevels()
    {
        return
        [
            .. Enum.GetValues<Permission>()
                .Where(PermissionRules.IsKnown)
                .Select(permission => TestServers.Level(permission, PermissionRules.GetHighestLevel(permission))),
        ];
    }

    private static IEnumerable<PermissionLevel> ListUserLevels()
    {
        return Enum.GetValues<Permission>()
            .Where(permission => PermissionRules.IsKnown(permission) && PermissionRules.GetUserLevel(permission) > 0)
            .Select(permission => TestServers.Level(permission, PermissionRules.GetUserLevel(permission)));
    }

    private async Task<ErrorCode> FailWithAsync(
        ulong role,
        IReadOnlyCollection<PermissionLevel> levels,
        AccountId author,
        Request request)
    {
        await MoveToTheTopAsync(role, levels);
        return await _test.FailAsync(author, request.Clone());
    }

    private async Task MoveToTheTopAsync(ulong role, IReadOnlyCollection<PermissionLevel> levels)
    {
        var change = new ChangeRoleRequest { RoleId = role, Name = "Author", Rank = 50, Levels = { levels } };
        await _test.SucceedAsync(_test.Owner, new Request { ChangeRole = change });
    }

    /// <summary>Counts the rows of all tables, which shows whether a request has changed anything.</summary>
    private async Task<string> CountEverythingAsync()
    {
        string[] tables =
        [
            "servers", "roles", "groups", "role_levels", "group_levels", "server_members", "group_members",
            "categories", "channels", "channel_levels", "server_invites", "server_applications", "server_bans",
            "server_time_outs", "server_settings", "action_log", "event_log",
            "messages", "threads", "reactions", "mentions", "polls", "poll_options", "poll_votes", "read_markers",
            "message_removals", "reports", "notices",
            "uploads", "attachments", "repository_items", "foreign_items",
            "forum_tags", "post_tags", "channel_thumbnails",
            "category_levels", "notification_settings", "saved_messages", "scheduled_messages", "forwards",
            "server_icons", "profile_pictures",
        ];
        IEnumerable<string> counts = tables.Select(table => $"(SELECT COUNT(*) FROM {table})");
        return (string)await _test.Accounts.ReadAsync($"SELECT {string.Join(" || ' ' || ", counts)}", TestEnd);
    }
}
