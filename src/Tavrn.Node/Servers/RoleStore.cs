using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>SQL for roles and groups.</summary>
internal static class RoleStore
{
    private const string AddRoleSql = """
        INSERT INTO roles (server_number, role_id, kind, name, rank, color)
        VALUES ($server, $role, $kind, $name, $rank, $color)
        """;

    private const string ChangeRoleSql = """
        UPDATE roles SET name = $name, color = $color WHERE server_number = $server AND role_id = $role
        """;

    private const string SetRankSql = "UPDATE roles SET rank = $rank WHERE server_number = $server AND role_id = $role";

    // 1 stands for the roles that the Server has created, see RoleKind.
    private const string ListCustomSql = """
        SELECT role_id FROM roles WHERE server_number = $server AND kind = 1 ORDER BY rank
        """;

    private const string MoveMembersSql = """
        UPDATE server_members SET role_id = $newRole WHERE server_number = $server AND role_id = $role
        """;

    private const string RemoveRoleSql = """
        DELETE FROM channel_levels WHERE server_number = $server AND target_kind = 1 AND target_id = $role;
        DELETE FROM category_levels WHERE server_number = $server AND target_kind = 1 AND target_id = $role;
        DELETE FROM roles WHERE server_number = $server AND role_id = $role;
        """;

    private const string IsRoleNameTakenSql = """
        SELECT EXISTS (SELECT 1 FROM roles WHERE server_number = $server AND name = $name AND role_id <> $role)
        """;

    private const string ListRolesSql = """
        SELECT role_id, kind, name, color FROM roles WHERE server_number = $server ORDER BY rank DESC
        """;

    private const string FindRoleNameSql = "SELECT name FROM roles WHERE server_number = $server AND role_id = $role";
    private const string RemoveRoleLevelsSql =
        "DELETE FROM role_levels WHERE server_number = $server AND role_id = $role";

    private const string AddRoleLevelSql = """
        INSERT INTO role_levels (server_number, role_id, permission, level) VALUES ($server, $role, $permission, $level)
        """;

    private const string AddGroupSql = """
        INSERT INTO groups (server_number, group_id, name) VALUES ($server, $group, $name)
        """;

    private const string RenameGroupSql = """
        UPDATE groups SET name = $name WHERE server_number = $server AND group_id = $group
        """;

    private const string RemoveGroupSql = """
        DELETE FROM channel_levels WHERE server_number = $server AND target_kind = 2 AND target_id = $group;
        DELETE FROM category_levels WHERE server_number = $server AND target_kind = 2 AND target_id = $group;
        DELETE FROM groups WHERE server_number = $server AND group_id = $group;
        """;

    private const string IsGroupNameTakenSql = """
        SELECT EXISTS (SELECT 1 FROM groups WHERE server_number = $server AND name = $name AND group_id <> $group)
        """;

    private const string ListGroupsSql = """
        SELECT group_id, name FROM groups WHERE server_number = $server ORDER BY name
        """;

    private const string FindGroupNameSql = """
        SELECT name FROM groups WHERE server_number = $server AND group_id = $group
        """;

    private const string RemoveGroupLevelsSql = """
        DELETE FROM group_levels WHERE server_number = $server AND group_id = $group
        """;

    private const string AddGroupLevelSql = """
        INSERT INTO group_levels (server_number, group_id, permission, level)
        VALUES ($server, $group, $permission, $level)
        """;

    public static void AddRole(
        SqliteConnection connection,
        ServerNumber server,
        RoleLayout role,
        string name,
        uint color = 0)
    {
        connection.Run(
            AddRoleSql,
            ("$server", server.Value),
            ("$role", role.Id),
            ("$kind", (long)role.Kind),
            ("$name", name),
            ("$rank", role.Rank),
            ("$color", color));
        SetRoleLevels(connection, server, role.Id, role.Levels);
    }

    /// <summary>Gives a role another name and colour.</summary>
    public static void ChangeRole(SqliteConnection connection, ServerNumber server, long role, string name, uint color)
    {
        connection.Run(
            ChangeRoleSql,
            ("$server", server.Value),
            ("$role", role),
            ("$name", name),
            ("$color", color));
    }

    /// <summary>Replaces the levels of a role.</summary>
    public static void SetRoleLevels(SqliteConnection connection, ServerNumber server, long role, byte[] levels)
    {
        connection.Run(RemoveRoleLevelsSql, ("$server", server.Value), ("$role", role));
        foreach ((int permission, byte level) in levels.Index().Where(entry => entry.Item > 0))
        {
            connection.Run(
                AddRoleLevelSql,
                ("$server", server.Value),
                ("$role", role),
                ("$permission", permission),
                ("$level", (long)level));
        }
    }

    /// <summary>Lists the roles that the Server has created, from the lowest to the highest.</summary>
    public static List<long> ListCustom(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListCustomSql, row => row.GetInt64(0), ("$server", server.Value));
    }

    /// <summary>Numbers the created roles again: the first one gets the rank 1.</summary>
    public static void SetOrder(SqliteConnection connection, ServerNumber server, List<long> roles)
    {
        foreach ((int place, long role) in roles.Index())
        {
            connection.Run(SetRankSql, ("$server", server.Value), ("$role", role), ("$rank", place + 1));
        }
    }

    /// <summary>Deletes a role and everything that channels and categories allow it.</summary>
    /// <param name="connection">The connection of the change.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="role">A role that the Server has created.</param>
    /// <param name="newRole">Its members get this one.</param>
    public static void RemoveRole(SqliteConnection connection, ServerNumber server, long role, long newRole)
    {
        connection.Run(MoveMembersSql, ("$server", server.Value), ("$role", role), ("$newRole", newRole));
        connection.Run(RemoveRoleSql, ("$server", server.Value), ("$role", role));
    }

    public static bool IsRoleNameTaken(SqliteConnection connection, ServerNumber server, long role, string name)
    {
        return connection.ReadAnswer(IsRoleNameTakenSql, ("$server", server.Value), ("$role", role), ("$name", name));
    }

    public static string FindRoleName(SqliteConnection connection, ServerNumber server, long role)
    {
        return connection.ReadValue(FindRoleNameSql, ("$server", server.Value), ("$role", role)) as string ?? "";
    }

    /// <summary>Lists the roles from the highest to the lowest, without their levels.</summary>
    public static List<Role> ListRoles(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListRolesSql, ReadRole, ("$server", server.Value));
    }

    public static void AddGroup(SqliteConnection connection, ServerNumber server, long group, string name)
    {
        connection.Run(AddGroupSql, ("$server", server.Value), ("$group", group), ("$name", name));
    }

    public static void RenameGroup(SqliteConnection connection, ServerNumber server, long group, string name)
    {
        connection.Run(RenameGroupSql, ("$server", server.Value), ("$group", group), ("$name", name));
    }

    /// <summary>Replaces the levels of a group.</summary>
    public static void SetGroupLevels(SqliteConnection connection, ServerNumber server, long group, byte[] levels)
    {
        connection.Run(RemoveGroupLevelsSql, ("$server", server.Value), ("$group", group));
        foreach ((int permission, byte level) in levels.Index().Where(entry => entry.Item > 0))
        {
            connection.Run(
                AddGroupLevelSql,
                ("$server", server.Value),
                ("$group", group),
                ("$permission", permission),
                ("$level", (long)level));
        }
    }

    /// <summary>Deletes a group and everything that channels and categories allow it.</summary>
    public static void RemoveGroup(SqliteConnection connection, ServerNumber server, long group)
    {
        connection.Run(RemoveGroupSql, ("$server", server.Value), ("$group", group));
    }

    public static bool IsGroupNameTaken(SqliteConnection connection, ServerNumber server, long group, string name)
    {
        return connection.ReadAnswer(
            IsGroupNameTakenSql,
            ("$server", server.Value),
            ("$group", group),
            ("$name", name));
    }

    public static string FindGroupName(SqliteConnection connection, ServerNumber server, long group)
    {
        return connection.ReadValue(FindGroupNameSql, ("$server", server.Value), ("$group", group)) as string ?? "";
    }

    /// <summary>Lists the groups by name, without their levels.</summary>
    public static List<Group> ListGroups(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListGroupsSql, ReadGroup, ("$server", server.Value));
    }

    private static Role ReadRole(SqliteRow row)
    {
        return new Role
        {
            RoleId = (ulong)row.GetInt64(0),
            Kind = (RoleKind)row.GetInt64(1),
            Name = row.GetString(2),
            Color = (uint)row.GetInt64(3),
        };
    }

    private static Group ReadGroup(SqliteRow row)
    {
        return new Group { GroupId = (ulong)row.GetInt64(0), Name = row.GetString(1) };
    }
}
