using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>
/// SQL for channels and categories. Their rules are in <see cref="RuleStore"/>, and the tags of forums in
/// <see cref="ForumTagStore"/>.
/// </summary>
internal static class ChannelStore
{
    // Channels without a category come first.
    private const string ListSql = """
        SELECT channel_id, channels.kind, channels.name, topic, COALESCE(channels.category_id, 0),
            COALESCE((SELECT thumbnail_id FROM channel_thumbnails
                WHERE channel_thumbnails.server_number = $server
                    AND channel_thumbnails.channel_id = channels.channel_id), 0),
            slow_mode_seconds
        FROM channels
        LEFT JOIN categories ON categories.server_number = channels.server_number
            AND categories.category_id = channels.category_id
        WHERE channels.server_number = $server
        ORDER BY COALESCE(categories.position, -1), channels.position
        """;

    private const string FindSql = """
        SELECT channel_id, kind, name, topic, COALESCE(category_id, 0),
            COALESCE((SELECT thumbnail_id FROM channel_thumbnails
                WHERE channel_thumbnails.server_number = $server AND channel_thumbnails.channel_id = $channel), 0),
            slow_mode_seconds
        FROM channels
        WHERE server_number = $server AND channel_id = $channel
        """;

    private const string AddSql = """
        INSERT INTO channels (server_number, channel_id, kind, name, topic, category_id, position, slow_mode_seconds)
        VALUES ($server, $channel, $kind, $name, $topic, $category, 0, $slowMode)
        """;

    private const string ChangeSql = """
        UPDATE channels SET name = $name, topic = $topic, category_id = $category,
            slow_mode_seconds = $slowMode
        WHERE server_number = $server AND channel_id = $channel
        """;

    private const string ReadSlowModeSql = """
        SELECT slow_mode_seconds FROM channels WHERE server_number = $server AND channel_id = $channel
        """;

    private const string RemoveSql = "DELETE FROM channels WHERE server_number = $server AND channel_id = $channel";

    private const string ListIdsInCategorySql = """
        SELECT channel_id FROM channels WHERE server_number = $server AND category_id IS $category ORDER BY position
        """;

    private const string SetPositionSql = """
        UPDATE channels SET position = $position WHERE server_number = $server AND channel_id = $channel
        """;

    private const string ListCategoriesSql = """
        SELECT category_id, name FROM categories WHERE server_number = $server ORDER BY position
        """;

    private const string AddCategorySql = """
        INSERT INTO categories (server_number, category_id, name, position)
        VALUES ($server, $category, $name, $position)
        """;

    private const string RenameCategorySql = """
        UPDATE categories SET name = $name WHERE server_number = $server AND category_id = $category
        """;

    private const string SetCategoryPositionSql = """
        UPDATE categories SET position = $position WHERE server_number = $server AND category_id = $category
        """;

    private const string RemoveCategorySql = """
        UPDATE channels SET category_id = NULL WHERE server_number = $server AND category_id = $category;
        DELETE FROM categories WHERE server_number = $server AND category_id = $category;
        """;

    /// <summary>Lists the channels in the order in which apps show them, without levels and tags.</summary>
    public static List<Channel> List(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListSql, ReadChannel, ("$server", server.Value));
    }

    public static Channel? Find(SqliteConnection connection, ServerNumber server, long channel)
    {
        return connection.ReadFirst(FindSql, ReadChannel, ("$server", server.Value), ("$channel", channel));
    }

    /// <param name="connection">The connection of the change.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="channel">The new channel with its ID. A category of 0 means none.</param>
    public static void Add(SqliteConnection connection, ServerNumber server, Channel channel)
    {
        connection.Run(
            AddSql,
            ("$server", server.Value),
            ("$channel", (long)channel.ChannelId),
            ("$kind", (long)channel.Kind),
            ("$name", channel.Name),
            ("$topic", channel.Topic),
            ("$category", ToKey(channel.CategoryId)),
            ("$slowMode", channel.SlowModeSeconds));
    }

    /// <summary>Changes the name, the topic, the category and the slow mode.</summary>
    public static void Change(SqliteConnection connection, ServerNumber server, Channel channel)
    {
        connection.Run(
            ChangeSql,
            ("$server", server.Value),
            ("$channel", (long)channel.ChannelId),
            ("$name", channel.Name),
            ("$topic", channel.Topic),
            ("$category", ToKey(channel.CategoryId)),
            ("$slowMode", channel.SlowModeSeconds));
    }

    /// <summary>Returns how many seconds members have to wait between two messages, or 0.</summary>
    public static long ReadSlowMode(SqliteConnection connection, ServerNumber server, long channel)
    {
        return connection.ReadValue(ReadSlowModeSql, ("$server", server.Value), ("$channel", channel)) as long? ?? 0;
    }

    public static void Remove(SqliteConnection connection, ServerNumber server, long channel)
    {
        connection.Run(RemoveSql, ("$server", server.Value), ("$channel", channel));
    }

    /// <summary>Lists the channels of a category in their order. The category 0 stands for those without one.</summary>
    public static List<long> ListIdsInCategory(SqliteConnection connection, ServerNumber server, ulong category)
    {
        return connection.ReadAll(
            ListIdsInCategorySql,
            row => row.GetInt64(0),
            ("$server", server.Value),
            ("$category", ToKey(category)));
    }

    public static void SetOrder(SqliteConnection connection, ServerNumber server, List<long> channels)
    {
        foreach ((int position, long channel) in channels.Index())
        {
            connection.Run(
                SetPositionSql,
                ("$server", server.Value),
                ("$channel", channel),
                ("$position", position));
        }
    }

    /// <summary>Lists the categories in their order.</summary>
    public static List<Category> ListCategories(SqliteConnection connection, ServerNumber server)
    {
        return connection.ReadAll(ListCategoriesSql, ReadCategory, ("$server", server.Value));
    }

    public static void AddCategory(
        SqliteConnection connection,
        ServerNumber server,
        long category,
        string name,
        int position)
    {
        connection.Run(
            AddCategorySql,
            ("$server", server.Value),
            ("$category", category),
            ("$name", name),
            ("$position", position));
    }

    public static void RenameCategory(SqliteConnection connection, ServerNumber server, long category, string name)
    {
        connection.Run(RenameCategorySql, ("$server", server.Value), ("$category", category), ("$name", name));
    }

    public static void SetCategoryOrder(SqliteConnection connection, ServerNumber server, List<long> categories)
    {
        foreach ((int position, long category) in categories.Index())
        {
            connection.Run(
                SetCategoryPositionSql,
                ("$server", server.Value),
                ("$category", category),
                ("$position", position));
        }
    }

    /// <summary>Deletes a category. Its channels stay without one.</summary>
    public static void RemoveCategory(SqliteConnection connection, ServerNumber server, long category)
    {
        connection.Run(RemoveCategorySql, ("$server", server.Value), ("$category", category));
    }

    private static long? ToKey(ulong category)
    {
        return category == 0 ? null : (long)category;
    }

    private static Channel ReadChannel(SqliteRow row)
    {
        return new Channel
        {
            ChannelId = (ulong)row.GetInt64(0),
            Kind = (ChannelKind)row.GetInt64(1),
            Name = row.GetString(2),
            Topic = row.GetString(3),
            CategoryId = (ulong)row.GetInt64(4),
            ThumbnailId = (ulong)row.GetInt64(5),
            SlowModeSeconds = (uint)row.GetInt64(6),
        };
    }

    private static Category ReadCategory(SqliteRow row)
    {
        return new Category { CategoryId = (ulong)row.GetInt64(0), Name = row.GetString(1) };
    }
}
