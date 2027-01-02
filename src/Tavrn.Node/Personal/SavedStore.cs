using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;

namespace Tavrn.Node.Personal;

/// <summary>SQL for the messages that people want to find again.</summary>
internal static class SavedStore
{
    private const string AddSql = """
        INSERT OR IGNORE INTO saved_messages (account_id, message_id, server_number)
        VALUES ($account, $message, $server)
        """;

    private const string RemoveSql = """
        DELETE FROM saved_messages
        WHERE account_id = $account AND message_id = $message AND server_number = $server
        """;

    private const string IsSavedSql = """
        SELECT EXISTS (
            SELECT 1 FROM saved_messages
            WHERE account_id = $account AND message_id = $message AND server_number = $server)
        """;

    private const string CountSql = "SELECT COUNT(*) FROM saved_messages WHERE account_id = $account";

    private const string ListSql = """
        SELECT message_id FROM saved_messages JOIN messages USING (message_id)
            JOIN accounts ON accounts.account_id = author_id
        WHERE saved_messages.account_id = $account AND saved_messages.server_number = $server
            AND message_id < $before AND deletes_messages = 0
            AND channel_id IN (SELECT value FROM json_each($channels))
        ORDER BY message_id DESC LIMIT $most
        """;

    /// <returns>False if it was already saved.</returns>
    public static bool Add(SqliteConnection connection, ServerNumber server, AccountId account, long message)
    {
        return Run(connection, AddSql, server, account, message);
    }

    /// <returns>False if it was not saved.</returns>
    public static bool Remove(SqliteConnection connection, ServerNumber server, AccountId account, long message)
    {
        return Run(connection, RemoveSql, server, account, message);
    }

    public static bool IsSaved(SqliteConnection connection, ServerNumber server, AccountId account, long message)
    {
        return connection.ReadAnswer(
            IsSavedSql,
            ("$account", account.Value),
            ("$message", message),
            ("$server", server.Value));
    }

    /// <summary>Counts what someone has saved on all Servers.</summary>
    public static long Count(SqliteConnection connection, AccountId account)
    {
        return (long)connection.ReadValue(CountSql, ("$account", account.Value))!;
    }

    /// <summary>Lists the newest saved messages of one Server.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="account">Who has saved them.</param>
    /// <param name="channels">The channels where the person can read, as a JSON list.</param>
    /// <param name="before">Only messages before this one.</param>
    /// <param name="most">How many.</param>
    public static List<long> List(
        SqliteConnection connection,
        ServerNumber server,
        AccountId account,
        string channels,
        long before,
        int most)
    {
        return connection.ReadAll(
            ListSql,
            row => row.GetInt64(0),
            ("$account", account.Value),
            ("$server", server.Value),
            ("$channels", channels),
            ("$before", before),
            ("$most", most));
    }

    private static bool Run(
        SqliteConnection connection,
        string sql,
        ServerNumber server,
        AccountId account,
        long message)
    {
        return connection.Run(
            sql,
            ("$account", account.Value),
            ("$message", message),
            ("$server", server.Value)) == 1;
    }
}
