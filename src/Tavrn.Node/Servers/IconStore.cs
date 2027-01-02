using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Files;

namespace Tavrn.Node.Servers;

/// <summary>SQL for the icons of Servers. Each Server has one at most.</summary>
internal static class IconStore
{
    private const string AddSql = """
        INSERT INTO server_icons (icon_id, server_number, size, file_number, media_type)
        SELECT upload_id, server_number, size, file_number, media_type
        FROM uploads WHERE upload_id = $upload AND server_number = $server
        """;

    private const string FindSql = """
        SELECT hash, media_type FROM server_icons JOIN files USING (file_number)
        WHERE icon_id = $icon AND server_number = $server
        """;

    private const string RemoveSql = "DELETE FROM server_icons WHERE icon_id = $icon AND server_number = $server";
    private const string RemoveAllSql = "DELETE FROM server_icons WHERE server_number = $server";

    /// <summary>Turns a finished upload into the icon of a Server that has none.</summary>
    public static void Add(SqliteConnection connection, ServerNumber server, long upload)
    {
        connection.Run(AddSql, ("$upload", upload), ("$server", server.Value));
        UploadStore.Remove(connection, server, upload);
    }

    /// <summary>Returns the icon of this Server, or nothing if it has another one by now.</summary>
    public static FileContent? Find(SqliteConnection connection, ServerNumber server, long icon)
    {
        return connection.ReadFirst(
            FindSql,
            row => new FileContent(icon, "icon", row.GetBytes(0), (MediaType)row.GetInt64(1)),
            ("$icon", icon),
            ("$server", server.Value));
    }

    public static void Remove(SqliteConnection connection, ServerNumber server, long icon)
    {
        connection.Run(RemoveSql, ("$icon", icon), ("$server", server.Value));
    }

    public static void RemoveAll(SqliteConnection connection, ServerNumber server)
    {
        connection.Run(RemoveAllSql, ("$server", server.Value));
    }
}
