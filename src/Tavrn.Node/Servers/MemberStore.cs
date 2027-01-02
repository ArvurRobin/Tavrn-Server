using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>SQL for the members of Servers.</summary>
/// <remarks>Members whose account is in the archive stay, but nobody sees them until the account is restored.</remarks>
internal static class MemberStore
{
    private const string IsMemberSql = """
        SELECT EXISTS (SELECT 1 FROM server_members WHERE server_number = $server AND account_id = $account)
        """;

    private const string CountSql = """
        SELECT COUNT(*) FROM server_members JOIN accounts USING (account_id)
        WHERE server_number = $server AND deleted_at IS NULL
        """;

    private const string CountJoinedSql = "SELECT COUNT(*) FROM server_members WHERE account_id = $account";

    private const string AddSql = """
        INSERT INTO server_members (server_number, account_id, role_id) VALUES ($server, $account, $role)
        """;

    // What was allowed only to this member must not come back when the person joins again.
    private const string RemoveSql = """
        DELETE FROM server_invites WHERE server_number = $server AND created_by = $account;
        DELETE FROM channel_levels WHERE server_number = $server AND target_kind = 3 AND target_id = $account;
        DELETE FROM category_levels WHERE server_number = $server AND target_kind = 3 AND target_id = $account;
        DELETE FROM uploads WHERE server_number = $server AND account_id = $account;
        DELETE FROM server_members WHERE server_number = $server AND account_id = $account;
        """;

    private const string SetRoleSql = """
        UPDATE server_members SET role_id = $role WHERE server_number = $server AND account_id = $account
        """;

    private const string AddToGroupSql = """
        INSERT OR IGNORE INTO group_members (server_number, account_id, group_id) VALUES ($server, $account, $group)
        """;

    private const string RemoveFromGroupSql = """
        DELETE FROM group_members WHERE server_number = $server AND account_id = $account AND group_id = $group
        """;

    private const string Columns = """
        SELECT members.account_id, accounts.username, members.role_id, COALESCE(time_outs.ends_at, 0), (
            SELECT group_concat(group_id, ' ') FROM group_members
            WHERE group_members.server_number = members.server_number
                AND group_members.account_id = members.account_id),
            COALESCE((SELECT picture_id FROM profile_pictures
                WHERE profile_pictures.account_id = members.account_id), 0)
        FROM server_members AS members
        JOIN accounts ON accounts.account_id = members.account_id
        LEFT JOIN server_time_outs AS time_outs ON time_outs.server_number = members.server_number
            AND time_outs.account_id = members.account_id AND time_outs.ends_at > $now
        WHERE members.server_number = $server AND accounts.deleted_at IS NULL
        """;

    private const string FindSql = $"{Columns} AND members.account_id = $account";

    private const string ListSql =
        $"{Columns} AND members.account_id > $after ORDER BY members.account_id LIMIT $most";

    private const string ListIdsSql = "SELECT account_id FROM server_members WHERE server_number = $server";
    private const string ListServersSql = "SELECT server_number FROM server_members WHERE account_id = $account";

    private const string ForgetAccountSql = """
        DELETE FROM server_invites WHERE created_by = $account;
        DELETE FROM server_applications WHERE account_id = $account;
        DELETE FROM server_bans WHERE account_id = $account;
        DELETE FROM server_time_outs WHERE account_id = $account;
        DELETE FROM channel_levels WHERE target_kind = 3 AND target_id = $account
            AND server_number IN (SELECT server_number FROM server_members WHERE account_id = $account);
        DELETE FROM category_levels WHERE target_kind = 3 AND target_id = $account
            AND server_number IN (SELECT server_number FROM server_members WHERE account_id = $account);
        DELETE FROM uploads WHERE account_id = $account;
        DELETE FROM server_members WHERE account_id = $account;
        DELETE FROM server_creators WHERE account_id = $account;
        """;

    public static bool IsMember(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return connection.ReadAnswer(IsMemberSql, ("$server", server.Value), ("$account", account.Value));
    }

    public static uint Count(SqliteConnection connection, ServerNumber server)
    {
        return (uint)(long)connection.ReadValue(CountSql, ("$server", server.Value))!;
    }

    /// <summary>Counts the Servers that an account has joined.</summary>
    public static long CountJoined(SqliteConnection connection, AccountId account)
    {
        return (long)connection.ReadValue(CountJoinedSql, ("$account", account.Value))!;
    }

    public static void Add(SqliteConnection connection, ServerNumber server, AccountId account, long role)
    {
        connection.Run(AddSql, ("$server", server.Value), ("$account", account.Value), ("$role", role));
    }

    /// <summary>Removes the member with its groups, its invitations and the channel rules made for it.</summary>
    public static void Remove(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        connection.Run(RemoveSql, ("$server", server.Value), ("$account", account.Value));
    }

    public static void SetRole(SqliteConnection connection, ServerNumber server, AccountId account, long role)
    {
        connection.Run(SetRoleSql, ("$server", server.Value), ("$account", account.Value), ("$role", role));
    }

    /// <returns>False if the member was already in the group.</returns>
    public static bool AddToGroup(SqliteConnection connection, ServerNumber server, AccountId account, long group)
    {
        return connection.Run(
            AddToGroupSql,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$group", group)) == 1;
    }

    /// <returns>False if the member was not in the group.</returns>
    public static bool RemoveFromGroup(SqliteConnection connection, ServerNumber server, AccountId account, long group)
    {
        return connection.Run(
            RemoveFromGroupSql,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$group", group)) == 1;
    }

    /// <summary>Returns the member as others see it.</summary>
    public static Member? Find(SqliteConnection connection, ServerNumber server, AccountId account, long now)
    {
        return connection.ReadFirst(
            FindSql,
            ReadMember,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$now", now));
    }

    public static List<Member> List(SqliteConnection connection, ServerNumber server, long after, int most, long now)
    {
        return connection.ReadAll(
            ListSql,
            ReadMember,
            ("$server", server.Value),
            ("$after", after),
            ("$most", most),
            ("$now", now));
    }

    public static List<AccountId> ListIds(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListIdsSql, row => new AccountId(row.GetInt64(0)), ("$server", server.Value));
    }

    /// <summary>Lists the Servers that an account has joined, also deleted and suspended ones.</summary>
    public static List<ServerNumber> ListServers(SqliteConnection connection, AccountId account)
    {
        return connection.ReadAll(
            ListServersSql,
            row => new ServerNumber(row.GetInt64(0)),
            ("$account", account.Value));
    }

    /// <summary>
    /// Removes an account from all Servers, with everything they know about it except for their logs.
    /// </summary>
    public static void ForgetAccount(SqliteConnection connection, AccountId account)
    {
        connection.Run(ForgetAccountSql, ("$account", account.Value));
    }

    private static Member ReadMember(SqliteRow row)
    {
        var member = new Member
        {
            AccountId = (ulong)row.GetInt64(0),
            Username = row.GetString(1),
            RoleId = (ulong)row.GetInt64(2),
            TimedOutUntilMs = (ulong)row.GetInt64(3),
            PictureId = (ulong)row.GetInt64(5),
        };
        if (row.GetStringOrNull(4) is string groups)
        {
            member.GroupIds.AddRange(groups.Split(' ').Select(ulong.Parse));
        }

        return member;
    }
}
