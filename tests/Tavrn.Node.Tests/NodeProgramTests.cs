using System.Net.Sockets;
using System.Text;
using Tavrn.Testing;
using Xunit;

namespace Tavrn.Node.Tests;

/// <summary>Tests the whole program from the outside: starting, stopping and being ended by force.</summary>
public sealed class NodeProgramTests : IDisposable
{
    private readonly TemporaryFolder _temporary = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _temporary.Dispose();
    }

    [Fact]
    public async Task Start_WithSenselessArguments_ExplainsTheUsageAndFails()
    {
        using NodeProgram node = NodeProgram.StartWithArguments(_temporary.Path, ["--nonsense"]);

        string errors = await node.ReadErrorOutputAsync(TestEnd);
        int exitCode = await node.WaitForExitAsync(TestEnd);

        Assert.Equal(ExitCode.NeedsAttention, exitCode);
        Assert.Contains("Usage:", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskedToStop_SavesEverythingAndEndsWithSuccess()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no stop signal that a test can send. Stopping the service is tested by hand.");
        }

        TestSettings.WriteWithFreePort(_temporary);
        using NodeProgram node = NodeProgram.Start(_temporary.Path);
        await node.WaitForLogAsync("NodeStarted", TestEnd);

        node.AskToStop();
        int exitCode = await node.WaitForExitAsync(TestEnd);

        Assert.Equal(ExitCode.Success, exitCode);
        Assert.EndsWith("INFO NodeStopped Stopped.", node.ReadLog().TrimEnd(), StringComparison.Ordinal);
        Assert.False(File.Exists(_temporary.File("tavrn.db-wal")), "A clean stop leaves only the database file.");
    }

    [Fact]
    public async Task Started_AnswersTheHealthCheckAndDeliversTheStartPage()
    {
        int port = TestSettings.WriteWithFreePort(_temporary);
        using NodeProgram node = NodeProgram.Start(_temporary.Path);
        await node.WaitForLogAsync("NodeStarted", TestEnd);

        // Without this, a proxy set on the machine would be asked for the local address.
        using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var address = new Uri($"http://127.0.0.1:{port}/");
        string health = await browser.GetStringAsync(new Uri(address, "health"), TestEnd);
        string page = await browser.GetStringAsync(address, TestEnd);

        Assert.Equal("Healthy", health);
        Assert.Contains("Tavrn Node</title>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Started_ShowsTheSetupCodeInConsoleAndFileButNotInTheLog()
    {
        TestSettings.WriteWithFreePort(_temporary);
        using NodeProgram node = NodeProgram.Start(_temporary.Path);
        string log = await node.WaitForLogAsync("NodeStarted", TestEnd);

        string code = (await File.ReadAllTextAsync(_temporary.File("setup-code.txt"), TestEnd)).Trim();
        await node.WaitForOutputAsync($"enter the setup code {code}", TestEnd);

        Assert.Matches("^(.{4}-){3}.{4}$", code);
        Assert.DoesNotContain(code, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndedByForce_StartsAgainWithItsData()
    {
        TestSettings.WriteWithFreePort(_temporary);
        using (NodeProgram first = NodeProgram.Start(_temporary.Path))
        {
            await first.WaitForLogAsync("NodeStarted", TestEnd);
            first.Kill();
            await first.WaitForExitAsync(TestEnd);
        }

        using NodeProgram second = NodeProgram.Start(_temporary.Path);
        string log = await second.WaitForLogAsync("INFO NodeStarted", TestEnd, times: 2);

        Assert.Equal(2, log.Split("DatabaseOpened Database is open at schema version 20.").Length - 1);
    }

    [Fact]
    public async Task AsLinuxService_TellsTheSystemWhenItIsReadyAndWhenItStops()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("systemd exists only on Linux.");
        }

        // systemd gives a service the address of a socket and waits there for its messages. The test plays systemd.
        string socketPath = _temporary.File("notify.socket");
        using var systemd = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        systemd.Bind(new UnixDomainSocketEndPoint(socketPath));
        var environment = new Dictionary<string, string> { ["NOTIFY_SOCKET"] = socketPath };

        TestSettings.WriteWithFreePort(_temporary);
        using NodeProgram node = NodeProgram.Start(_temporary.Path, environment);
        string ready = await ReceiveAsync(systemd);
        node.AskToStop();
        string stopping = await ReceiveAsync(systemd);
        int exitCode = await node.WaitForExitAsync(TestEnd);

        Assert.Contains("READY=1", ready, StringComparison.Ordinal);
        Assert.Contains("STOPPING=1", stopping, StringComparison.Ordinal);
        Assert.Equal(ExitCode.Success, exitCode);
    }

    private static async Task<string> ReceiveAsync(Socket socket)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestEnd);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        byte[] buffer = new byte[256];
        int length = await socket.ReceiveAsync(buffer, timeout.Token);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }
}
