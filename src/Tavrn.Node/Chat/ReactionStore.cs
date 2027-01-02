using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Personal;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>SQL for the reactions to messages.</summary>
internal static class ReactionStore
{
    private const string AddSql = """
        INSERT OR IGNORE INTO reactions (message_id, emoji, account_id, server_number)
        VALUES ($message, $emoji, $account, $server)
        """;

    private const string RemoveSql = """
        DELETE FROM reactions
        WHERE message_id = $message AND emoji = $emoji AND account_id = $account AND server_number = $server
        """;

    private const string CountOtherEmojisSql = """
        SELECT COUNT(DISTINCT emoji) FROM reactions
        WHERE message_id = $message AND server_number = $server AND emoji <> $emoji
        """;

    private const string ListAccountsSql = """
        SELECT account_id FROM reactions JOIN accounts USING (account_id)
        WHERE message_id = $message AND emoji = $emoji AND server_number = $server
            AND username IS NOT NULL AND deleted_at IS NULL
        ORDER BY account_id LIMIT $most
        """;

    private const string ListOwnSql = """
        SELECT group_concat(emoji, ' ') FROM reactions
        WHERE message_id = $message AND account_id = $account AND server_number = $server
        """;

    /// <returns>False if the person had already reacted with this emoji.</returns>
    public static bool Add(
        SqliteConnection connection,
        ServerNumber server,
        long message,
        AccountId account,
        string emoji)
    {
        return Run(connection, AddSql, server, message, account, emoji);
    }

    /// <returns>False if there was no such reaction.</returns>
    public static bool Remove(
        SqliteConnection connection,
        ServerNumber server,
        long message,
        AccountId account,
        string emoji)
    {
        return Run(connection, RemoveSql, server, message, account, emoji);
    }

    /// <summary>Counts the emojis of a message, apart from this one.</summary>
    public static long CountOtherEmojis(SqliteConnection connection, ServerNumber server, long message, string emoji)
    {
        return (long)connection.ReadValue(
            CountOtherEmojisSql,
            ("$message", message),
            ("$server", server.Value),
            ("$emoji", emoji))!;
    }

    /// <summary>Lists who has reacted with an emoji.</summary>
    public static List<ulong> ListAccounts(
        SqliteConnection connection,
        ServerNumber server,
        long message,
        string emoji,
        int most)
    {
        return connection.ReadAll(
            ListAccountsSql,
            row => (ulong)row.GetInt64(0),
            ("$message", message),
            ("$server", server.Value),
            ("$emoji", emoji),
            ("$most", most));
    }

    /// <summary>Returns what someone has done with a message.</summary>
    public static OwnMarks ReadOwn(SqliteConnection connection, ServerNumber server, long message, AccountId account)
    {
        object? emojis = connection.ReadValue(
            ListOwnSql,
            ("$message", message),
            ("$account", account.Value),
            ("$server", server.Value));
        OwnMarks marks = DescribeOwn(
            (ulong)message,
            emojis as string,
            SavedStore.IsSaved(connection, server, account, message));
        marks.Votes.AddRange(PollStore.ListVotes(connection, server, message, account));
        return marks;
    }

    /// <param name="message">Which message.</param>
    /// <param name="emojis">The own reactions, separated by spaces, or nothing.</param>
    /// <param name="isSaved">Whether the message is on the personal list.</param>
    public static OwnMarks DescribeOwn(ulong message, string? emojis, bool isSaved)
    {
        return new OwnMarks
        {
            MessageId = message,
            Reactions = { emojis?.Split(' ') ?? [] },
            IsSaved = isSaved,
        };
    }

    private static bool Run(
        SqliteConnection connection,
        string sql,
        ServerNumber server,
        long message,
        AccountId account,
        string emoji)
    {
        return connection.Run(
            sql,
            ("$message", message),
            ("$emoji", emoji),
            ("$account", account.Value),
            ("$server", server.Value)) == 1;
    }
}
