using Google.Protobuf.Collections;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Servers;

/// <summary>What members change on a Server: itself, its channels, its settings and its Owner.</summary>
public sealed class ServerChangeTests : IAsyncLifetime
{
    private readonly TestServers _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Theory]
    [InlineData(ServerCreationMode.NodeAdmins, false, ErrorCode.NotAllowed)]
    [InlineData(ServerCreationMode.ChosenAccounts, false, ErrorCode.NotAllowed)]
    [InlineData(ServerCreationMode.ChosenAccounts, true, ErrorCode.Unspecified)]
    [InlineData(ServerCreationMode.Everyone, false, ErrorCode.Unspecified)]
    public async Task Create_IsUpToTheNodeAdmin(object mode, bool isChosen, ErrorCode expected)
    {
        AccountId anna = await _test.Accounts.SignUpAsync("Anna", TestEnd);
        await ChooseCreationAsync((ServerCreationMode)mode, limit: 3);
        if (isChosen)
        {
            await _test.Accounts.Database.WriteAsync(
                connection => ServerCreation.AddCreator(connection, anna),
                TestEnd);
        }

        Assert.Equal(expected, (await _test.AskAsync(anna, Create("Inn"))).Error);
    }

    [Fact]
    public async Task RoleColor_IsShownAndHasThreeParts()
    {
        ulong role = await _test.CreateRoleAsync("Helper", []);
        var change = new ChangeRoleRequest { RoleId = role, Name = "Helper", Rank = 1, Color = 0xFF8800 };
        await _test.SucceedAsync(_test.Owner, new Request { ChangeRole = change });

        LoadedServer loaded = await _test.LoadAsync(_test.Owner);
        Assert.Equal(0xFF8800u, loaded.Roles.Roles.Single(one => one.RoleId == role).Color);

        change.Color = 0x1000000;
        ErrorCode error = await _test.FailAsync(_test.Owner, new Request { ChangeRole = change });
        Assert.Equal(ErrorCode.InvalidRequest, error);
    }

    [Fact]
    public async Task Create_StopsAtTheLimitButNotForNodeAdmins()
    {
        AccountId anna = await _test.Accounts.SignUpAsync("Anna", TestEnd);
        await ChooseCreationAsync(ServerCreationMode.Everyone, limit: 1);
        await _test.SucceedAsync(anna, Create("First"));

        Assert.Equal(ErrorCode.TooMany, await _test.FailAsync(anna, Create("Second")));
        await _test.Accounts.RunAsync($"UPDATE accounts SET is_node_admin = 1 WHERE username = 'Anna'", TestEnd);
        await _test.SucceedAsync(anna, Create("Second"));
    }

    [Theory]
    [InlineData("tavern", ErrorCode.NameTaken)]
    [InlineData("no spaces", ErrorCode.InvalidText)]
    [InlineData("", ErrorCode.InvalidText)]
    public async Task Create_WithABadName_IsRefused(string name, ErrorCode expected)
    {
        Assert.Equal(expected, await _test.FailAsync(_test.Owner, Create(name)));
    }

    [Fact]
    public async Task List_ShowsListedServersPageByPage()
    {
        for (int i = 0; i < 60; i++)
        {
            await _test.CreateServerAsync(_test.Owner, $"Inn{i:00}");
        }

        var request = new Request { ListServers = new ListServersRequest() };
        ServerList first = (await _test.SucceedAsync(_test.Owner, request)).ServerList;
        request.ListServers.AfterName = first.Servers[^1].Server.Name;
        ServerList second = (await _test.SucceedAsync(_test.Owner, request)).ServerList;

        Assert.Equal((50, true, 11, false),
            (first.Servers.Count, first.HasMore, second.Servers.Count, second.HasMore));
        Assert.Equal("Tavern", second.Servers[^1].Server.Name);
    }

    [Fact]
    public async Task Channels_KeepTheirOrderInTheirCategories()
    {
        ulong first = await _test.CreateChannelAsync("first");
        ulong second = await _test.CreateChannelAsync("second");
        ulong category = await CreateCategoryAsync("Games");
        await CreateCategoryAsync("Empty");
        await ChangeChannelAsync(second, "second", position: 0);
        Assert.Equal("second general first", await ListChannelsAsync(_test.Owner));

        await ChangeChannelAsync(first, "FIRST", position: 99, category);
        await ChangeChannelAsync(second, "second", position: 0, category);
        ServerAccess access = (await _test.LoadAsync(_test.Owner)).Access;
        Assert.Equal(["second", "FIRST"], access.Channels
            .Where(channel => channel.CategoryId == category).Select(channel => channel.Name));
        Assert.Equal(["Games", "Empty"], access.Categories.Select(one => one.Name));

        // Nobody else needs to know that there are more.
        AccountId member = await _test.AddMemberAsync("Member");
        Assert.Equal("Games", Assert.Single((await _test.LoadAsync(member)).Access.Categories).Name);

        var move = new ChangeCategoryRequest { CategoryId = category, Name = "Play", Position = 1 };
        await _test.SucceedAsync(_test.Owner, new Request { ChangeCategory = move });
        access = (await _test.LoadAsync(_test.Owner)).Access;
        Assert.Equal(["Empty", "Play"], access.Categories.Select(one => one.Name));

        var delete = new DeleteCategoryRequest { CategoryId = category };
        await _test.SucceedAsync(_test.Owner, new Request { DeleteCategory = delete });
        Assert.Equal("general second FIRST", await ListChannelsAsync(_test.Owner));
    }

    [Fact]
    public async Task ChannelRules_CanBeReadAndRemoved()
    {
        ulong user = await _test.FindRoleAsync(RoleKind.User);
        ulong group = await _test.CreateGroupAsync("Friends", []);
        PermissionLevel hidden = TestServers.Level(Permission.Messages, 0);
        PermissionLevel reading = TestServers.Level(Permission.Messages, 1);
        ulong channel = await _test.CreateChannelAsync(
            "secret",
            new ChannelRule { RoleId = user, Levels = { hidden } },
            new ChannelRule { GroupId = group, Levels = { reading } });
        AccountId member = await _test.AddMemberAsync("Member");
        Assert.Equal("general", await ListChannelsAsync(member));

        var list = new Request { ListChannelRules = new ListChannelRulesRequest { ChannelId = channel } };
        RepeatedField<ChannelRule> rules = (await _test.SucceedAsync(_test.Owner, list)).ChannelRuleList.Rules;
        Assert.Equal(2, rules.Count);
        Assert.Contains(rules, rule => rule.RoleId == user && Assert.Single(rule.Levels).Equals(hidden));
        Assert.Contains(rules, rule => rule.GroupId == group && Assert.Single(rule.Levels).Equals(reading));

        await _test.SetRuleAsync(channel, new ChannelRule { RoleId = user });
        Assert.Equal("general secret", await ListChannelsAsync(member));
        Assert.Single((await _test.SucceedAsync(_test.Owner, list)).ChannelRuleList.Rules);
    }

    [Fact]
    public async Task VoiceRule_HidesAVoiceChannel()
    {
        ulong user = await _test.FindRoleAsync(RoleKind.User);
        var request = new CreateChannelRequest
        {
            Kind = ChannelKind.Voice,
            Name = "talk",
            Rules = { new ChannelRule { RoleId = user, Levels = { TestServers.Level(Permission.Voice, 0) } } },
        };
        await _test.SucceedAsync(_test.Owner, new Request { CreateChannel = request });
        AccountId member = await _test.AddMemberAsync("Member");

        Assert.Equal("general", await ListChannelsAsync(member));
        Assert.Equal("general talk", await ListChannelsAsync(_test.Owner));
    }

    [Fact]
    public async Task RoleLevels_AreOnlyShownToThoseWhoMayAssignRoles()
    {
        AccountId member = await _test.AddMemberAsync("Member");
        AccountId helper = await _test.AddMemberAsync(
            "Helper",
            [TestServers.Level(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsAssign)]);

        Assert.All((await _test.LoadAsync(member)).Roles.Roles, role => Assert.Empty(role.Levels));
        Assert.All((await _test.LoadAsync(helper)).Roles.Roles, role => Assert.Equal(16, role.Levels.Count));
    }

    [Fact]
    public async Task Setting_StaysWithinTheLimitsOfTheNode()
    {
        await _test.SucceedAsync(_test.Owner, SetSetting(ServerSetting.FileMegabytes, 10));
        Assert.Equal(ErrorCode.OutsideLimits,
            await _test.FailAsync(_test.Owner, SetSetting(ServerSetting.FileMegabytes, 26)));
        Assert.Equal(ErrorCode.InvalidRequest, await _test.FailAsync(_test.Owner, SetSetting((ServerSetting)99, 1)));

        // A stricter limit counts at once, and what the Server had chosen comes back when it is lifted.
        Assert.Equal((10u, 25u), await ReadSettingAsync(ServerSetting.FileMegabytes));
        await LimitAsync(highest: 5);
        Assert.Equal((5u, 5u), await ReadSettingAsync(ServerSetting.FileMegabytes));
        await LimitAsync(highest: null);
        Assert.Equal((10u, 25u), await ReadSettingAsync(ServerSetting.FileMegabytes));

        await _test.SucceedAsync(_test.Owner, SetSetting(ServerSetting.FileMegabytes, null));
        Assert.Equal((25u, 25u), await ReadSettingAsync(ServerSetting.FileMegabytes));
    }

    [Fact]
    public async Task HandOver_KeepsTheFormerOwnerAsAdmin()
    {
        AccountId anna = await _test.AddMemberAsync("Anna");
        var handOver = new HandOverServerRequest { NewOwnerId = (ulong)anna.Value };
        await _test.SucceedAsync(_test.Owner, new Request { HandOverServer = handOver });

        Assert.True((await _test.FindAccessAsync(anna))!.IsOwner);
        Assert.True((await _test.FindAccessAsync(anna))!.IsAdmin);
        Assert.False((await _test.FindAccessAsync(_test.Owner))!.IsOwner);
        Assert.True((await _test.FindAccessAsync(_test.Owner))!.IsAdmin);
        await _test.SucceedAsync(_test.Owner, new Request { LeaveServer = new LeaveServerRequest() });
    }

    [Fact]
    public async Task DeletedServer_CanBeRestoredForThirtyDays()
    {
        AccountId member = await _test.AddMemberAsync("Member");
        ulong channel = await _test.FindFirstChannelAsync();
        await _test.SucceedAsync(_test.Owner, new Request { DeleteServer = new DeleteServerRequest() });
        var load = new Request { LoadServer = new LoadServerRequest() };
        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(member, load));
        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(_test.Owner, load));
        Assert.Equal(
            ErrorCode.NotFound,
            await _test.FailAsync(
                await _test.Accounts.SignUpAsync("Anna", TestEnd),
                new Request { JoinServer = new JoinServerRequest() }));

        await PassAsync(ServerMessages.ArchiveTime - TimeSpan.FromSeconds(1));
        await _test.SucceedAsync(_test.Owner, new Request { RestoreServer = new RestoreServerRequest() });
        Assert.Equal(channel, Assert.Single((await _test.LoadAsync(member)).Access.Channels).ChannelId);

        await _test.SucceedAsync(_test.Owner, new Request { DeleteServer = new DeleteServerRequest() });
        await PassAsync(ServerMessages.ArchiveTime);
        var restore = new Request { RestoreServer = new RestoreServerRequest() };
        Assert.Equal(ErrorCode.NotFound, await _test.FailAsync(_test.Owner, restore));
        string[] tables = ["servers", "roles", "channels", "server_members", "action_log", "role_levels"];
        foreach (string table in tables)
        {
            Assert.Equal(0L, await _test.Accounts.ReadAsync($"SELECT COUNT(*) FROM {table}", TestEnd));
        }
    }

    [Fact]
    public async Task Log_NamesWhoDidWhatToWhomAndWhy()
    {
        AccountId member = await _test.AddMemberAsync("Member");
        var remove = new RemoveMemberRequest { AccountId = (ulong)member.Value, Reason = "Inactive" };
        await _test.SucceedAsync(_test.Owner, new Request { RemoveMember = remove });
        await _test.CreateChannelAsync("news");

        RepeatedField<LogEntry> log = await _test.ReadLogAsync();

        Assert.Equal(
            [LoggedAction.ChannelCreated, LoggedAction.MemberRemoved, LoggedAction.ServerCreated],
            log.Select(entry => entry.Action));
        Assert.Equal("news", log[0].Subject);
        Assert.Equal(("Owner", "Member", "Inactive", false),
            (log[1].ActorName, log[1].AccountName, log[1].Reason, log[1].IsByNodeAdmin));
    }

    [Fact]
    public async Task Account_ThatOwnsAServer_CannotBeDeletedBeforeItIsHandedOver()
    {
        Assert.Equal(ArchiveResult.OwnsServer, await ArchiveAsync(_test.Owner));

        await _test.SucceedAsync(_test.Owner, new Request { DeleteServer = new DeleteServerRequest() });
        Assert.Equal(ArchiveResult.Archived, await ArchiveAsync(_test.Owner));
    }

    [Fact]
    public async Task DeletedAccount_DisappearsFromItsServersButNotFromTheirLogs()
    {
        AccountId anna = await _test.AddMemberAsync("Anna");
        await _test.SetRoleAsync(_test.Owner, anna, await _test.FindRoleAsync(RoleKind.Admin));
        await _test.SucceedAsync(anna, new Request { CreateCategory = new CreateCategoryRequest { Name = "x" } });
        Assert.Equal(ArchiveResult.Archived, await ArchiveAsync(anna));
        Assert.DoesNotContain(await ListMembersAsync(), member => member.Username == "Anna");

        _test.Accounts.Clock.Now += TimeSpan.FromDays(31);
        await _test.Accounts.Database.WriteAsync(
            connection => AccountArchive.Empty(connection, _test.Accounts.Clock.Now),
            TestEnd);

        Assert.Equal("Owner", Assert.Single(await ListMembersAsync()).Username);
        LogEntry entry = (await _test.ReadLogAsync())[0];
        Assert.Equal(((ulong)anna.Value, ""), (entry.ActorId, entry.ActorName));
    }

    private static Request Create(string name)
    {
        return new Request
        {
            CreateServer = new CreateServerRequest { Name = name, DisplayName = "x", JoinMode = JoinMode.Invite },
        };
    }

    private static Request SetSetting(ServerSetting setting, uint? value)
    {
        var change = new ChangeSettingRequest { Setting = setting };
        if (value is uint chosen)
        {
            change.Value = chosen;
        }

        return new Request { ChangeSetting = change };
    }

    private async Task ChooseCreationAsync(ServerCreationMode mode, int limit)
    {
        await _test.Accounts.Database.WriteAsync(
            connection =>
            {
                ServerCreation.Save(connection, mode, limit);
                return true;
            },
            TestEnd);
    }

    private async Task LimitAsync(long? highest)
    {
        await _test.Accounts.Database.WriteAsync(
            connection =>
            {
                SettingStore.SetLimit(connection, new ServerNumber(1), ServerSetting.FileMegabytes, highest);
                return true;
            },
            TestEnd);
    }

    private async Task<(uint Value, uint Highest)> ReadSettingAsync(ServerSetting setting)
    {
        var read = new Request { ReadSettings = new ReadSettingsRequest() };
        SettingValue value = (await _test.SucceedAsync(_test.Owner, read)).SettingList.Settings
            .Single(one => one.Setting == setting);
        return (value.Value, value.Highest);
    }

    private async Task<ulong> CreateCategoryAsync(string name)
    {
        var request = new CreateCategoryRequest { Name = name };
        return (await _test.SucceedAsync(_test.Owner, new Request { CreateCategory = request })).CreatedId;
    }

    private async Task ChangeChannelAsync(ulong channel, string name, uint position, ulong category = 0)
    {
        var change = new ChangeChannelRequest
        {
            ChannelId = channel,
            Name = name,
            Position = position,
            CategoryId = category,
        };
        await _test.SucceedAsync(_test.Owner, new Request { ChangeChannel = change });
    }

    private async Task<string> ListChannelsAsync(AccountId account)
    {
        return string.Join(' ', (await _test.LoadAsync(account)).Access.Channels.Select(channel => channel.Name));
    }

    private async Task<IReadOnlyList<Member>> ListMembersAsync()
    {
        var list = new Request { ListMembers = new ListMembersRequest() };
        return (await _test.SucceedAsync(_test.Owner, list)).MemberList.Members;
    }

    private async Task<ArchiveResult> ArchiveAsync(AccountId account)
    {
        return await _test.Accounts.Database.WriteAsync(
            connection => AccountArchive.Add(connection, account, deletesMessages: false, _test.Accounts.Clock.Now),
            TestEnd);
    }

    private async Task PassAsync(TimeSpan time)
    {
        _test.Accounts.Clock.Now += time;
        await _test.Accounts.Database.WriteAsync(
            connection => ServerCleaner.RemoveOld(connection, _test.Accounts.Clock.Now),
            TestEnd);
        await _test.Accounts.RemoveMessagesAsync(TestEnd);
    }
}
