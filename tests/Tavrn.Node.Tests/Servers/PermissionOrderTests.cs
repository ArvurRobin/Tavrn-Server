using Tavrn.Node.Accounts;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Servers;

/// <summary>
/// Checks every permission at every level, and the order in which the settings of a Server count. The table of levels
/// is written out again here, so that nobody changes it in the program by accident.
/// </summary>
public sealed class PermissionOrderTests
{
    private const long TextChannel = 10;
    private const long VoiceChannel = 11;
    private const long TextCategory = 12;
    private const long AccountNumber = 1_234_567;
    private const long RoleId = 20;
    private const long FirstGroup = 30;
    private const long SecondGroup = 31;

    private static readonly DateTimeOffset s_now = new(2027, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccountId s_account = new(AccountNumber);

    /// <summary>Every permission with its highest level, the default of a user, and what stays in a time-out.</summary>
    private static readonly (Permission Permission, int Highest, int User, int TimeOut)[] s_table =
    [
        (Permission.Messages, 2, 2, 1),
        (Permission.Files, 2, 2, 1),
        (Permission.Expressions, 1, 1, 0),
        (Permission.ThreadsAndPolls, 2, 2, 0),
        (Permission.Mentions, 2, 1, 0),
        (Permission.ModerateMessages, 2, 0, 0),
        (Permission.Voice, 2, 2, 1),
        (Permission.ModerateVoice, 2, 0, 0),
        (Permission.Repositories, 2, 1, 0),
        (Permission.AddingMembers, 2, 0, 0),
        (Permission.ModerateMembers, 3, 0, 0),
        (Permission.Channels, 2, 0, 0),
        (Permission.RolesAndGroups, 2, 0, 0),
        (Permission.Bots, 2, 0, 0),
        (Permission.ServerSettings, 2, 0, 0),
        (Permission.ActionLog, 1, 0, 0),
    ];

    private readonly RoleLayout _role = new(RoleId, RoleKind.Custom, Rank: 1, new byte[PermissionRules.Count]);

    private readonly Dictionary<long, byte[]> _groups = new()
    {
        [FirstGroup] = new byte[PermissionRules.Count],
        [SecondGroup] = new byte[PermissionRules.Count],
    };

    private readonly Dictionary<(long Place, RuleTarget Target), byte[]> _rules = [];

    public static TheoryData<Permission, int> EveryLevel()
    {
        var data = new TheoryData<Permission, int>();
        foreach ((Permission permission, int highest, _, _) in s_table)
        {
            for (int level = 0; level <= highest; level++)
            {
                data.Add(permission, level);
            }
        }

        return data;
    }

    public static TheoryData<Permission, int> EveryLevelOfAChannel()
    {
        return [.. EveryLevel().Where(row => row.Data.Item1 <= Permission.ModerateVoice)];
    }

    [Fact]
    public void Table_IsTheOneOfTheConcept()
    {
        IEnumerable<Permission> known = Enum.GetValues<Permission>().Where(PermissionRules.IsKnown);

        Assert.Equal(s_table.Select(entry => entry.Permission), known);
        Assert.All(s_table, entry =>
        {
            Assert.Equal(entry.Highest, PermissionRules.GetHighestLevel(entry.Permission));
            Assert.Equal(entry.User, PermissionRules.GetUserLevel(entry.Permission));
            Assert.Equal(entry.TimeOut, PermissionRules.GetTimeOutLevel(entry.Permission));
        });
    }

    [Theory]
    [MemberData(nameof(EveryLevel))]
    public void Role_GivesExactlyItsLevel(Permission permission, int level)
    {
        _role.Levels[(int)permission] = (byte)level;

        AssertLevel(permission, level, CreateAccess());
    }

    [Theory]
    [MemberData(nameof(EveryLevel))]
    public void HighestLevelOfRoleAndGroups_CountsOnTheServer(Permission permission, int level)
    {
        int highest = PermissionRules.GetHighestLevel(permission);

        // Once the role has the highest level, and once each of the groups.
        byte[][] places = [_role.Levels, _groups[FirstGroup], _groups[SecondGroup]];
        foreach (byte[] place in places)
        {
            Array.ForEach(places, other => other[(int)permission] = (byte)Math.Min(level, highest - 1));
            place[(int)permission] = (byte)highest;

            AssertLevel(permission, highest, CreateAccess());
        }
    }

    [Theory]
    [MemberData(nameof(EveryLevelOfAChannel))]
    public void RuleOfTheRole_CountsBeforeTheServer(Permission permission, int level)
    {
        SetServerLevelsToTheOpposite(permission, level);
        AddRule(RuleTargetKind.Role, RoleId, permission, level);

        AssertOnlyInTheTextChannel(permission, level);
    }

    [Theory]
    [MemberData(nameof(EveryLevelOfAChannel))]
    public void HighestRuleOfTheGroups_CountsBeforeTheRuleOfTheRole(Permission permission, int level)
    {
        SetServerLevelsToTheOpposite(permission, level);
        AddRule(RuleTargetKind.Role, RoleId, permission, Opposite(permission, level));
        AddRule(RuleTargetKind.Group, FirstGroup, permission, 0);
        AddRule(RuleTargetKind.Group, SecondGroup, permission, level);

        AssertOnlyInTheTextChannel(permission, level);
    }

    [Theory]
    [MemberData(nameof(EveryLevelOfAChannel))]
    public void RuleOfTheAccount_CountsBeforeEverythingElse(Permission permission, int level)
    {
        SetServerLevelsToTheOpposite(permission, level);
        int opposite = Opposite(permission, level);
        AddRule(RuleTargetKind.Role, RoleId, permission, opposite);
        AddRule(RuleTargetKind.Group, FirstGroup, permission, opposite);
        AddRule(RuleTargetKind.Group, SecondGroup, permission, opposite);
        AddRule(RuleTargetKind.Account, s_account.Value, permission, level);

        AssertOnlyInTheTextChannel(permission, level);
    }

    [Theory]
    [MemberData(nameof(EveryLevelOfAChannel))]
    public void RuleThatLeavesThePermissionOpen_ChangesNothing(Permission permission, int level)
    {
        _role.Levels[(int)permission] = (byte)level;
        Permission other = permission == Permission.Messages ? Permission.Files : Permission.Messages;
        AddRule(RuleTargetKind.Role, RoleId, other, 1);
        AddRule(RuleTargetKind.Group, FirstGroup, other, 1);
        AddRule(RuleTargetKind.Account, s_account.Value, other, 1);

        AssertChannelLevel(TextChannel, permission, level, CreateAccess());
    }

    [Fact]
    public void RulesOfOthers_DoNotCount()
    {
        _role.Levels[(int)Permission.Messages] = 1;
        AddRule(RuleTargetKind.Role, RoleId + 1, Permission.Messages, 2);
        AddRule(RuleTargetKind.Group, SecondGroup + 1, Permission.Messages, 2);
        AddRule(RuleTargetKind.Account, s_account.Value + 1, Permission.Messages, 2);

        // The same number means something else for each kind.
        AddRule(RuleTargetKind.Account, RoleId, Permission.Messages, 2);

        AssertChannelLevel(TextChannel, Permission.Messages, 1, CreateAccess());
    }

    [Theory]
    [MemberData(nameof(EveryLevel))]
    public void Admin_AlwaysHasTheHighestLevel(Permission permission, int level)
    {
        int highest = PermissionRules.GetHighestLevel(permission);
        var admin = new RoleLayout(RoleId, RoleKind.Admin, RoleLayout.AdminRank, new byte[PermissionRules.Count]);
        if (PermissionRules.CanBeSetPerChannel(permission))
        {
            AddRule(RuleTargetKind.Account, s_account.Value, permission, level);
        }

        MemberAccess access = CreateAccess(admin, timedOutUntil: s_now.AddDays(1));

        AssertLevel(permission, highest, access);
        if (PermissionRules.CanBeSetPerChannel(permission))
        {
            AssertChannelLevel(TextChannel, permission, highest, access);
        }
    }

    [Theory]
    [MemberData(nameof(EveryLevel))]
    public void TimeOut_OnlyLeavesReadingDownloadingAndListening(Permission permission, int level)
    {
        _role.Levels[(int)permission] = (byte)level;
        int remaining = Math.Min(level, s_table.Single(entry => entry.Permission == permission).TimeOut);

        AssertLevel(permission, remaining, CreateAccess(_role, timedOutUntil: s_now.AddMilliseconds(1)));
        if (PermissionRules.CanBeSetPerChannel(permission))
        {
            MemberAccess access = CreateAccess(_role, timedOutUntil: s_now.AddMilliseconds(1));
            AssertChannelLevel(TextChannel, permission, remaining, access);
        }

        // It ends by itself.
        AssertLevel(permission, level, CreateAccess(_role, timedOutUntil: s_now));
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, true, false)]
    [InlineData(0, 1, false, true)]
    public void Channel_IsOnlyVisibleToThoseWhoMayReadOrListen(
        byte messages,
        byte voice,
        bool seesText,
        bool seesVoice)
    {
        _role.Levels[(int)Permission.Messages] = messages;
        _role.Levels[(int)Permission.Voice] = voice;
        MemberAccess access = CreateAccess();

        Assert.Equal((seesText, seesVoice), (access.CanSee(TextChannel), access.CanSee(VoiceChannel)));
    }

    [Fact]
    public void UnknownChannel_AllowsNothing()
    {
        var admin = new RoleLayout(RoleId, RoleKind.Admin, RoleLayout.AdminRank, new byte[PermissionRules.Count]);
        MemberAccess access = CreateAccess(admin);

        Assert.False(access.CanSee(99));
        Assert.False(access.CanInChannel(99, Permission.Messages, PermissionLevels.MessagesRead, s_now));
    }

    [Fact]
    public void Check_NeedsNoMemory()
    {
        MemberAccess access = CreateAccess(_role, timedOutUntil: s_now.AddDays(1));
        Check(access);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Check(access);
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Theory]
    [InlineData((int)RuleTargetKind.Role, RoleId)]
    [InlineData((int)RuleTargetKind.Group, FirstGroup)]
    [InlineData((int)RuleTargetKind.Account, AccountNumber)]
    public void RuleOfACategory_CountsInItsChannelsUntilTheyHaveTheirOwn(int kind, long target)
    {
        var targetKind = (RuleTargetKind)kind;
        AddRule(targetKind, target, Permission.Messages, PermissionLevels.MessagesSend, TextCategory);

        AssertChannelLevel(TextChannel, Permission.Messages, PermissionLevels.MessagesSend, CreateAccess());
        AssertChannelLevel(VoiceChannel, Permission.Messages, level: 0, CreateAccess());

        // Only what the channel says about the same permission counts more.
        AddRule(targetKind, target, Permission.Files, level: 1);
        AssertChannelLevel(TextChannel, Permission.Messages, PermissionLevels.MessagesSend, CreateAccess());
        AssertChannelLevel(TextChannel, Permission.Files, level: 1, CreateAccess());

        AddRule(targetKind, target, Permission.Messages, PermissionLevels.MessagesRead);
        AssertChannelLevel(TextChannel, Permission.Messages, PermissionLevels.MessagesRead, CreateAccess());
    }

    [Fact]
    public void RuleOfACategoryForAnAccount_CountsMoreThanOneOfTheChannelForItsRole()
    {
        AddRule(RuleTargetKind.Role, RoleId, Permission.Messages, PermissionLevels.MessagesSend);
        AddRule(RuleTargetKind.Account, AccountNumber, Permission.Messages, level: 0, TextCategory);

        AssertChannelLevel(TextChannel, Permission.Messages, level: 0, CreateAccess());
    }

    private static bool Check(MemberAccess access)
    {
        return access.Can(Permission.Channels, PermissionLevels.ChannelsEdit, s_now)
            | access.CanInChannel(TextChannel, Permission.Messages, PermissionLevels.MessagesSend, s_now)
            | access.CanSee(VoiceChannel);
    }

    private static int Opposite(Permission permission, int level)
    {
        return level == 0 ? PermissionRules.GetHighestLevel(permission) : 0;
    }

    private void SetServerLevelsToTheOpposite(Permission permission, int level)
    {
        byte opposite = (byte)Opposite(permission, level);
        _role.Levels[(int)permission] = opposite;
        _groups[FirstGroup][(int)permission] = opposite;
    }

    private void AddRule(
        RuleTargetKind kind,
        long id,
        Permission permission,
        int level,
        long place = TextChannel)
    {
        byte[] levels = new byte[PermissionRules.ChannelCount];
        levels.AsSpan(1).Fill(Levels.NotSet);
        levels[(int)permission] = (byte)level;
        _rules[(place, new RuleTarget(kind, id))] = levels;
    }

    private void AssertOnlyInTheTextChannel(Permission permission, int level)
    {
        MemberAccess access = CreateAccess();
        AssertChannelLevel(TextChannel, permission, level, access);
        AssertChannelLevel(VoiceChannel, permission, Opposite(permission, level), access);
        AssertLevel(permission, Opposite(permission, level), access);
    }

    private static void AssertLevel(Permission permission, int level, MemberAccess access)
    {
        Assert.True(access.Can(permission, level, s_now));
        Assert.False(access.Can(permission, level + 1, s_now));
    }

    private static void AssertChannelLevel(long channel, Permission permission, int level, MemberAccess access)
    {
        Assert.True(access.CanInChannel(channel, permission, level, s_now));
        Assert.False(access.CanInChannel(channel, permission, level + 1, s_now));
    }

    private MemberAccess CreateAccess()
    {
        return CreateAccess(_role);
    }

    private MemberAccess CreateAccess(RoleLayout role, DateTimeOffset? timedOutUntil = null)
    {
        var channels = new SortedList<long, ChannelLayout>
        {
            [TextChannel] = new ChannelLayout(ChannelKind.Text, TextCategory),
            [VoiceChannel] = new ChannelLayout(ChannelKind.Voice),
        };
        var roles = new Dictionary<long, RoleLayout> { [role.Id] = role };
        var layout = new ServerLayout(roles, _groups, channels, _rules);
        AccessProfile profile = layout.CreateProfile(role, [FirstGroup, SecondGroup], s_account);
        long until = timedOutUntil?.ToUnixTimeMilliseconds() ?? 0;
        return new MemberAccess(s_account, role, isOwner: false, until, profile, layout);
    }
}
