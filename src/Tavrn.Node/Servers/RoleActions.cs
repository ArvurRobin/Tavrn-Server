using Tavrn.Node.Events;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>What members do with roles and groups themselves. Giving them to people is in <see cref="MemberActions"/>.
/// </summary>
internal static class RoleActions
{
    private const int MostRoles = 100;
    private const int MostGroups = 100;

    // 8 bits each for red, green and blue.
    private const uint HighestColor = 0xFFFFFF;

    public static Reply Create(ServerContext context, CreateRoleRequest request)
    {
        ServerLayout layout = RequireChange(context);

        // The new role stands right above the User role. Without a rank of its own, the member could not manage it.
        ServerContext.Require(context.Access.StandsAbove(layout.UserRole), ErrorCode.NotAllowed);
        ServerContext.Require(layout.RoleCount < MostRoles, ErrorCode.TooMany);
        byte[] levels = ReadLevels(request.Levels);
        var role = new RoleLayout(RandomId.Create(), RoleKind.Custom, Rank: 1, levels);
        string name = CheckRoleName(context, role.Id, request.Name);

        List<long> order = RoleStore.ListCustom(context.Connection, context.Server);
        RoleStore.SetOrder(context.Connection, context.Server, [role.Id, .. order]);
        RoleStore.AddRole(context.Connection, context.Server, role, name, CheckColor(request.Color));
        context.RequireOwnRights(
            layout.CreateProfileOfRole(layout.UserRole),
            context.ReadLayoutAgain().CreateProfileOfRole(role));
        context.Log(LoggedAction.RoleCreated, subject: name);
        Finish(context);
        return new Reply { CreatedId = (ulong)role.Id };
    }

    public static Reply Change(ServerContext context, ChangeRoleRequest request)
    {
        ServerLayout layout = RequireChange(context);
        RoleLayout role = FindManageable(context, layout, request.RoleId);
        string name = "";
        if (role.Kind == RoleKind.Custom)
        {
            name = CheckRoleName(context, role.Id, request.Name);
            SetRank(context, role, request.Rank);
        }

        uint color = CheckColor(request.Color);
        RoleStore.ChangeRole(context.Connection, context.Server, role.Id, name, color);
        RoleStore.SetRoleLevels(context.Connection, context.Server, role.Id, ReadLevels(request.Levels));
        ServerLayout newLayout = context.ReadLayoutAgain();
        context.RequireOwnRights(
            layout.CreateProfileOfRole(role),
            newLayout.CreateProfileOfRole(newLayout.FindRole(role.Id)!));
        context.Log(LoggedAction.RoleChanged, subject: name);
        Finish(context);
        return new Reply();
    }

    /// <summary>Deletes a role. Its members become normal users, which must not give them more than the member has.
    /// </summary>
    public static Reply Delete(ServerContext context, DeleteRoleRequest request)
    {
        ServerLayout layout = RequireChange(context);
        RoleLayout role = FindManageable(context, layout, request.RoleId);
        ServerContext.Require(role.Kind == RoleKind.Custom, ErrorCode.InvalidRequest);
        context.RequireOwnRights(
            layout.CreateProfileOfRole(role),
            layout.CreateProfileOfRole(layout.UserRole));

        string name = RoleStore.FindRoleName(context.Connection, context.Server, role.Id);
        RoleStore.RemoveRole(context.Connection, context.Server, role.Id, layout.UserRole.Id);
        RoleStore.SetOrder(
            context.Connection,
            context.Server,
            RoleStore.ListCustom(context.Connection, context.Server));
        context.Log(LoggedAction.RoleDeleted, subject: name);
        Finish(context);

        // Apps move the members of a role that has disappeared to the User role, so no event per member is needed.
        return new Reply();
    }

    public static Reply CreateGroup(ServerContext context, CreateGroupRequest request)
    {
        ServerLayout layout = RequireChange(context);
        ServerContext.Require(layout.GroupCount < MostGroups, ErrorCode.TooMany);
        long group = RandomId.Create();
        string name = CheckGroupName(context, group, request.Name);
        RoleStore.AddGroup(context.Connection, context.Server, group, name);
        SetGroupLevels(context, layout, group, ReadLevels(request.Levels));
        context.Log(LoggedAction.GroupCreated, subject: name);
        Finish(context);
        return new Reply { CreatedId = (ulong)group };
    }

    public static Reply ChangeGroup(ServerContext context, ChangeGroupRequest request)
    {
        ServerLayout layout = RequireChange(context);
        long group = (long)request.GroupId;
        ServerContext.Require(layout.FindGroup(group) is not null, ErrorCode.NotFound);
        string name = CheckGroupName(context, group, request.Name);
        RoleStore.RenameGroup(context.Connection, context.Server, group, name);
        SetGroupLevels(context, layout, group, ReadLevels(request.Levels));
        context.Log(LoggedAction.GroupChanged, subject: name);
        Finish(context);
        return new Reply();
    }

    public static Reply DeleteGroup(ServerContext context, DeleteGroupRequest request)
    {
        ServerLayout layout = RequireChange(context);
        long group = (long)request.GroupId;
        ServerContext.Require(layout.FindGroup(group) is not null, ErrorCode.NotFound);

        // A group can also take something away in a channel. Then its members get it back.
        context.RequireOwnRights(
            layout.CreateProfileOfGroup(group),
            layout.CreateProfileOfRole(layout.UserRole));

        string name = RoleStore.FindGroupName(context.Connection, context.Server, group);
        RoleStore.RemoveGroup(context.Connection, context.Server, group);
        context.Log(LoggedAction.GroupDeleted, subject: name);
        Finish(context);
        return new Reply();
    }

    private static ServerLayout RequireChange(ServerContext context)
    {
        context.Require(Permission.RolesAndGroups, PermissionLevels.RolesAndGroupsChange);
        return context.Permissions.GetLayout(context.Connection, context.Server);
    }

    private static RoleLayout FindManageable(ServerContext context, ServerLayout layout, ulong id)
    {
        RoleLayout? role = layout.FindRole((long)id);
        ServerContext.Require(role is not null, ErrorCode.NotFound);

        // Nobody can change what Admins may do, not even they themselves.
        ServerContext.Require(!role!.IsAdmin && context.Access.StandsAbove(role), ErrorCode.NotAllowed);
        return role;
    }

    /// <summary>Moves a role to another place, which must be below the role of the member.</summary>
    private static void SetRank(ServerContext context, RoleLayout role, uint rank)
    {
        if (rank == role.Rank)
        {
            return;
        }

        ServerContext.Require(rank > 0, ErrorCode.InvalidRequest);
        ServerContext.Require(context.Access.IsAdmin || rank < context.Access.Role.Rank, ErrorCode.NotAllowed);
        List<long> order = RoleStore.ListCustom(context.Connection, context.Server);
        ChannelActions.Move(order, role.Id, rank - 1);
        RoleStore.SetOrder(context.Connection, context.Server, order);
    }

    private static void SetGroupLevels(ServerContext context, ServerLayout layout, long group, byte[] levels)
    {
        RoleStore.SetGroupLevels(context.Connection, context.Server, group, levels);
        context.RequireOwnRights(
            layout.CreateProfileOfGroup(group),
            context.ReadLayoutAgain().CreateProfileOfGroup(group));
    }

    private static byte[] ReadLevels(IReadOnlyCollection<PermissionLevel> entries)
    {
        byte[]? levels = Levels.TryRead(entries, PermissionRules.Count, missing: 0);
        ServerContext.Require(levels is not null, ErrorCode.InvalidRequest);
        return levels!;
    }

    private static uint CheckColor(uint color)
    {
        ServerContext.Require(color <= HighestColor, ErrorCode.InvalidRequest);
        return color;
    }

    private static string CheckRoleName(ServerContext context, long role, string entered)
    {
        string? name = EnteredText.TidyName(entered);
        ServerContext.Require(name is not null, ErrorCode.InvalidText);
        ServerContext.Require(
            !RoleStore.IsRoleNameTaken(context.Connection, context.Server, role, name!),
            ErrorCode.NameTaken);
        return name!;
    }

    private static string CheckGroupName(ServerContext context, long group, string entered)
    {
        string? name = EnteredText.TidyName(entered);
        ServerContext.Require(name is not null, ErrorCode.InvalidText);
        ServerContext.Require(
            !RoleStore.IsGroupNameTaken(context.Connection, context.Server, group, name!),
            ErrorCode.NameTaken);
        return name!;
    }

    private static void Finish(ServerContext context)
    {
        context.RequireNoOwnGain();
        context.FinishAccessChange();
        context.Announce(EventKind.RolesChanged);
    }
}
