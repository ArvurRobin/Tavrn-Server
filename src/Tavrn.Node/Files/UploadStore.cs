using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>SQL for uploads that no message uses yet. The database counts their storage by itself.</summary>
internal static class UploadStore
{
    private const string AddSql = """
        INSERT INTO uploads (upload_id, server_number, account_id, channel_id, item_kind, name, size, started_at)
        VALUES ($upload, $server, $account, $channel, $kind, $name, $size, $now)
        """;

    private const string FindSql = """
        SELECT upload_id, channel_id, COALESCE(item_kind, 0), name, size, file_number, media_type, width, height
        FROM uploads WHERE upload_id = $upload AND server_number = $server AND account_id = $account
        """;

    private const string CountSql = """
        SELECT COUNT(*) FROM uploads WHERE server_number = $server AND account_id = $account
        """;

    private const string FinishSql = """
        UPDATE uploads SET file_number = $file, media_type = $type, width = $width, height = $height
        WHERE upload_id = $upload AND server_number = $server AND file_number IS NULL
        """;

    private const string RemoveSql = "DELETE FROM uploads WHERE upload_id = $upload AND server_number = $server";

    private const string KeepSql = """
        UPDATE uploads SET started_at = $time WHERE upload_id = $upload AND server_number = $server
        """;

    private const string IsWaitingSql = """
        SELECT EXISTS (SELECT 1 FROM uploads WHERE upload_id = $upload AND file_number IS NULL)
        """;

    private const string CountMissingBytesSql = """
        SELECT COALESCE(SUM(size), 0) FROM uploads WHERE file_number IS NULL
        """;

    private const string HasOldSql = "SELECT EXISTS (SELECT 1 FROM uploads WHERE started_at <= $latest)";
    private const string RemoveOldSql = "DELETE FROM uploads WHERE started_at <= $latest";

    public static void Add(SqliteConnection connection, ServerNumber server, long id, NewUpload upload, long now)
    {
        connection.Run(
            AddSql,
            ("$upload", id),
            ("$server", server.Value),
            ("$account", upload.Account.Value),
            ("$channel", upload.Channel),
            ("$kind", upload.Channel is null ? (long)upload.ItemKind : SqliteValue.Nothing),
            ("$name", upload.Name),
            ("$size", upload.Size),
            ("$now", now));
    }

    /// <summary>Returns an upload, unless it belongs to someone else or to another Server.</summary>
    public static UploadRow? Find(SqliteConnection connection, ServerNumber server, AccountId account, long upload)
    {
        return connection.ReadFirst(
            FindSql,
            row => new UploadRow(
                row.GetInt64(0),
                row.GetInt64OrNull(1),
                (ItemKind)row.GetInt64(2),
                row.GetString(3),
                row.GetInt64(4),
                row.GetInt64OrNull(5),
                new FileFacts((MediaType)row.GetInt64(6), row.GetInt32(7), row.GetInt32(8))),
            ("$upload", upload),
            ("$server", server.Value),
            ("$account", account.Value));
    }

    /// <summary>Counts the uploads of someone that no message uses yet.</summary>
    public static long Count(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return (long)connection.ReadValue(CountSql, ("$server", server.Value), ("$account", account.Value))!;
    }

    /// <summary>Notes that everything has arrived.</summary>
    /// <returns>False if the upload was cancelled meanwhile.</returns>
    public static bool Finish(
        SqliteConnection connection,
        ServerNumber server,
        long upload,
        long fileNumber,
        FileFacts facts)
    {
        return connection.Run(
            FinishSql,
            ("$upload", upload),
            ("$server", server.Value),
            ("$file", fileNumber),
            ("$type", (long)facts.Type),
            ("$width", facts.Width),
            ("$height", facts.Height)) == 1;
    }

    /// <summary>Lets the time of an upload begin later, because it is needed then.</summary>
    public static void Keep(SqliteConnection connection, ServerNumber server, long upload, long time)
    {
        connection.Run(KeepSql, ("$upload", upload), ("$server", server.Value), ("$time", time));
    }

    public static void Remove(SqliteConnection connection, ServerNumber server, long upload)
    {
        connection.Run(RemoveSql, ("$upload", upload), ("$server", server.Value));
    }

    /// <summary>Tells whether the Node still waits for content.</summary>
    public static bool IsWaiting(SqliteConnection connection, long upload)
    {
        return connection.ReadAnswer(IsWaitingSql, ("$upload", upload));
    }

    /// <summary>Returns how much space all unfinished uploads on the Node will need together.</summary>
    public static long CountMissingBytes(SqliteConnection connection)
    {
        return (long)connection.ReadValue(CountMissingBytesSql)!;
    }

    public static bool HasOld(SqliteConnection connection, long latest)
    {
        return connection.ReadAnswer(HasOldSql, ("$latest", latest));
    }

    /// <returns>How many uploads were deleted.</returns>
    public static int RemoveOld(SqliteConnection connection, long latest)
    {
        return connection.Run(RemoveOldSql, ("$latest", latest));
    }
}
