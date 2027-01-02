using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Backups;
using Tavrn.Node.Servers;

namespace Tavrn.Node.Chat;

/// <summary>SQL that changes messages. How they are read for apps is in <see cref="MessageReader"/>.</summary>
internal static class MessageStore
{
    private const string AddSql = """
        INSERT INTO messages (
            server_number, channel_id, thread_id, author_id, sent_at, text, reply_to_id, attachment_count, item_id,
            forwarded_at)
        VALUES ($server, $channel, $thread, $author, $now, $text, $replyTo, $attachments, $item, $forwardedAt)
        RETURNING message_id
        """;

    // Whoever has deleted the account together with its messages is hidden at once, and the messages follow later.
    private const string FindSql = """
        SELECT message_id, channel_id, thread_id, author_id, text, pinned_at IS NOT NULL,
            attachment_count = 0 AND item_id IS NULL, sent_at, forwarded_at, item_id
        FROM messages JOIN accounts ON account_id = author_id
        WHERE message_id = $message AND server_number = $server AND is_deleted = 0 AND deletes_messages = 0
        """;

    // In a forum, the first messages of the posts count as those of the channel itself.
    private const string ExistsSql = """
        SELECT EXISTS (
            SELECT 1 FROM messages
            WHERE message_id = $message AND server_number = $server
                AND ($channel = 0 OR (channel_id = $channel AND (thread_id = $thread OR ($thread = 0 AND EXISTS (
                    SELECT 1 FROM threads
                    WHERE threads.server_number = $server AND threads.channel_id = $channel
                        AND threads.message_id = messages.message_id))))))
        """;

    private const string EditSql = """
        UPDATE messages SET text = $text, edited_at = $now WHERE message_id = $message AND server_number = $server
        """;

    private const string SetPinSql = """
        UPDATE messages SET pinned_at = $pinnedAt WHERE message_id = $message AND server_number = $server
        """;

    private const string CountPinsSql = """
        SELECT COUNT(*) FROM messages
        WHERE server_number = $server AND channel_id = $channel AND thread_id = $thread AND pinned_at IS NOT NULL
        """;

    // The triggers of the table remove the words from the search.
    private const string ClearSql = """
        DELETE FROM reactions WHERE message_id = $message AND server_number = $server;
        DELETE FROM mentions WHERE message_id = $message AND server_number = $server;
        DELETE FROM polls WHERE message_id = $message AND server_number = $server;
        DELETE FROM attachments WHERE message_id = $message AND server_number = $server;
        DELETE FROM forwards WHERE message_id = $message AND server_number = $server;
        UPDATE messages
        SET text = '', is_deleted = 1, author_id = NULL, edited_at = NULL, reply_to_id = NULL, pinned_at = NULL,
            attachment_count = 0, item_id = NULL, forwarded_at = NULL
        WHERE message_id = $message AND server_number = $server;
        """;

    private const string ListServersOfSql = "SELECT DISTINCT server_number FROM messages WHERE author_id = $author";

    private const string FindNextTimeSql = """
        SELECT message_id, sent_at FROM messages WHERE message_id >= $message ORDER BY message_id LIMIT 1
        """;

    // SQLite keeps the last number here, also when all messages are deleted.
    private const string ReadNewestSql = "SELECT seq FROM sqlite_sequence WHERE name = 'messages'";

    /// <returns>The number of the message.</returns>
    public static long Add(SqliteConnection connection, ServerNumber server, NewMessage message)
    {
        return (long)connection.ReadValue(
            AddSql,
            ("$server", server.Value),
            ("$channel", message.Place.Channel),
            ("$thread", message.Place.Thread),
            ("$author", message.Author.Value),
            ("$now", message.SentAt),
            ("$text", message.Text),
            ("$replyTo", message.ReplyTo),
            ("$attachments", message.AttachmentCount),
            ("$item", message.Item),
            ("$forwardedAt", message.ForwardedAt))!;
    }

    /// <summary>Returns a message of this Server, or nothing if there is none or if it is deleted.</summary>
    public static MessageRow? Find(SqliteConnection connection, ServerNumber server, long message)
    {
        return connection.ReadFirst(
            FindSql,
            row => new MessageRow(
                row.GetInt64(0),
                new Place(row.GetInt64(1), row.GetInt64(2)),
                new AccountId(row.GetInt64(3)),
                row.GetString(4),
                row.GetBoolean(5),
                row.GetBoolean(6),
                row.GetInt64(7),
                row.GetInt64OrNull(8),
                row.GetInt64OrNull(9)),
            ("$message", message),
            ("$server", server.Value));
    }

    /// <summary>
    /// Tells whether a message is or was in this place. A place without a channel is the whole Server.
    /// </summary>
    public static bool Exists(SqliteConnection connection, ServerNumber server, Place place, long message)
    {
        return connection.ReadAnswer(
            ExistsSql,
            ("$message", message),
            ("$server", server.Value),
            ("$channel", place.Channel),
            ("$thread", place.Thread));
    }

    public static void Edit(SqliteConnection connection, ServerNumber server, long message, string text, long now)
    {
        connection.Run(
            EditSql,
            ("$message", message),
            ("$server", server.Value),
            ("$text", text),
            ("$now", now));
    }

    /// <param name="connection">The connection of the change.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="message">Which message.</param>
    /// <param name="pinnedAt">In milliseconds since 1970, UTC. Nothing removes the pin.</param>
    public static void SetPin(SqliteConnection connection, ServerNumber server, long message, long? pinnedAt)
    {
        connection.Run(SetPinSql, ("$message", message), ("$server", server.Value), ("$pinnedAt", pinnedAt));
    }

    public static long CountPins(SqliteConnection connection, ServerNumber server, Place place)
    {
        return (long)connection.ReadValue(
            CountPinsSql,
            ("$server", server.Value),
            ("$channel", place.Channel),
            ("$thread", place.Thread))!;
    }

    /// <summary>Deletes a single message, and notes that, so that a restored backup does not bring it back.</summary>
    public static void Delete(SqliteConnection connection, ServerNumber server, long message)
    {
        Clear(connection, server, message);
        DeletionStore.AddMessage(connection, server, message);
    }

    /// <summary>Deletes everything about a message. Only an empty place is left, so that replies make sense.</summary>
    public static void Clear(SqliteConnection connection, ServerNumber server, long message)
    {
        connection.Run(ClearSql, ("$message", message), ("$server", server.Value));
    }

    /// <summary>Lists the Servers that have messages of an account, whether or not it is still a member.</summary>
    public static List<ServerNumber> ListServersOf(SqliteConnection connection, AccountId author)
    {
        return connection.ReadAll(
            ListServersOfSql,
            row => new ServerNumber(row.GetInt64(0)),
            ("$author", author.Value));
    }

    /// <summary>Returns the number of the newest message of the Node, or 0 if there was never one.</summary>
    public static long ReadNewest(SqliteConnection connection)
    {
        return connection.ReadValue(ReadNewestSql) as long? ?? 0;
    }

    /// <summary>
    /// Returns the number of the first message that was sent at this time or later, on any Server. The numbers rise
    /// with the time, so a few looks are enough, and no index of the time is needed.
    /// </summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="time">In milliseconds since 1970, UTC.</param>
    public static long FindFirstSince(SqliteConnection connection, long time)
    {
        long first = 0;
        long end = ReadNewest(connection) + 1;
        while (first < end)
        {
            long middle = first + ((end - first) / 2);
            List<(long Message, long SentAt)> next = connection.ReadAll(
                FindNextTimeSql,
                row => (row.GetInt64(0), row.GetInt64(1)),
                ("$message", middle));
            if (next.Count == 0 || next[0].SentAt >= time)
            {
                end = middle;
            }
            else
            {
                first = next[0].Message + 1;
            }
        }

        return first;
    }
}
