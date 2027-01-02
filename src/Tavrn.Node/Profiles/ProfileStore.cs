using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Files;
using Tavrn.Node.Servers;

namespace Tavrn.Node.Profiles;

/// <summary>SQL for what people tell about themselves. The database counts who uses the files by itself.</summary>
internal static class ProfileStore
{
    private const string SetAboutSql = "UPDATE accounts SET about = $about WHERE account_id = $account";

    private const string AddPictureSql = """
        INSERT INTO profile_pictures (picture_id, account_id, file_number, media_type)
        VALUES ($picture, $account, $file, $type)
        """;

    private const string RemovePictureSql = """
        DELETE FROM profile_pictures WHERE account_id = $account AND ($picture IS NULL OR picture_id = $picture)
        """;

    private const string FindOwnPictureSql = """
        SELECT picture_id, hash, media_type FROM profile_pictures JOIN files USING (file_number)
        WHERE account_id = $account
        """;

    // Accounts in the archive are members that nobody sees.
    private const string FindPictureOfMemberSql = """
        SELECT picture_id, hash, media_type FROM profile_pictures JOIN files USING (file_number)
        JOIN accounts USING (account_id)
        WHERE picture_id = $picture AND accounts.deleted_at IS NULL AND EXISTS (
            SELECT 1 FROM server_members
            WHERE server_members.server_number = $server AND server_members.account_id = accounts.account_id)
        """;

    public static void SetAbout(SqliteConnection connection, AccountId account, string about)
    {
        connection.Run(SetAboutSql, ("$account", account.Value), ("$about", about));
    }

    /// <summary>Gives an account without a picture a new one.</summary>
    /// <param name="connection">The connection of the change.</param>
    /// <param name="account">Whose picture it is.</param>
    /// <param name="picture">A new random number, so that apps notice the change.</param>
    /// <param name="file">The content.</param>
    /// <param name="type">What the content is.</param>
    public static void AddPicture(
        SqliteConnection connection,
        AccountId account,
        long picture,
        long file,
        MediaType type)
    {
        connection.Run(
            AddPictureSql,
            ("$picture", picture),
            ("$account", account.Value),
            ("$file", file),
            ("$type", (long)type));
    }

    /// <param name="connection">The connection of the change.</param>
    /// <param name="account">Whose picture.</param>
    /// <param name="picture">Only this one, or nothing for whatever the account has.</param>
    /// <returns>False if there was none.</returns>
    public static bool RemovePicture(SqliteConnection connection, AccountId account, long? picture = null)
    {
        return connection.Run(RemovePictureSql, ("$account", account.Value), ("$picture", picture)) == 1;
    }

    public static FileContent? FindOwnPicture(SqliteConnection connection, AccountId account)
    {
        return connection.ReadFirst(FindOwnPictureSql, ReadPicture, ("$account", account.Value));
    }

    /// <summary>Returns a picture if it belongs to a member of the Server.</summary>
    public static FileContent? FindPicture(SqliteConnection connection, ServerNumber server, long picture)
    {
        return connection.ReadFirst(
            FindPictureOfMemberSql,
            ReadPicture,
            ("$picture", picture),
            ("$server", server.Value));
    }

    private static FileContent ReadPicture(SqliteRow row)
    {
        return new FileContent(row.GetInt64(0), "picture", row.GetBytes(1), (MediaType)row.GetInt64(2));
    }
}
