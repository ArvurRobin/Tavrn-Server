using System.Security.Cryptography;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using OtpNet;
using Tavrn.Hosting.Security;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Files;
using Tavrn.Node.Identity;
using Tavrn.Node.Login;
using Tavrn.Node.Mail;
using Tavrn.Node.Presence;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Tavrn.Testing;
using Xunit;

namespace Tavrn.Node.Tests.Accounts;

/// <summary>The accounts of a Node in a temporary folder, without the rest of the program.</summary>
internal sealed class TestAccounts : IAsyncDisposable
{
    public const string Password = "correct horse battery";

    // Hashing a password is slow on purpose, and the tests create thousands of accounts. So all share one real hash.
    private static readonly Lazy<Task<byte[]>> s_passwordHash = new(HashPasswordAsync);

    private readonly TemporaryFolder _temporary = new();
    private readonly OneTimeCode[] _backupCodes = [OneTimeCode.Create(), OneTimeCode.Create()];
    private Database? _database;
    private NodeKeys? _keys;

    public string FolderPath => _temporary.Path;

    public TestClock Clock { get; } = new();

    public PasswordHasher Passwords { get; } = new();

    public AuthenticatorSecret Authenticator { get; } = AuthenticatorSecret.Create();

    public Database Database => _database!;

    public NodeKeys Keys => _keys!;

    public Permissions Permissions { get; private set; } = null!;

    public OnlineStatus Online { get; } = new();

    /// <summary>What answering requests about Servers needs.</summary>
    public ServerServices Services { get; private set; } = null!;

    public AccountService Accounts { get; private set; } = null!;

    public AccountAdministration Administration { get; private set; } = null!;

    public AccountCare Care { get; private set; } = null!;

    public InactiveAccounts InactiveAccounts { get; private set; } = null!;

    public NodeMail Mail { get; private set; } = null!;

    public SecondFactor SecondFactor { get; private set; } = null!;

    public Sessions Sessions { get; private set; } = null!;

    public ContentFolder Files { get; private set; } = null!;

    /// <summary>What the disk has left. The tests must not depend on the one of the machine.</summary>
    public long FreeDiskBytes { get; set; } = 1L << 40;

    /// <summary>The backup codes of every account that a test creates.</summary>
    public IReadOnlyList<OneTimeCode> BackupCodes => _backupCodes;

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SchemaChange> changes = SchemaChanges.FromAssembly(typeof(NodeHost).Assembly);
        _database = TestDatabase.Open(_temporary.File("tavrn.db"), changes);
        var store = new NodeKeyStore(DataFolder.Open(_temporary.Path), _database);
        _keys = (await store.OpenAsync(cancellationToken)).Keys!;
        Permissions = new Permissions(_database);
        Files = new ContentFolder(_temporary.Path, () => FreeDiskBytes);
        Services = new ServerServices(Permissions, new MessageLimits(Clock), new SlowMode(), Online, Files);
        Accounts = new AccountService(_database, Passwords, _keys, Permissions, Clock);
        Administration = new AccountAdministration(_database, Clock);
        SecondFactor = new SecondFactor(_database, _keys, Clock);
        Sessions = new Sessions(_database, Clock);
        Care = new AccountCare(_database, SecondFactor, Clock);
        Mail = new NodeMail(_database, _keys, Clock, NullLogger<NodeMail>.Instance);
        InactiveAccounts = new InactiveAccounts(_database, Mail, Clock);
    }

    public OwnAccount CreateOwnAccount()
    {
        var ticket = new AuthenticatorTicket(Keys, Clock);
        return new OwnAccount(Database, Passwords, SecondFactor, Sessions, ticket, Keys, Mail, Clock);
    }

    public NewAccount NewAccount(string username)
    {
        return new NewAccount(username, Password, Authenticator, UsedStep: 123, _backupCodes);
    }

    /// <summary>Returns what the authenticator app shows now. Each code works only once.</summary>
    public string ShowCode()
    {
        return new Totp(Authenticator.Bytes.ToArray()).ComputeTotp(Clock.Now.UtcDateTime);
    }

    /// <summary>Waits until the authenticator app shows a new code, and returns it.</summary>
    public string ShowNextCode()
    {
        Clock.Now += TimeSpan.FromSeconds(30);
        return ShowCode();
    }

    /// <summary>Creates an account that can be used at once.</summary>
    public async Task<AccountId> SignUpAsync(string username, CancellationToken cancellationToken)
    {
        byte[] passwordHash = await s_passwordHash.Value;
        return await Database.WriteAsync(
            connection => Accounts.Add(
                connection,
                NewAccount(username),
                passwordHash,
                isNodeAdmin: false,
                isWaiting: false),
            cancellationToken);
    }

    /// <summary>Creates the first Node Admin of the Node.</summary>
    public async Task<AccountId> CreateNodeAdminAsync(string username, CancellationToken cancellationToken)
    {
        Assert.True(await Accounts.TryCreateFirstNodeAdminAsync(
            NewAccount(username),
            serverName: null,
            cancellationToken));
        return await FindIdAsync(username, cancellationToken);
    }

    /// <summary>Creates a listed Server that everyone can join, whoever may create Servers.</summary>
    public async Task<ServerNumber> CreateServerAsync(
        AccountId owner,
        string name,
        CancellationToken cancellationToken)
    {
        var request = new CreateServerRequest
        {
            Name = name,
            DisplayName = name,
            IsListed = true,
            JoinMode = JoinMode.Open,
        };
        return await Database.WriteAsync(
            connection =>
            {
                ServerCreation.Save(connection, ServerCreationMode.Everyone, limit: 1000);
                return ServerCreation.Create(connection, owner, request, Clock.Now.ToUnixTimeMilliseconds());
            },
            cancellationToken);
    }

    /// <summary>Logs an account in without a password, and returns its session.</summary>
    public async Task<Session> StartSessionAsync(AccountId account, CancellationToken cancellationToken)
    {
        SessionKey key = await Database.WriteAsync(
            connection => Sessions.Start(connection, account, "Test"),
            cancellationToken);
        return (await Sessions.FindAsync(key, cancellationToken)).Session!;
    }

    /// <summary>Runs the daily clean-up until it has done what the test waits for.</summary>
    /// <param name="sql">Reads a number that is 1 as soon as the work is done.</param>
    /// <param name="cancellationToken">The time limit of the tests, in case the work is never done.</param>
    public async Task CleanUpUntilAsync(string sql, CancellationToken cancellationToken)
    {
        using var cleaner = new ExpiredEntryCleaner(Database, InactiveAccounts, new NodeDoor(isOpen: true), Clock);
        await cleaner.StartAsync(cancellationToken);
        while ((long)await ReadAsync(sql, cancellationToken) != 1)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), cancellationToken);
        }

        await cleaner.StopAsync(cancellationToken);
    }

    /// <summary>Lets the Node send emails through a mail server on this machine.</summary>
    public async Task SetUpMailAsync(
        int port,
        string username,
        string password,
        MailEncryption encryption,
        CancellationToken cancellationToken)
    {
        var settings = new MailSettings(
            "localhost",
            port,
            encryption,
            username,
            "node@example.org",
            "https://chat.example.org");
        await Database.WriteAsync(
            connection =>
            {
                Mail.Write(connection, settings, password);
                return true;
            },
            cancellationToken);
        await Mail.LoadAsync(cancellationToken);
    }

    public async Task<int> RunAsync(string sql, CancellationToken cancellationToken)
    {
        return await Database.WriteAsync(Run, cancellationToken);

        int Run(SqliteConnection connection)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        }
    }

    public async Task<AccountId> FindIdAsync(string username, CancellationToken cancellationToken)
    {
        // Only names from tests, so they can be part of the text.
        string sql = $"SELECT account_id FROM accounts WHERE username = '{username}'";
        return new AccountId((long)await ReadAsync(sql, cancellationToken));
    }

    public async Task<object> ReadAsync(string sql, CancellationToken cancellationToken)
    {
        return await Database.ReadAsync(Read, cancellationToken);

        object Read(SqliteConnection connection)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar()!;
        }
    }

    /// <summary>Deletes all messages and Servers that have to go at the moment.</summary>
    public async Task RemoveMessagesAsync(CancellationToken cancellationToken)
    {
        using var remover = new MessageRemover(Database, new NodeDoor(isOpen: true), Clock);
        await remover.RunOnceAsync(cancellationToken);
    }

    /// <summary>
    /// Returns how SQLite would run the query, one line per table, for example whether it uses an index.
    /// </summary>
    public async Task<string> ExplainAsync(string sql, CancellationToken cancellationToken)
    {
        return await Database.ReadAsync(Explain, cancellationToken);

        string Explain(SqliteConnection connection)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            foreach (string name in sql.Split([' ', '\r', '\n', ')']).Where(part => part.StartsWith('$')).Distinct())
            {
                command.Parameters.AddWithValue(name, 1);
            }

            using SqliteDataReader reader = command.ExecuteReader();
            var plan = new List<string>();
            while (reader.Read())
            {
                plan.Add(reader.GetString(3));
            }

            return string.Join('\n', plan);
        }
    }

    /// <summary>Lets an upload of 100 bytes be complete, without a file behind it.</summary>
    public async Task FinishUploadAsync(ByteString server, ulong upload, CancellationToken cancellationToken)
    {
        await Database.WriteAsync(
            connection =>
            {
                Assert.True(ServerId.TryRead(server.Span, out ServerId id));
                long file = FileStore.FindOrAdd(connection, RandomNumberGenerator.GetBytes(32), size: 100);
                return UploadStore.Finish(
                    connection,
                    ServerStore.Find(connection, id)!.Number,
                    (long)upload,
                    file,
                    new FileFacts(MediaType.Png, Width: 128, Height: 128));
            },
            cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _keys?.Dispose();
        Permissions.Dispose();
        await Database.DisposeAsync();
        Authenticator.Dispose();
        Passwords.Dispose();
        _temporary.Dispose();
    }

    private static async Task<byte[]> HashPasswordAsync()
    {
        using var passwords = new PasswordHasher();
        return await passwords.HashAsync(Password, CancellationToken.None);
    }
}
