using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>SQL for what members want to be notified about.</summary>
internal static class NotificationStore
{
    private const string SetSql = """
        INSERT INTO notification_settings (server_number, account_id, channel_id, level, muted_until)
        VALUES ($server, $account, $channel, $level, $mutedUntil)
        ON CONFLICT DO UPDATE SET level = excluded.level, muted_until = excluded.muted_until
        """;

    private const string RemoveSql = """
        DELETE FROM notification_settings
        WHERE server_number = $server AND account_id = $account AND channel_id = $channel
        """;

    private const string ListSql = """
        SELECT channel_id, level, muted_until FROM notification_settings
        WHERE server_number = $server AND account_id = $account ORDER BY channel_id
        """;

    private const string HasAnySql = """
        SELECT EXISTS (SELECT 1 FROM notification_settings WHERE server_number = $server AND account_id = $account)
        """;

    public static void Set(
        SqliteConnection connection,
        ServerNumber server,
        AccountId account,
        NotificationSetting setting)
    {
        connection.Run(
            SetSql,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$channel", (long)setting.ChannelId),
            ("$level", (long)setting.Level),
            ("$mutedUntil", (long)setting.MutedUntilMs));
    }

    public static void Remove(SqliteConnection connection, ServerNumber server, AccountId account, ulong channel)
    {
        connection.Run(
            RemoveSql,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$channel", (long)channel));
    }

    /// <summary>Lists everything that differs from the normal case.</summary>
    public static List<NotificationSetting> List(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return connection.ReadAll(
            ListSql,
            row => new NotificationSetting
            {
                ChannelId = (ulong)row.GetInt64(0),
                Level = (NotificationLevel)row.GetInt64(1),
                MutedUntilMs = (ulong)row.GetInt64(2),
            },
            ("$server", server.Value),
            ("$account", account.Value));
    }

    public static bool HasAny(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return connection.ReadAnswer(HasAnySql, ("$server", server.Value), ("$account", account.Value));
    }
}
