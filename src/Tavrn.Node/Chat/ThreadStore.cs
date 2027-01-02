using System.Globalization;
using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.Node.Chat;

/// <summary>SQL for threads, which are the posts of forums.</summary>
internal static class ThreadStore
{
    private const string AddSql = """
        INSERT INTO threads (server_number, thread_id, channel_id, message_id, name, created_by, source_message_id)
        VALUES ($server, $thread, $channel, $message, $name, $creator, $source)
        """;

    private const string FindSql = """
        SELECT thread_id, channel_id, message_id, name, created_by, source_message_id, is_pinned, closed_by
        FROM threads
        WHERE server_number = $server AND thread_id = $thread
        """;

    private const string RenameSql = """
        UPDATE threads SET name = $name WHERE server_number = $server AND thread_id = $thread
        """;

    private const string RemoveSql = "DELETE FROM threads WHERE server_number = $server AND thread_id = $thread";

    // The title is hidden together with the messages of its author.
    private const string Columns = """
        SELECT thread_id, channel_id, message_id,
            CASE WHEN deletes_messages = 1 THEN '' ELSE name END,
            CASE WHEN username IS NULL OR deleted_at IS NOT NULL THEN 0 ELSE created_by END,
            last_message_id,
            (SELECT group_concat(tag_id, ' ') FROM post_tags
                WHERE post_tags.server_number = threads.server_number AND post_tags.thread_id = threads.thread_id),
            is_pinned, closed_by, source_message_id,
            (SELECT messages.channel_id FROM messages
                WHERE messages.message_id = source_message_id AND messages.server_number = threads.server_number),
            reply_count
        FROM threads JOIN accounts ON account_id = created_by
        WHERE server_number = $server
        """;

    private const string DescribeSql = $"{Columns} AND thread_id = $thread";

    private const string HasTags = """
        ($tagCount = 0 OR $tagCount = (
            SELECT COUNT(*) FROM post_tags
            WHERE post_tags.server_number = threads.server_number AND post_tags.thread_id = threads.thread_id
                AND tag_id IN (SELECT value FROM json_each($tags))))
        """;

    private const string ListNewestPostsSql = $"""
        {Columns} AND channel_id = $channel AND (is_pinned, message_id) < ($isPinned, $before) AND {HasTags}
        ORDER BY is_pinned DESC, message_id DESC LIMIT $most
        """;

    private const string ListActivePostsSql = $"""
        {Columns} AND channel_id = $channel AND (is_pinned, last_message_id) < ($isPinned, $before)
            AND {HasTags}
        ORDER BY is_pinned DESC, last_message_id DESC LIMIT $most
        """;

    public static void Add(SqliteConnection connection, ServerNumber server, ThreadRow thread)
    {
        connection.Run(
            AddSql,
            ("$server", server.Value),
            ("$thread", thread.Id),
            ("$channel", thread.Channel),
            ("$message", thread.Message),
            ("$name", thread.Name),
            ("$creator", thread.Creator.Value),
            ("$source", thread.Source));
    }

    /// <summary>Returns a thread of this Server, or nothing if there is none.</summary>
    public static ThreadRow? Find(SqliteConnection connection, ServerNumber server, long thread)
    {
        return connection.ReadFirst(
            FindSql,
            row => new ThreadRow(
                row.GetInt64(0),
                row.GetInt64(1),
                row.GetInt64(2),
                row.GetString(3),
                new AccountId(row.GetInt64(4)),
                row.GetInt64OrNull(5),
                row.GetBoolean(6),
                (ClosedBy)row.GetInt64(7)),
            ("$server", server.Value),
            ("$thread", thread));
    }

    public static void Rename(SqliteConnection connection, ServerNumber server, long thread, string name)
    {
        connection.Run(RenameSql, ("$server", server.Value), ("$thread", thread), ("$name", name));
    }

    /// <summary>Deletes the thread itself. Its messages are deleted by <see cref="MessageRemover"/>.</summary>
    public static void Remove(SqliteConnection connection, ServerNumber server, long thread)
    {
        connection.Run(RemoveSql, ("$server", server.Value), ("$thread", thread));
    }

    /// <summary>Returns a thread the way apps see it, or nothing if it is deleted.</summary>
    public static Thread? Describe(SqliteConnection connection, ServerNumber server, long thread)
    {
        return connection.ReadFirst(DescribeSql, Read, ("$server", server.Value), ("$thread", thread));
    }

    /// <summary>Returns the posts of a forum in the order that the query wants.</summary>
    public static List<Thread> ListPosts(SqliteConnection connection, ServerNumber server, PostQuery query, int most)
    {
        return connection.ReadAll(
            query.IsNewestFirst ? ListNewestPostsSql : ListActivePostsSql,
            Read,
            ("$server", server.Value),
            ("$channel", query.Channel),
            ("$isPinned", query.BeforeIsPinned ? 1 : 0),
            ("$before", query.Before),
            ("$tags", $"[{string.Join(',', query.Tags)}]"),
            ("$tagCount", query.Tags.Count),
            ("$most", most));
    }

    private static Thread Read(SqliteRow row)
    {
        string[] tags = row.GetStringOrNull(6)?.Split(' ') ?? [];
        var thread = new Thread
        {
            ThreadId = (ulong)row.GetInt64(0),
            ChannelId = (ulong)row.GetInt64(1),
            MessageId = (ulong)row.GetInt64(2),
            Name = row.GetString(3),
            CreatedBy = (ulong)row.GetInt64(4),
            LastMessageId = (ulong)row.GetInt64(5),
            TagIds = { tags.Select(tag => ulong.Parse(tag, CultureInfo.InvariantCulture)) },
            IsPinned = row.GetBoolean(7),
            ClosedBy = (ClosedBy)row.GetInt64(8),
            ReplyCount = (uint)row.GetInt64(11),
        };
        if (row.GetInt64OrNull(10) is long sourceChannel)
        {
            thread.SourceMessageId = (ulong)row.GetInt64(9);
            thread.SourceChannelId = (ulong)sourceChannel;
        }

        return thread;
    }
}
