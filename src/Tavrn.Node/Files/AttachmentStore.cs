using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>SQL for the files of messages. They are deleted together with their message.</summary>
internal static class AttachmentStore
{
    private const string AddSql = """
        INSERT INTO attachments (
            file_id, message_id, server_number, position, name, size, file_number, media_type, width, height)
        SELECT upload_id, $message, server_number, $position, name, size, file_number, media_type, width, height
        FROM uploads WHERE upload_id = $upload AND server_number = $server
        """;

    private const string CopySql = """
        INSERT INTO attachments (
            file_id, message_id, server_number, position, name, size, file_number, media_type, width, height)
        SELECT $copy, $message, $server, position, name, size, file_number, media_type, width, height
        FROM attachments WHERE file_id = $file AND server_number = $source
        """;

    private const string ListSql = """
        SELECT file_id, name, size, media_type, width, height
        FROM attachments WHERE message_id = $message AND server_number = $server ORDER BY position
        """;

    // The same rules as for reading the message: a deleted one has no files, and neither has one of a deleted account
    // that wants its messages gone.
    private const string FindSql = """
        SELECT messages.channel_id, name, hash, media_type
        FROM attachments JOIN files USING (file_number) JOIN messages USING (message_id)
            JOIN accounts ON account_id = author_id
        WHERE file_id = $file AND attachments.server_number = $server AND is_deleted = 0 AND deletes_messages = 0
        """;

    /// <summary>Turns an upload into a file of a message.</summary>
    /// <param name="connection">The connection of the change.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="message">Which message.</param>
    /// <param name="position">The place among the files of the message.</param>
    /// <param name="upload">A finished upload. Afterwards, it only exists as the file.</param>
    public static void Add(SqliteConnection connection, ServerNumber server, long message, int position, long upload)
    {
        connection.Run(
            AddSql,
            ("$message", message),
            ("$position", position),
            ("$upload", upload),
            ("$server", server.Value));
        UploadStore.Remove(connection, server, upload);
    }

    /// <summary>Gives another message the same file. The content is not stored again.</summary>
    /// <param name="connection">The connection of the change.</param>
    /// <param name="source">The Server of the file.</param>
    /// <param name="file">Which file.</param>
    /// <param name="server">The Server of the other message.</param>
    /// <param name="message">The other message.</param>
    public static void Copy(
        SqliteConnection connection,
        ServerNumber source,
        long file,
        ServerNumber server,
        long message)
    {
        connection.Run(
            CopySql,
            ("$file", file),
            ("$source", source.Value),
            ("$copy", RandomId.Create()),
            ("$server", server.Value),
            ("$message", message));
    }

    public static List<Attachment> List(SqliteConnection connection, ServerNumber server, long message)
    {
        return connection.ReadAll(
            ListSql,
            row => new Attachment
            {
                FileId = (ulong)row.GetInt64(0),
                Name = row.GetString(1),
                Size = (ulong)row.GetInt64(2),
                MediaType = MediaTypes.GetName((MediaType)row.GetInt64(3)),
                Width = (uint)row.GetInt64(4),
                Height = (uint)row.GetInt64(5),
            },
            ("$message", message),
            ("$server", server.Value));
    }

    /// <summary>Returns a file of a message on this Server that is not deleted.</summary>
    public static FoundAttachment? Find(SqliteConnection connection, ServerNumber server, long file)
    {
        return connection.ReadFirst(
            FindSql,
            row => new FoundAttachment(
                row.GetInt64(0),
                new FileContent(file, row.GetString(1), row.GetBytes(2), (MediaType)row.GetInt64(3))),
            ("$file", file),
            ("$server", server.Value));
    }
}
