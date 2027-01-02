using Google.Protobuf;
using Google.Protobuf.Collections;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Node.Tests.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Servers;

/// <summary>
/// A Node with one Server, which is called "Tavern" and belongs to "Owner". Requests go the same way as those of real
/// apps, only without a connection in between.
/// </summary>
internal sealed class TestServers : IAsyncDisposable
{
    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public TestAccounts Accounts { get; } = new();

    public ServerRequests Requests { get; private set; } = null!;

    public AccountId Owner { get; private set; }

    /// <summary>The ID of the Server, as it stands in requests.</summary>
    public ByteString Tavern { get; private set; } = ByteString.Empty;

    public async Task OpenAsync()
    {
        await Accounts.OpenAsync(TestEnd);
        Requests = new ServerRequests(Accounts.Database, Accounts.Services, Accounts.Clock);
        Owner = await Accounts.SignUpAsync("Owner", TestEnd);
        Tavern = await CreateServerAsync(Owner, "Tavern");
    }

    public async Task<ByteString> CreateServerAsync(AccountId owner, string name)
    {
        ServerNumber number = await Accounts.CreateServerAsync(owner, name, TestEnd);
        ServerRow? row = await Accounts.Database.ReadAsync(
            connection => ServerStore.Read(connection, number),
            TestEnd);
        return ByteString.CopyFrom(row!.Id.ToByteArray());
    }

    /// <summary>
    /// Sends a request to the Server, or to the one that it names. It gets an action ID if it has none.
    /// </summary>
    public async Task<Reply> AskAsync(AccountId account, Request request)
    {
        if (request.ServerId.IsEmpty)
        {
            request.ServerId = Tavern;
        }

        if (request.ActionId.IsEmpty)
        {
            request.ActionId = ByteString.CopyFrom(ActionId.Create().ToByteArray());
        }

        Reply? reply = await Requests.TryAnswerAsync(account, request, TestEnd);
        Assert.NotNull(reply);
        return reply;
    }

    public async Task<ErrorCode> FailAsync(AccountId account, Request request)
    {
        Reply reply = await AskAsync(account, request);
        Assert.NotEqual(ErrorCode.Unspecified, reply.Error);
        Assert.Equal(Reply.ContentOneofCase.None, reply.ContentCase);
        return reply.Error;
    }

    public async Task<Reply> SucceedAsync(AccountId account, Request request)
    {
        Reply reply = await AskAsync(account, request);
        Assert.Equal(ErrorCode.Unspecified, reply.Error);
        return reply;
    }

    /// <summary>Creates an account that has joined the Server.</summary>
    public async Task<AccountId> AddMemberAsync(string username)
    {
        AccountId account = await Accounts.SignUpAsync(username, TestEnd);
        await SucceedAsync(account, new Request { JoinServer = new JoinServerRequest() });
        return account;
    }

    /// <summary>Creates a member with a role of its own.</summary>
    public async Task<AccountId> AddMemberAsync(string username, IReadOnlyCollection<PermissionLevel> levels)
    {
        AccountId account = await AddMemberAsync(username);
        ulong role = await CreateRoleAsync($"Role of {username}", levels);
        await SetRoleAsync(Owner, account, role);
        return account;
    }

    /// <summary>Creates a role right above the User role.</summary>
    public async Task<ulong> CreateRoleAsync(string name, IReadOnlyCollection<PermissionLevel> levels)
    {
        var request = new CreateRoleRequest { Name = name, Levels = { levels } };
        return (await SucceedAsync(Owner, new Request { CreateRole = request })).CreatedId;
    }

    public async Task<ulong> CreateGroupAsync(
        string name,
        IReadOnlyCollection<PermissionLevel> levels,
        params AccountId[] members)
    {
        var request = new CreateGroupRequest { Name = name, Levels = { levels } };
        ulong group = (await SucceedAsync(Owner, new Request { CreateGroup = request })).CreatedId;
        foreach (AccountId member in members)
        {
            var add = new SetGroupMemberRequest
            {
                GroupId = group,
                AccountId = (ulong)member.Value,
                IsMember = true,
            };
            await SucceedAsync(Owner, new Request { SetGroupMember = add });
        }

        return group;
    }

    public async Task<ulong> CreateChannelAsync(string name, params ChannelRule[] rules)
    {
        var request = new CreateChannelRequest { Kind = ChannelKind.Text, Name = name, Rules = { rules } };
        return (await SucceedAsync(Owner, new Request { CreateChannel = request })).CreatedId;
    }

    /// <summary>Creates a forum that offers these tags.</summary>
    public async Task<(ulong Forum, ulong[] Tags)> CreateForumAsync(
        string name,
        string[] tags,
        ByteString? server = null)
    {
        ByteString id = server ?? Tavern;
        var create = new CreateChannelRequest { Kind = ChannelKind.Forum, Name = name };
        ulong forum = (await SucceedAsync(Owner, new Request { ServerId = id, CreateChannel = create })).CreatedId;
        var set = new SetForumTagsRequest
        {
            ChannelId = forum,
            Tags = { tags.Select(tag => new ForumTag { Name = tag }) },
        };
        await SucceedAsync(Owner, new Request { ServerId = id, SetForumTags = set });
        Reply loaded = await SucceedAsync(Owner, new Request { ServerId = id, LoadServer = new LoadServerRequest() });
        Channel channel = loaded.LoadedServer.Access.Channels.Single(one => one.ChannelId == forum);
        return (forum, [.. channel.Tags.Select(tag => tag.TagId)]);
    }

    public async Task SetRoleAsync(AccountId author, AccountId member, ulong role)
    {
        var request = new SetMemberRoleRequest { AccountId = (ulong)member.Value, RoleId = role };
        await SucceedAsync(author, new Request { SetMemberRole = request });
    }

    public async Task SetRuleAsync(ulong channel, ChannelRule rule)
    {
        var request = new SetChannelRuleRequest { ChannelId = channel, Rule = rule };
        await SucceedAsync(Owner, new Request { SetChannelRule = request });
    }

    public async Task<LoadedServer> LoadAsync(AccountId account)
    {
        return (await SucceedAsync(account, new Request { LoadServer = new LoadServerRequest() })).LoadedServer;
    }

    /// <summary>Finds a built-in role.</summary>
    public async Task<ulong> FindRoleAsync(RoleKind kind)
    {
        return (await LoadAsync(Owner)).Roles.Roles.Single(role => role.Kind == kind).RoleId;
    }

    /// <summary>Finds the channel that every new Server has.</summary>
    public async Task<ulong> FindFirstChannelAsync()
    {
        return (await LoadAsync(Owner)).Access.Channels.Single(channel => channel.Name == "general").ChannelId;
    }

    /// <summary>Returns what the permission check knows about a member.</summary>
    public async Task<MemberAccess?> FindAccessAsync(AccountId account)
    {
        return await Accounts.Database.ReadAsync(
            connection =>
            {
                Assert.True(ServerId.TryRead(Tavern.Span, out ServerId id));
                return Accounts.Permissions.Find(connection, ServerStore.Find(connection, id)!.Number, account);
            },
            TestEnd);
    }

    /// <summary>Announces a picture for a sticker, GIF or emoji, and acts as if it had arrived.</summary>
    /// <param name="author">Who sends it.</param>
    /// <param name="kind">What it is for.</param>
    /// <param name="server">Where, or the Tavern if it is empty.</param>
    public async Task<ulong> AddUploadAsync(AccountId author, ItemKind kind, ByteString? server = null)
    {
        return await UploadAsync(author, new StartUploadRequest { ItemKind = kind }, server);
    }

    /// <summary>The same for the thumbnail of a channel.</summary>
    public async Task<ulong> AddThumbnailUploadAsync(AccountId author, ByteString? server = null)
    {
        var start = new StartUploadRequest { IsChannelThumbnail = true };
        return await UploadAsync(author, start, server);
    }

    /// <summary>The same for the icon of the Server.</summary>
    public async Task<ulong> AddIconUploadAsync(AccountId author, ByteString? server = null)
    {
        return await UploadAsync(author, new StartUploadRequest { IsServerIcon = true }, server);
    }

    /// <summary>Adds a sticker, GIF or emoji without a file behind it.</summary>
    /// <inheritdoc cref="AddUploadAsync" />
    public async Task<ulong> AddItemAsync(AccountId author, ItemKind kind, string name, ByteString? server = null)
    {
        var add = new AddItemRequest { UploadId = await AddUploadAsync(author, kind, server), Name = name };
        return (await SucceedAsync(author, new Request { ServerId = server ?? Tavern, AddItem = add })).CreatedId;
    }

    /// <summary>Returns the newest actions in the log of the Server.</summary>
    public async Task<RepeatedField<LogEntry>> ReadLogAsync()
    {
        Reply reply = await SucceedAsync(Owner, new Request { ReadActionLog = new ReadActionLogRequest() });
        return reply.ActionLog.Entries;
    }

    public async Task SetJoinModeAsync(JoinMode mode, string rules = "", bool isListed = true)
    {
        var request = new ChangeServerRequest
        {
            Name = "Tavern",
            DisplayName = "Tavern",
            IsListed = isListed,
            JoinMode = mode,
            Rules = rules,
        };
        await SucceedAsync(Owner, new Request { ChangeServer = request });
    }

    /// <summary>Names one level for a request.</summary>
    public static PermissionLevel Level(Permission permission, int level)
    {
        return new PermissionLevel { Permission = permission, Level = (uint)level };
    }

    public async ValueTask DisposeAsync()
    {
        await Accounts.DisposeAsync();
    }

    private async Task<ulong> UploadAsync(AccountId author, StartUploadRequest start, ByteString? server)
    {
        start.Name = "picture.png";
        start.Size = 100;
        var request = new Request { ServerId = server ?? Tavern, StartUpload = start };
        ulong upload = (await SucceedAsync(author, request)).CreatedId;
        await Accounts.FinishUploadAsync(request.ServerId, upload, TestEnd);
        return upload;
    }
}
