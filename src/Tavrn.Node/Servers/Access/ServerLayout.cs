using Tavrn.Node.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers.Access;

/// <summary>
/// The roles, groups and channels of a Server with their levels, as they were at one moment. It works out what someone
/// with a certain role and certain groups may do.
/// </summary>
internal sealed class ServerLayout
{
    private readonly Dictionary<long, RoleLayout> _roles;
    private readonly Dictionary<long, byte[]> _groups;

    private readonly SortedList<long, ChannelLayout> _channels;
    private readonly long[] _channelIds;
    private readonly Dictionary<(long Place, RuleTarget Target), byte[]> _rules;
    private readonly Dictionary<(long Channel, RuleTarget Target), byte[]> _combinedRules;

    /// <param name="roles">All roles of the Server.</param>
    /// <param name="groups">The levels of each group on the whole Server.</param>
    /// <param name="channels">All channels.</param>
    /// <param name="rules">
    /// The rules of the channels and categories, which never have the same ID. Unset permissions have
    /// <see cref="Levels.NotSet"/>.
    /// </param>
    public ServerLayout(
        Dictionary<long, RoleLayout> roles,
        Dictionary<long, byte[]> groups,
        SortedList<long, ChannelLayout> channels,
        Dictionary<(long Place, RuleTarget Target), byte[]> rules)
    {
        _roles = roles;
        _groups = groups;
        _channels = channels;
        _channelIds = [.. channels.Keys];
        _rules = rules;
        _combinedRules = CombineRules(channels, rules);
    }

    /// <summary>The role that everyone starts with.</summary>
    public RoleLayout UserRole => _roles.Values.First(role => role.Kind == RoleKind.User);

    public RoleLayout AdminRole => _roles.Values.First(role => role.IsAdmin);

    public int RoleCount => _roles.Count;

    public int GroupCount => _groups.Count;

    public int ChannelCount => _channelIds.Length;

    public RoleLayout? FindRole(long role)
    {
        return _roles.GetValueOrDefault(role);
    }

    /// <summary>Returns the levels of a group on the whole Server, or nothing if it does not exist.</summary>
    public byte[]? FindGroup(long group)
    {
        return _groups.GetValueOrDefault(group);
    }

    public bool HasChannel(long channel)
    {
        return _channels.ContainsKey(channel);
    }

    /// <summary>Tells whether a channel has messages, either in itself or in the posts of a forum.</summary>
    public bool HasMessages(long channel)
    {
        return _channels.TryGetValue(channel, out ChannelLayout found) && found.Kind != ChannelKind.Voice;
    }

    public bool IsForum(long channel)
    {
        return _channels.TryGetValue(channel, out ChannelLayout found) && found.Kind == ChannelKind.Forum;
    }

    /// <summary>Tells whether someone with this profile sees the channel at all.</summary>
    public bool IsVisible(AccessProfile profile, long channel)
    {
        if (!_channels.TryGetValue(channel, out ChannelLayout found))
        {
            return false;
        }

        Permission needed = found.Kind == ChannelKind.Voice ? Permission.Voice : Permission.Messages;
        return profile.GetChannelLevels(channel)[(int)needed] > 0;
    }

    /// <summary>Returns the rule that a channel or a category has itself, or nothing if there is none.</summary>
    public byte[]? FindRule(long place, RuleTarget target)
    {
        return _rules.GetValueOrDefault((place, target));
    }

    /// <summary>Returns what counts in a channel for someone, together with what its category says.</summary>
    public byte[]? FindCombinedRule(long channel, RuleTarget target)
    {
        return _combinedRules.GetValueOrDefault((channel, target));
    }

    /// <summary>
    /// Works out a profile. This is the only place that knows the order of the settings. In each channel, the first of
    /// these that is set counts: the rule for the account, the highest rule of its groups, the rule of its role, the
    /// highest level of its role and its groups on the whole Server. Where the channel has no rule for one of them, the
    /// rule of its category for the same one takes its place.
    /// </summary>
    public AccessProfile CreateProfile(RoleLayout role, IReadOnlyList<long> groups, AccountId account)
    {
        if (role.IsAdmin)
        {
            return CreateAdminProfile();
        }

        byte[] serverLevels = [.. role.Levels];
        foreach (long group in groups)
        {
            Levels.Raise(serverLevels, _groups[group]);
        }

        byte[] channelLevels = new byte[_channelIds.Length * PermissionRules.ChannelCount];
        Span<byte> groupRules = stackalloc byte[PermissionRules.ChannelCount];
        for (int i = 0; i < _channelIds.Length; i++)
        {
            long channel = _channelIds[i];
            Span<byte> levels = channelLevels.AsSpan(i * PermissionRules.ChannelCount, PermissionRules.ChannelCount);
            serverLevels.AsSpan(0, PermissionRules.ChannelCount).CopyTo(levels);

            // From the weakest to the strongest, so that each overwrites the one before.
            Overwrite(levels, FindCombinedRule(channel, new RuleTarget(RuleTargetKind.Role, role.Id)));
            CombineGroupRules(groupRules, channel, groups);
            Overwrite(levels, groupRules);
            Overwrite(levels, FindCombinedRule(channel, new RuleTarget(RuleTargetKind.Account, account.Value)));
        }

        return new AccessProfile(serverLevels, _channelIds, channelLevels);
    }

    /// <summary>
    /// Works out what a role gives to its members. Together with the same for the time after a change, it shows what
    /// the change gives away.
    /// </summary>
    public AccessProfile CreateProfileOfRole(RoleLayout role)
    {
        return CreateProfile(role, [], default);
    }

    /// <summary>The same for a group. Its members are seen as normal users.</summary>
    /// <param name="group">A group that does not exist gives nothing.</param>
    public AccessProfile CreateProfileOfGroup(long group)
    {
        return CreateProfile(UserRole, _groups.ContainsKey(group) ? [group] : [], default);
    }

    /// <summary>Tells whether any channel or category has a rule only for this account.</summary>
    public bool HasOwnRules(AccountId account)
    {
        var target = new RuleTarget(RuleTargetKind.Account, account.Value);
        return _rules.Keys.Any(key => key.Target == target);
    }

    /// <summary>
    /// Gives each channel the rules of its category. Where both decide about the same permission for the same target,
    /// the channel wins. Done once here, so that working out a profile does not have to look at categories.
    /// </summary>
    private static Dictionary<(long Channel, RuleTarget Target), byte[]> CombineRules(
        SortedList<long, ChannelLayout> channels,
        Dictionary<(long Place, RuleTarget Target), byte[]> rules)
    {
        // Most Servers have few rules, and none of them in a category.
        ILookup<long, RuleTarget> ofCategories = rules.Keys
            .Where(key => !channels.ContainsKey(key.Place))
            .ToLookup(key => key.Place, key => key.Target);
        if (ofCategories.Count == 0)
        {
            return rules;
        }

        var combined = new Dictionary<(long Channel, RuleTarget Target), byte[]>(rules);
        foreach ((long channel, ChannelLayout layout) in channels)
        {
            foreach (RuleTarget target in ofCategories[layout.Category])
            {
                byte[] levels = [.. rules[(layout.Category, target)]];
                Overwrite(levels, rules.GetValueOrDefault((channel, target)));
                combined[(channel, target)] = levels;
            }
        }

        return combined;
    }

    private static void Overwrite(Span<byte> levels, ReadOnlySpan<byte> rule)
    {
        for (int i = 0; i < rule.Length; i++)
        {
            if (rule[i] != Levels.NotSet)
            {
                levels[i] = rule[i];
            }
        }
    }

    private void CombineGroupRules(Span<byte> combined, long channel, IReadOnlyList<long> groups)
    {
        combined.Fill(Levels.NotSet);
        foreach (long group in groups)
        {
            ReadOnlySpan<byte> rule = FindCombinedRule(channel, new RuleTarget(RuleTargetKind.Group, group));
            for (int i = 0; i < rule.Length; i++)
            {
                if (rule[i] != Levels.NotSet && (combined[i] == Levels.NotSet || rule[i] > combined[i]))
                {
                    combined[i] = rule[i];
                }
            }
        }
    }

    private AccessProfile CreateAdminProfile()
    {
        byte[] channelLevels = new byte[_channelIds.Length * PermissionRules.ChannelCount];
        for (int i = 0; i < _channelIds.Length; i++)
        {
            Levels.Highest.AsSpan(0, PermissionRules.ChannelCount)
                .CopyTo(channelLevels.AsSpan(i * PermissionRules.ChannelCount));
        }

        return new AccessProfile(Levels.Highest, _channelIds, channelLevels);
    }
}
