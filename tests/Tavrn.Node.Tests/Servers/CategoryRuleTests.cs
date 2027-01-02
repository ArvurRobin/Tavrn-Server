using Tavrn.Node.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Servers;

/// <summary>A category can have rules that count in all of its channels.</summary>
public sealed class CategoryRuleTests : IAsyncLifetime
{
    private readonly TestServers _test = new();
    private AccountId _anna;
    private ulong _userRole;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        _anna = await _test.AddMemberAsync("Anna");
        _userRole = await _test.FindRoleAsync(RoleKind.User);
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task PrivateCategory_HidesItsChannelsFromTheStart()
    {
        ulong category = await CreateCategoryAsync("staff", HideFrom(_userRole));
        ulong first = await CreateChannelAsync("first", category);
        Assert.Equal(["general"], await ListVisibleAsync());

        await SetRuleAsync(category, new ChannelRule { RoleId = _userRole });
        Assert.Equal(["general", "first"], await ListVisibleAsync());

        await SetRuleAsync(category, HideFrom(_userRole));
        Assert.Equal(["general"], await ListVisibleAsync());

        // What the channel says itself counts more.
        var open = new ChannelRule
        {
            RoleId = _userRole,
            Levels = { TestServers.Level(Permission.Messages, PermissionLevels.MessagesRead) },
        };
        await _test.SetRuleAsync(first, open);
        Assert.Equal(["general", "first"], await ListVisibleAsync());
        Assert.Equal(LoggedAction.CategoryRuleChanged, (await _test.ReadLogAsync())[1].Action);
    }

    [Fact]
    public async Task Rules_AreListedForTheCategory()
    {
        ulong category = await CreateCategoryAsync("staff", HideFrom(_userRole));

        var list = new ListCategoryRulesRequest { CategoryId = category };
        Reply reply = await _test.SucceedAsync(_test.Owner, new Request { ListCategoryRules = list });

        ChannelRule rule = Assert.Single(reply.ChannelRuleList.Rules);
        Assert.Equal(HideFrom(_userRole), rule);
    }

    [Fact]
    public async Task DeletedCategory_LeavesItsRulesToItsChannels()
    {
        ulong category = await CreateCategoryAsync("staff", HideFrom(_userRole));
        ulong channel = await CreateChannelAsync("first", category);

        var delete = new DeleteCategoryRequest { CategoryId = category };
        await _test.SucceedAsync(_test.Owner, new Request { DeleteCategory = delete });

        Assert.Equal(["general"], await ListVisibleAsync());
        var list = new ListChannelRulesRequest { ChannelId = channel };
        Reply reply = await _test.SucceedAsync(_test.Owner, new Request { ListChannelRules = list });
        Assert.Equal(HideFrom(_userRole), Assert.Single(reply.ChannelRuleList.Rules));
    }

    [Fact]
    public async Task MovingAChannel_ChangesWhoSeesIt()
    {
        ulong category = await CreateCategoryAsync("staff", HideFrom(_userRole));
        ulong channel = await CreateChannelAsync("first", category: 0);
        Assert.Equal(["general", "first"], await ListVisibleAsync());

        await _test.SucceedAsync(_test.Owner, Move(channel, category));
        Assert.Equal(["general"], await ListVisibleAsync());
        await _test.SucceedAsync(_test.Owner, Move(channel, category: 0));
        Assert.Equal(["general", "first"], await ListVisibleAsync());
    }

    [Fact]
    public async Task MovingAChannel_NeedsThePermissionForRulesIfItChangesThem()
    {
        ulong secret = await CreateCategoryAsync("staff", HideFrom(_userRole));
        ulong normal = await CreateCategoryAsync("normal");
        ulong channel = await CreateChannelAsync("first", category: 0);
        AccountId editor = await _test.AddMemberAsync(
            "Editor",
            [
                TestServers.Level(Permission.Messages, PermissionLevels.MessagesSend),
                TestServers.Level(Permission.Channels, PermissionLevels.ChannelsEdit),
            ]);

        await _test.SucceedAsync(editor, Move(channel, normal));
        Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(editor, Move(channel, secret)));
        await _test.SucceedAsync(_test.Owner, Move(channel, secret));
        Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(editor, Move(channel, normal)));
    }

    [Fact]
    public async Task Nobody_GivesMoreThanTheyHave()
    {
        ulong category = await CreateCategoryAsync("staff");
        await CreateChannelAsync("first", category);
        AccountId author = await _test.AddMemberAsync(
            "Author",
            [
                TestServers.Level(Permission.Messages, PermissionLevels.MessagesSend),
                TestServers.Level(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange),
            ]);
        var moderating = new ChannelRule
        {
            AccountId = (ulong)_anna.Value,
            Levels = { TestServers.Level(Permission.ModerateMessages, PermissionLevels.ModerateMessagesDelete) },
        };
        var own = new ChannelRule { AccountId = (ulong)author.Value, Levels = { moderating.Levels } };

        Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, SetRule(category, moderating)));
        Assert.Equal(ErrorCode.NotAllowed, await _test.FailAsync(author, SetRule(category, own)));
        await _test.SucceedAsync(author, SetRule(category, HideFrom(_userRole)));
        Assert.Equal(["general"], await ListVisibleAsync());
    }

    [Fact]
    public async Task Rules_GoWithTheRoleAndWithTheMember()
    {
        ulong category = await CreateCategoryAsync("staff");
        ulong role = await _test.CreateRoleAsync("Helper", []);
        await SetRuleAsync(category, HideFrom(role));
        await SetRuleAsync(
            category,
            new ChannelRule
            {
                AccountId = (ulong)_anna.Value,
                Levels = { TestServers.Level(Permission.Messages, level: 0) },
            });

        var delete = new DeleteRoleRequest { RoleId = role };
        await _test.SucceedAsync(_test.Owner, new Request { DeleteRole = delete });
        await _test.SucceedAsync(_anna, new Request { LeaveServer = new LeaveServerRequest() });

        object? left = await _test.Accounts.ReadAsync(
            "SELECT COUNT(*) FROM category_levels",
            TestContext.Current.CancellationToken);
        Assert.Equal(0L, left);
    }

    private static ChannelRule HideFrom(ulong role)
    {
        return new ChannelRule { RoleId = role, Levels = { TestServers.Level(Permission.Messages, level: 0) } };
    }

    private async Task<ulong> CreateCategoryAsync(string name, params ChannelRule[] rules)
    {
        var create = new CreateCategoryRequest { Name = name, Rules = { rules } };
        return (await _test.SucceedAsync(_test.Owner, new Request { CreateCategory = create })).CreatedId;
    }

    private async Task<ulong> CreateChannelAsync(string name, ulong category)
    {
        var create = new CreateChannelRequest { Kind = ChannelKind.Text, Name = name, CategoryId = category };
        return (await _test.SucceedAsync(_test.Owner, new Request { CreateChannel = create })).CreatedId;
    }

    private async Task SetRuleAsync(ulong category, ChannelRule rule)
    {
        await _test.SucceedAsync(_test.Owner, SetRule(category, rule));
    }

    private static Request SetRule(ulong category, ChannelRule rule)
    {
        return new Request { SetCategoryRule = new SetCategoryRuleRequest { CategoryId = category, Rule = rule } };
    }

    private static Request Move(ulong channel, ulong category)
    {
        var move = new ChangeChannelRequest
        {
            ChannelId = channel,
            Name = "first",
            CategoryId = category,
            Position = 9,
        };
        return new Request { ChangeChannel = move };
    }

    private async Task<IEnumerable<string>> ListVisibleAsync()
    {
        return (await _test.LoadAsync(_anna)).Access.Channels.Select(channel => channel.Name);
    }
}
