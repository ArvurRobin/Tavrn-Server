using Google.Protobuf.Collections;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>What members do with the rules that only count in one channel or category.</summary>
internal static class RuleActions
{
    private const int MostRules = 100;

    public static Reply List(ServerContext context, ListChannelRulesRequest request)
    {
        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsAssign);
        return List(context, new RulePlace((long)ChannelActions.FindVisible(context, request.ChannelId).ChannelId));
    }

    public static Reply List(ServerContext context, ListCategoryRulesRequest request)
    {
        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsAssign);
        Category category = CategoryActions.FindVisible(context, request.CategoryId);
        return List(context, new RulePlace((long)category.CategoryId, IsCategory: true));
    }

    public static Reply Set(ServerContext context, SetChannelRuleRequest request)
    {
        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange);
        Channel channel = ChannelActions.FindVisible(context, request.ChannelId);
        long id = (long)channel.ChannelId;
        RuleTarget target = Set(
            context,
            new RulePlace(id),
            request.Rule,
            context.Access.Profile.GetChannelLevels(id));
        Finish(context, LoggedAction.ChannelRuleChanged, target, channel.Name);
        return new Reply();
    }

    public static Reply Set(ServerContext context, SetCategoryRuleRequest request)
    {
        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange);
        Category category = CategoryActions.FindVisible(context, request.CategoryId);

        // Also counts for channels that do not exist yet, so the limit is what the member may do on the whole Server.
        RuleTarget target = Set(
            context,
            new RulePlace((long)category.CategoryId, IsCategory: true),
            request.Rule,
            GetServerLevels(context));
        Finish(context, LoggedAction.CategoryRuleChanged, target, category.Name);
        return new Reply();
    }

    /// <summary>
    /// Adds the rules that a new channel or category starts with. They can give what the member may do on the whole
    /// Server, because nobody had anything in it before.
    /// </summary>
    public static void AddFirst(
        ServerContext context,
        ServerLayout layout,
        RulePlace place,
        RepeatedField<ChannelRule> rules)
    {
        if (rules.Count == 0)
        {
            return;
        }

        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange);
        ServerContext.Require(rules.Count <= MostRules, ErrorCode.TooMany);
        var targets = new HashSet<RuleTarget>(rules.Count);
        ReadOnlySpan<byte> own = GetServerLevels(context);
        foreach (ChannelRule rule in rules)
        {
            (RuleTarget target, byte[] levels) = Read(context, layout, rule);
            ServerContext.Require(targets.Add(target), ErrorCode.InvalidRequest);
            ServerContext.Require(
                Levels.CanGive(new byte[PermissionRules.ChannelCount], Levels.ReplaceNotSet(levels), own),
                ErrorCode.NotAllowed);
            RuleStore.Set(context.Connection, context.Server, place, target, levels);
        }
    }

    /// <summary>
    /// Checks the move of a channel out of a category with rules or into one, after it has happened. It changes who can
    /// do what, just like changing the rules themselves.
    /// </summary>
    /// <param name="context">Who moves it.</param>
    /// <param name="before">How things were before the move.</param>
    /// <param name="categories">The old category and the new one.</param>
    public static void CheckMove(ServerContext context, ServerLayout before, params ReadOnlySpan<ulong> categories)
    {
        var targets = new HashSet<RuleTarget>();
        foreach (ulong category in categories)
        {
            targets.UnionWith(RuleStore.ListTargets(
                context.Connection,
                context.Server,
                new RulePlace((long)category, IsCategory: true)));
        }

        if (targets.Count == 0)
        {
            return;
        }

        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange);
        ServerLayout after = context.ReadLayoutAgain();
        foreach (RuleTarget target in targets)
        {
            CheckTarget(context, before, target);
            context.RequireOwnRights(
                CreateProfile(context, before, target),
                CreateProfile(context, after, target));
        }

        context.RequireNoOwnGain();
    }

    /// <summary>Gives the channels of a category its rules as their own, so that nothing changes without it.</summary>
    public static void KeepRules(ServerContext context, ulong category, IReadOnlyList<long> channels)
    {
        ServerLayout layout = context.Permissions.GetLayout(context.Connection, context.Server);
        var place = new RulePlace((long)category, IsCategory: true);
        foreach (RuleTarget target in RuleStore.ListTargets(context.Connection, context.Server, place))
        {
            foreach (long channel in channels)
            {
                byte[] levels = layout.FindCombinedRule(channel, target)!;
                RuleStore.Set(context.Connection, context.Server, new RulePlace(channel), target, levels);
            }
        }
    }

    private static ReadOnlySpan<byte> GetServerLevels(ServerContext context)
    {
        return context.Access.Profile.ServerLevels[..PermissionRules.ChannelCount];
    }

    private static Reply List(ServerContext context, RulePlace place)
    {
        ServerLayout layout = context.Permissions.GetLayout(context.Connection, context.Server);
        IEnumerable<ChannelRule> rules = RuleStore.ListTargets(context.Connection, context.Server, place)
            .Select(target => Describe(target, layout.FindRule(place.Id, target)!));
        return new Reply { ChannelRuleList = new ChannelRuleList { Rules = { rules } } };
    }

    /// <summary>Replaces a rule, if that gives nobody more than the member may give.</summary>
    /// <param name="context">Who changes it.</param>
    /// <param name="place">Where it counts.</param>
    /// <param name="rule">The new rule.</param>
    /// <param name="own">What the member can give there.</param>
    /// <returns>Whom the rule is for.</returns>
    private static RuleTarget Set(
        ServerContext context,
        RulePlace place,
        ChannelRule? rule,
        ReadOnlySpan<byte> own)
    {
        ServerLayout layout = context.Permissions.GetLayout(context.Connection, context.Server);
        (RuleTarget target, byte[] levels) = Read(context, layout, rule);
        List<RuleTarget> targets = RuleStore.ListTargets(context.Connection, context.Server, place);
        ServerContext.Require(targets.Contains(target) || targets.Count < MostRules, ErrorCode.TooMany);

        // The rule itself cannot contain more than the member has, whoever it concerns today. Apart from that, removing
        // a rule can also give something back.
        byte[] before = layout.FindRule(place.Id, target) is byte[] known
            ? Levels.ReplaceNotSet(known)
            : new byte[PermissionRules.ChannelCount];
        ServerContext.Require(
            Levels.CanGive(before, Levels.ReplaceNotSet(levels), own),
            ErrorCode.NotAllowed);
        RuleStore.Set(context.Connection, context.Server, place, target, levels);
        context.RequireOwnRights(
            CreateProfile(context, layout, target),
            CreateProfile(context, context.ReadLayoutAgain(), target));
        context.RequireNoOwnGain();
        return target;
    }

    private static void Finish(ServerContext context, LoggedAction action, RuleTarget target, string name)
    {
        context.Log(
            action,
            target.Kind == RuleTargetKind.Account ? new AccountId(target.Id) : null,
            name);
        context.FinishAccessChange();
    }

    /// <summary>Reads a rule from a request, and checks whether the member may decide about its target.</summary>
    private static (RuleTarget Target, byte[] Levels) Read(
        ServerContext context,
        ServerLayout layout,
        ChannelRule? rule)
    {
        byte[]? levels = rule is null
            ? null
            : Levels.TryRead(rule.Levels, PermissionRules.ChannelCount, Levels.NotSet);
        ServerContext.Require(levels is not null, ErrorCode.InvalidRequest);
        RuleTarget target = rule!.TargetCase switch
        {
            ChannelRule.TargetOneofCase.RoleId => new RuleTarget(RuleTargetKind.Role, (long)rule.RoleId),
            ChannelRule.TargetOneofCase.GroupId => new RuleTarget(RuleTargetKind.Group, (long)rule.GroupId),
            ChannelRule.TargetOneofCase.AccountId => new RuleTarget(RuleTargetKind.Account, (long)rule.AccountId),
            _ => throw new RefusedException(ErrorCode.InvalidRequest),
        };

        CheckTarget(context, layout, target);
        return (target, levels!);
    }

    /// <summary>Checks whether the member may decide about someone.</summary>
    private static void CheckTarget(ServerContext context, ServerLayout layout, RuleTarget target)
    {
        switch (target.Kind)
        {
            case RuleTargetKind.Role:
                RoleLayout? role = layout.FindRole(target.Id);
                ServerContext.Require(role is not null, ErrorCode.NotFound);

                // Admins may do everything in every channel, so a rule for them would mean nothing.
                ServerContext.Require(!role!.IsAdmin, ErrorCode.InvalidRequest);
                ServerContext.Require(context.Access.StandsAbove(role), ErrorCode.NotAllowed);
                break;

            case RuleTargetKind.Group:
                ServerContext.Require(layout.FindGroup(target.Id) is not null, ErrorCode.NotFound);
                break;

            default:
                MemberActions.FindManageable(context, (ulong)target.Id);
                break;
        }
    }

    private static AccessProfile CreateProfile(ServerContext context, ServerLayout layout, RuleTarget target)
    {
        return target.Kind switch
        {
            RuleTargetKind.Role => layout.CreateProfileOfRole(layout.FindRole(target.Id)!),
            RuleTargetKind.Group => layout.CreateProfileOfGroup(target.Id),
            _ => MemberActions.CreateProfile(context, layout, new AccountId(target.Id)),
        };
    }

    private static ChannelRule Describe(RuleTarget target, byte[] levels)
    {
        var rule = new ChannelRule { Levels = { Levels.Describe(levels) } };
        switch (target.Kind)
        {
            case RuleTargetKind.Role:
                rule.RoleId = (ulong)target.Id;
                break;

            case RuleTargetKind.Group:
                rule.GroupId = (ulong)target.Id;
                break;

            default:
                rule.AccountId = (ulong)target.Id;
                break;
        }

        return rule;
    }
}
