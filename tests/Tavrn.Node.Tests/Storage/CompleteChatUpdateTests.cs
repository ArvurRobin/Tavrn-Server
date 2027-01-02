using Tavrn.Hosting.Storage;
using Tavrn.Testing;
using Xunit;

namespace Tavrn.Node.Tests.Storage;

public sealed class CompleteChatUpdateTests : IDisposable
{
    private const int LastSchemaBefore = 19;

    private readonly TemporaryFolder _temporary = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _temporary.Dispose();
    }

    [Fact]
    public async Task Update_CountsRepliesAndFindsMessagesWithFiles()
    {
        SchemaChange[] changes = [.. SchemaChanges.FromAssembly(typeof(NodeHost).Assembly)];
        await using (Database old = Open(changes[..LastSchemaBefore]))
        {
            await old.WriteAsync(
                connection =>
                {
                    connection.Run("""
                        INSERT INTO accounts (account_id, username, is_node_admin, created_at)
                        VALUES (1000001, 'anna', 0, 0)
                        """);
                    connection.Run("""
                        INSERT INTO servers
                            (server_number, server_id, name, display_name, join_mode, is_listed, owner_id, created_at)
                        VALUES (1, randomblob(16), 'Tavern', 'Tavern', 1, 1, 1000001, 0)
                        """);
                    connection.Run("""
                        INSERT INTO channels (server_number, channel_id, kind, name, topic, position)
                        VALUES (1, 6, 3, 'questions', '', 0)
                        """);
                    connection.Run("""
                        INSERT INTO threads (server_number, thread_id, channel_id, message_id, name, created_by)
                        VALUES (1, 7, 6, 1, 'Sound', 1000001), (1, 8, 6, 2, 'Picture', 1000001)
                        """);
                    return connection.Run("""
                        INSERT INTO messages
                            (message_id, server_number, channel_id, thread_id, author_id, sent_at, text, is_deleted,
                            attachment_count)
                        VALUES (1, 1, 6, 7, 1000001, 0, 'a', 0, 0), (2, 1, 6, 8, 1000001, 0, 'b', 0, 0),
                            (3, 1, 6, 7, 1000001, 0, 'c', 0, 1), (4, 1, 6, 7, 1000001, 0, 'd', 0, 0),
                            (5, 1, 6, 7, NULL, 0, '', 1, 0)
                        """);
                },
                TestEnd);
        }

        await using Database updated = Open(changes);

        Assert.Equal("7:2 8:0", await updated.ReadAsync(
            connection => connection.ReadValue("""
                SELECT group_concat(thread_id || ':' || reply_count, ' ' ORDER BY thread_id) FROM threads
                """),
            TestEnd));
        Assert.Equal("3", await updated.ReadAsync(
            connection => connection.ReadValue("""
                SELECT group_concat(rowid) FROM message_search WHERE message_search MATCH 'place : file'
                """),
            TestEnd));

        // Fails if the index contains anything else than the messages do.
        await updated.WriteAsync(
            connection => connection.Run("""
                INSERT INTO message_search (message_search, rank) VALUES ('integrity-check', 1)
                """),
            TestEnd);
    }

    private Database Open(SchemaChange[] changes)
    {
        return TestDatabase.Open(_temporary.File("tavrn.db"), changes);
    }
}
