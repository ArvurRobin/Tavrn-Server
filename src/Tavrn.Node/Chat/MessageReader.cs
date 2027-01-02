using System.Globalization;
using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Files;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>
/// Reads messages the way apps get them. Whoever calls it has already checked that the person can read the channel.
/// </summary>
internal static class MessageReader
{
    // Reactions, the marks of created posts and the own reactions come with the message, so a page needs one query and
    // not fifty.
    private const string Columns = """
        SELECT messages.message_id, messages.channel_id, messages.thread_id, COALESCE(author_id, 0),
            CASE WHEN accounts.deleted_at IS NULL THEN COALESCE(accounts.username, '') ELSE '' END,
            sent_at, COALESCE(edited_at, 0), messages.text,
            is_deleted = 1 OR COALESCE(accounts.deletes_messages, 0) = 1,
            COALESCE(reply_to_id, 0), pinned_at IS NOT NULL,
            (SELECT group_concat(emoji || ' ' || count, ' ') FROM (
                SELECT emoji, COUNT(*) AS count FROM reactions WHERE reactions.message_id = messages.message_id
                GROUP BY emoji ORDER BY count DESC, emoji)),
            EXISTS (SELECT 1 FROM polls WHERE polls.message_id = messages.message_id),
            (SELECT group_concat(threads.thread_id || ' ' || threads.channel_id, ' ') FROM threads
                WHERE messages.thread_id = 0 AND threads.server_number = messages.server_number
                    AND threads.source_message_id = messages.message_id),
            (SELECT group_concat(emoji, ' ') FROM reactions
                WHERE reactions.message_id = messages.message_id AND account_id = $account),
            attachment_count, messages.item_id, COALESCE(forwarded_at, 0),
            EXISTS (SELECT 1 FROM saved_messages
                WHERE saved_messages.account_id = $account AND saved_messages.message_id = messages.message_id)
        """;

    private const string FromMessages = "FROM messages LEFT JOIN accounts ON accounts.account_id = author_id";

    private const string FindSql = $"""
        {Columns} {FromMessages}
        WHERE messages.message_id = $message AND messages.server_number = $server
        """;

    // The plus keeps SQLite from reading the whole Server to find a few numbers.
    private const string ReadAllSql = $"""
        {Columns} {FromMessages}
        WHERE messages.message_id IN (SELECT value FROM json_each($messages)) AND +messages.server_number = $server
        """;

    private const string InPlace = $"""
        {Columns} {FromMessages}
        WHERE messages.server_number = $server AND messages.channel_id = $channel AND messages.thread_id = $thread
        """;

    private const string ReadBeforeSql = $"""
        {InPlace} AND messages.message_id < $limit ORDER BY messages.message_id DESC LIMIT $most
        """;

    private const string ReadAfterSql = $"""
        {InPlace} AND messages.message_id > $limit ORDER BY messages.message_id LIMIT $most
        """;

    private const string ReadPinnedSql = $"""
        {InPlace} AND pinned_at IS NOT NULL AND messages.message_id < $limit
        ORDER BY messages.message_id DESC LIMIT $most
        """;

    // The index finds the words together with the Server. The channels are checked here, because a list of up to 200
    // of them would make the query of the index slow. CROSS JOIN makes SQLite begin with the words. It would otherwise
    // look up every message of the Server among them.
    private const string SearchSql = $"""
        {Columns} FROM message_search CROSS JOIN messages ON messages.message_id = message_search.rowid
        JOIN accounts ON accounts.account_id = author_id
        WHERE message_search MATCH $query AND message_search.rowid >= $first AND message_search.rowid < $limit
            AND messages.server_number = $server
            AND messages.channel_id IN (SELECT value FROM json_each($channels))
            AND ($author = 0 OR author_id = $author)
            AND deletes_messages = 0
        ORDER BY message_search.rowid DESC LIMIT $most
        """;

    // The same for the titles of posts, which stand for the first message, also if that one is deleted.
    private const string SearchTitlesSql = $"""
        {Columns} FROM title_search CROSS JOIN messages ON messages.message_id = title_search.rowid
        JOIN threads ON threads.server_number = messages.server_number AND threads.channel_id = messages.channel_id
            AND threads.message_id = messages.message_id
        JOIN accounts AS creators ON creators.account_id = threads.created_by
        LEFT JOIN accounts ON accounts.account_id = author_id
        WHERE title_search MATCH $query AND title_search.rowid >= $first AND title_search.rowid < $limit
            AND messages.server_number = $server
            AND messages.channel_id IN (SELECT value FROM json_each($channels))
            AND ($author = 0 OR threads.created_by = $author)
            AND creators.deletes_messages = 0
        ORDER BY title_search.rowid DESC LIMIT $most
        """;

    // Without words, each of these reads the newest messages from the index that has the fewest others in it.
    private const string BrowseConditions = """
        WHERE messages.server_number = $server AND messages.message_id >= $first AND messages.message_id < $limit
            AND messages.channel_id IN (SELECT value FROM json_each($channels))
            AND is_deleted = 0 AND deletes_messages = 0
        """;

    private const string BrowseSql = $"""
        {Columns} FROM messages INDEXED BY messages_by_server JOIN accounts ON accounts.account_id = author_id
        {BrowseConditions}
        ORDER BY messages.message_id DESC LIMIT $most
        """;

    private const string BrowseAuthorSql = $"""
        {Columns} FROM messages INDEXED BY messages_by_author JOIN accounts ON accounts.account_id = author_id
        {BrowseConditions} AND author_id = $author
        ORDER BY messages.message_id DESC LIMIT $most
        """;

    private const string BrowseFilesSql = $"""
        {Columns} FROM messages INDEXED BY messages_with_files JOIN accounts ON accounts.account_id = author_id
        {BrowseConditions} AND attachment_count > 0 AND ($author = 0 OR author_id = $author)
        ORDER BY messages.message_id DESC LIMIT $most
        """;

    /// <summary>Returns a message as everyone sees it, also if it is deleted.</summary>
    public static Message? Find(SqliteConnection connection, ServerNumber server, long message)
    {
        Message? found = connection.ReadFirst(
            FindSql,
            row => Read(row, withOwnMarks: false),
            ("$message", message),
            ("$server", server.Value),
            ("$account", SqliteValue.Nothing));
        if (found is not null)
        {
            Fill(connection, server, found, reader: null);
        }

        return found;
    }

    /// <summary>Returns certain messages by their numbers, for example the first ones of several posts.</summary>
    public static Dictionary<ulong, Message> ReadAll(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        IEnumerable<ulong> messages)
    {
        List<Message> found = connection.ReadAll(
            ReadAllSql,
            row => Read(row, withOwnMarks: true),
            ("$server", server.Value),
            ("$account", reader.Value),
            ("$messages", $"[{string.Join(',', messages)}]"));
        foreach (Message message in found)
        {
            Fill(connection, server, message, reader);
        }

        return found.ToDictionary(message => message.MessageId);
    }

    /// <summary>Returns the messages of a place that are closest to a limit, the oldest first.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="reader">Whose own reactions and votes are included.</param>
    /// <param name="place">Which channel or thread.</param>
    /// <param name="limit">Messages before or after this one.</param>
    /// <param name="isAfter">Whether the messages after the limit are wanted.</param>
    /// <param name="most">How many. One more is read, to know whether there are more.</param>
    public static MessagePage ReadPage(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        Place place,
        long limit,
        bool isAfter,
        int most)
    {
        List<Message> messages = connection.ReadAll(
            isAfter ? ReadAfterSql : ReadBeforeSql,
            row => Read(row, withOwnMarks: true),
            ("$server", server.Value),
            ("$account", reader.Value),
            ("$channel", place.Channel),
            ("$thread", place.Thread),
            ("$limit", limit),
            ("$most", most + 1));
        MessagePage page = CreatePage(connection, server, reader, messages, most);
        if (!isAfter)
        {
            List<Message> sorted = [.. page.Messages.Reverse()];
            page.Messages.Clear();
            page.Messages.AddRange(sorted);
        }

        return page;
    }

    /// <summary>Returns the pinned messages of a place, the newest first.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="reader">Whose own reactions and votes are included.</param>
    /// <param name="place">Which channel or thread.</param>
    /// <param name="before">Only messages before this one.</param>
    /// <param name="most">How many. One more is read, to know whether there are more.</param>
    public static MessagePage ReadPinned(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        Place place,
        long before,
        int most)
    {
        List<Message> messages = connection.ReadAll(
            ReadPinnedSql,
            row => Read(row, withOwnMarks: true),
            ("$server", server.Value),
            ("$account", reader.Value),
            ("$channel", place.Channel),
            ("$thread", place.Thread),
            ("$limit", before),
            ("$most", most + 1));
        return CreatePage(connection, server, reader, messages, most);
    }

    /// <summary>
    /// Returns the messages that a search finds, by their own words or by the title of their post, the newest first.
    /// </summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="reader">Whose own reactions and votes are included.</param>
    /// <param name="search">What to look for, and where.</param>
    /// <param name="most">How many. One more is read, to know whether there are more.</param>
    public static MessagePage Search(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        SearchQuery search,
        int most)
    {
        List<Message> messages = search.Words is null
            ? Search(connection, ChooseBrowsing(search), server, reader, search, most + 1)
            : Search(connection, SearchSql, server, reader, search, most + 1);
        if (search is { Words: not null, HasFile: false })
        {
            // Each search returns its newest results, so the newest of both together are among them.
            messages =
            [
                .. messages.Concat(Search(connection, SearchTitlesSql, server, reader, search, most + 1))
                    .DistinctBy(message => message.MessageId)
                    .OrderByDescending(message => message.MessageId)
                    .Take(most + 1),
            ];
        }

        MessagePage page = CreatePage(connection, server, reader, messages, most);
        page.Threads.AddRange(page.Messages
            .Select(message => message.ThreadId)
            .Where(thread => thread != 0)
            .Distinct()
            .Select(thread => ThreadStore.Describe(connection, server, (long)thread))
            .OfType<Protocol.Messages.Thread>());
        return page;
    }

    private static string ChooseBrowsing(SearchQuery search)
    {
        return search switch
        {
            { HasFile: true } => BrowseFilesSql,
            { Author: not 0 } => BrowseAuthorSql,
            _ => BrowseSql,
        };
    }

    private static List<Message> Search(
        SqliteConnection connection,
        string sql,
        ServerNumber server,
        AccountId reader,
        SearchQuery search,
        int most)
    {
        return connection.ReadAll(
            sql,
            row => Read(row, withOwnMarks: true),
            ("$query", search.Words),
            ("$first", search.First),
            ("$limit", search.Before),
            ("$server", server.Value),
            ("$account", reader.Value),
            ("$channels", search.Channels),
            ("$author", search.Author),
            ("$most", most));
    }

    private static MessagePage CreatePage(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        List<Message> messages,
        int most)
    {
        var page = new MessagePage { HasMore = messages.Count > most };
        foreach (Message message in messages.Take(most))
        {
            Fill(connection, server, message, reader);
            page.Messages.Add(message);
        }

        return page;
    }

    /// <summary>
    /// Adds what few messages have. It was only noted so far, because their rows were still being read.
    /// </summary>
    private static void Fill(SqliteConnection connection, ServerNumber server, Message message, AccountId? reader)
    {
        if (message.Poll is not null)
        {
            PollStore.Fill(connection, server, message, reader);
        }

        if (message.Attachments.Count > 0)
        {
            message.Attachments.Clear();
            message.Attachments.AddRange(AttachmentStore.List(connection, server, (long)message.MessageId));
        }

        if (message.Item is not null
            && ItemStore.Find(connection, server, (long)message.Item.ItemId) is { IsHidden: false } item)
        {
            message.Item.Item = item;
        }

        if (message.Forwarded is not null)
        {
            ForwardStore.Fill(connection, server, message);
        }
    }

    private static Message Read(SqliteRow row, bool withOwnMarks)
    {
        var message = new Message
        {
            MessageId = (ulong)row.GetInt64(0),
            ChannelId = (ulong)row.GetInt64(1),
            ThreadId = (ulong)row.GetInt64(2),
            SentAtMs = (ulong)row.GetInt64(5),
            IsDeleted = row.GetBoolean(8),
        };
        AddCreatedPosts(message, row.GetStringOrNull(13));
        if (message.IsDeleted)
        {
            return message;
        }

        message.AuthorId = (ulong)row.GetInt64(3);
        message.AuthorName = row.GetString(4);
        message.EditedAtMs = (ulong)row.GetInt64(6);
        message.Text = row.GetString(7);
        message.ReplyToId = (ulong)row.GetInt64(9);
        message.IsPinned = row.GetBoolean(10);
        AddReactions(message, row.GetStringOrNull(11));

        // These only get their content in Fill.
        if (row.GetBoolean(12))
        {
            message.Poll = new Poll();
        }

        if (row.GetBoolean(15))
        {
            message.Attachments.Add(new Attachment());
        }

        if (row.GetInt64OrNull(16) is long item)
        {
            message.Item = new MessageItem { ItemId = (ulong)item };
        }

        if (row.GetInt64(17) is not 0 and long forwardedAt)
        {
            message.Forwarded = new Forwarded { SentAtMs = (ulong)forwardedAt };
        }

        if (withOwnMarks)
        {
            message.OwnMarks = ReactionStore.DescribeOwn(
                message.MessageId,
                row.GetStringOrNull(14),
                row.GetBoolean(18));
        }

        return message;
    }

    /// <summary>Reads pairs of a post and its forum.</summary>
    private static void AddCreatedPosts(Message message, string? stored)
    {
        string[] parts = stored?.Split(' ') ?? [];
        for (int i = 0; i < parts.Length; i += 2)
        {
            message.CreatedPosts.Add(new CreatedPost
            {
                ThreadId = ulong.Parse(parts[i], CultureInfo.InvariantCulture),
                ChannelId = ulong.Parse(parts[i + 1], CultureInfo.InvariantCulture),
            });
        }
    }

    /// <summary>Reads pairs of an emoji and a number. No emoji contains a space.</summary>
    private static void AddReactions(Message message, string? stored)
    {
        string[] parts = stored?.Split(' ') ?? [];
        for (int i = 0; i < parts.Length; i += 2)
        {
            message.Reactions.Add(new Reaction { Emoji = parts[i], Count = uint.Parse(parts[i + 1]) });
        }
    }
}
