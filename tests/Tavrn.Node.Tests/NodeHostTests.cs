using System.Net;
using System.Net.Sockets;
using Tavrn.Hosting.Storage;
using Tavrn.Testing;
using Xunit;

namespace Tavrn.Node.Tests;

public sealed class NodeHostTests : IDisposable
{
    private readonly TemporaryFolder _temporary = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private string DatabaseFile => _temporary.File("tavrn.db");

    public void Dispose()
    {
        _temporary.Dispose();
    }

    [Fact]
    public async Task Run_LogsStartAndStopAndLeavesACleanDatabase()
    {
        TestSettings.WriteWithFreePort(_temporary);
        using var stop = new CancellationTokenSource();
        Task<int> run = NodeHost.RunAsync(new StartOptions(_temporary.Path), stop.Token);

        string started = await TechnicalLogFile.WaitForAsync(_temporary.Path, "NodeStarted", TestEnd);
        await stop.CancelAsync();
        int exitCode = await run;

        string log = TechnicalLogFile.Read(_temporary.Path);
        Assert.Equal(ExitCode.Success, exitCode);
        Assert.Contains("INFO NodeStarting Starting version 0.1.0", started, StringComparison.Ordinal);
        Assert.Contains(
            "INFO DatabaseOpened Database is open at schema version 20.",
            started,
            StringComparison.Ordinal);
        Assert.EndsWith("INFO NodeStopped Stopped.", log.TrimEnd(), StringComparison.Ordinal);
        Assert.True(File.Exists(DatabaseFile));
        Assert.False(File.Exists(DatabaseFile + "-wal"), "A clean stop leaves only the database file.");
    }

    [Theory]
    [InlineData("""{ "keepLogDays": 0 }""")]
    [InlineData("""{ "port": 70000 }""")]
    [InlineData("""{ "keepLogDay": 14 }""")]
    [InlineData("""{ "vpnNetworks": ["my VPN"] }""")]
    [InlineData("""{ "vpnNetworks": null }""")]
    [InlineData("not json")]
    public async Task Run_WithUnusableSettings_NeedsAttention(string settings)
    {
        await File.WriteAllTextAsync(_temporary.File("settings.json"), settings, TestEnd);

        int exitCode = await RunUntilItEndsAsync(_temporary.Path);

        Assert.Equal(ExitCode.NeedsAttention, exitCode);
    }

    [Fact]
    public async Task Run_WhenThePortIsTaken_EndsWithFailureAndLogsIt()
    {
        int port = TestSettings.WriteWithFreePort(_temporary);
        using var other = new TcpListener(IPAddress.Any, port);
        other.Start();

        int exitCode = await RunUntilItEndsAsync(_temporary.Path);

        string log = TechnicalLogFile.Read(_temporary.Path);
        Assert.Equal(ExitCode.Failure, exitCode);
        Assert.Contains($"ERROR PortUnavailable Port {port} cannot be used.", log, StringComparison.Ordinal);
        Assert.False(File.Exists(DatabaseFile), "The database of a running Node must not be touched.");
    }

    [Fact]
    public async Task Run_WhereAFileIsInTheWayOfTheDataFolder_EndsWithFailure()
    {
        string path = _temporary.File("data");
        await File.WriteAllTextAsync(path, "", TestEnd);

        int exitCode = await RunUntilItEndsAsync(path);

        Assert.Equal(ExitCode.Failure, exitCode);
    }

    [Fact]
    public async Task Run_WithADatabaseOfANewerVersion_NeedsAttentionAndKeepsTheFile()
    {
        IReadOnlyList<SchemaChange> known = SchemaChanges.FromAssembly(typeof(NodeHost).Assembly);
        var fromTheFuture =
            new SchemaChange(known.Count + 1, "from_the_future", "CREATE TABLE future (id INTEGER) STRICT");
        SchemaChange[] newer = [.. known, fromTheFuture];
        Assert.True(Database.TryOpen(DatabaseFile, newer, TimeProvider.System, out Database? database));
        await database.DisposeAsync();
        byte[] before = await File.ReadAllBytesAsync(DatabaseFile, TestEnd);

        int exitCode = await RunUntilItEndsAsync(_temporary.Path);

        Assert.Equal(ExitCode.NeedsAttention, exitCode);
        Assert.Equal(before, await File.ReadAllBytesAsync(DatabaseFile, TestEnd));
    }

    [Fact]
    public async Task Run_WithADamagedDatabase_NeedsAttention()
    {
        await File.WriteAllTextAsync(DatabaseFile, new string('x', 5_000), TestEnd);

        int exitCode = await RunUntilItEndsAsync(_temporary.Path);

        Assert.Equal(ExitCode.NeedsAttention, exitCode);
    }

    [Fact]
    public async Task Run_WithKeysButWithoutTheirDatabase_NeedsAttention()
    {
        TestSettings.WriteWithFreePort(_temporary);
        await File.WriteAllTextAsync(_temporary.File("node.key"), "the key of an earlier Node", TestEnd);

        int exitCode = await RunUntilItEndsAsync(_temporary.Path);

        Assert.Equal(ExitCode.NeedsAttention, exitCode);
    }

    /// <summary>
    /// Runs a Node that is expected to end by itself. If it starts after all, the time limit stops it, so the
    /// test fails instead of running forever.
    /// </summary>
    private static async Task<int> RunUntilItEndsAsync(string dataFolder)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestEnd);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        return await NodeHost.RunAsync(new StartOptions(dataFolder), timeout.Token);
    }
}
