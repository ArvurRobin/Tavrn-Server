using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Tavrn.Node.Tests.Files;
using Tavrn.Testing;
using Xunit;

namespace Tavrn.Node.Tests.TestClient;

/// <summary>Uses the finished test client with the finished Node, the way a person would.</summary>
public sealed class TestClientTests : IAsyncLifetime
{
    private readonly RunningNode _node = new();
    private readonly TemporaryFolder _temporary = new();
    private string[] _backupCodes = [];

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _node.StartAsync(TestEnd);
        _backupCodes = await _node.SetUpAsync(TestEnd);
    }

    public ValueTask DisposeAsync()
    {
        _node.Dispose();
        _temporary.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Person_LogsInChangesTheNameLosesTheConnectionAndLogsOut()
    {
        using (ConsoleProgram first = Start())
        {
            await first.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
            await first.WaitForAsync("Connected to \"Robin's Node\" as Robin (Node Admin).");
            await first.TypeAsync($"name Robin2 {_backupCodes[1]}");
            await first.WaitForAsync("The account is now Robin2 (Node Admin).");
            await first.TypeAsync("drop");
            await first.WaitForAsync("The connection is lost.");
            await first.WaitForAsync("Missed events follow.");
            await first.TypeAsync("quit");
            Assert.Equal(0, await first.WaitForExitAsync());
        }

        // The login and the position are remembered.
        using ConsoleProgram second = Start();
        await second.WaitForAsync("as Robin2 (Node Admin). Missed events follow.");
        await second.TypeAsync("logout");
        await second.WaitForAsync("This device is logged out.");
        Assert.Equal(0, await second.WaitForExitAsync());
    }

    [Fact]
    public async Task Person_UsesTheServerFromTheSetup()
    {
        using ConsoleProgram client = Start();
        await client.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
        await client.WaitForAsync("Connected to");

        // Each command waits for the one before.
        await client.TypeAsync(
            "servers",
            "channel news",
            "role helper Messages=2 Channels=1",
            "rule news role user Messages=1",
            "show",
            "members",
            "set FileMegabytes 9",
            "settings",
            "rules Be kind.",
            "invite 1",
            "give nobody helper",
            "create Inn application",
            "use Inn",
            "apply",
            "log",
            "delete",
            "restore",
            "leave",
            "nonsense");

        await client.WaitForAsync("Tavern: Open, 1 members, joined");
        await client.WaitForAsync("Your channels on Tavern: general, news.");
        await client.WaitForAsync("  Role helper: Messages=2");
        await client.WaitForAsync("Robin: Admin");
        await client.WaitForAsync("FileMegabytes: 9 (allowed: 0 to 25)");
        await client.WaitForAsync("Invitation: ");
        await client.WaitForAsync("There is no \"nobody\".");
        await client.WaitForAsync("The Server Inn is new or has changed.");
        await client.WaitForAsync("Robin: ServerCreated  Inn");
        await client.WaitForAsync("Refused: IsOwner.");
        await client.WaitForAsync("Ends the client.");
    }

    [Fact]
    public async Task Person_SendsAndSavesFiles()
    {
        string notes = _temporary.File("notes.txt");
        string picture = _temporary.File("wave.png");
        string export = _temporary.File("export.zip");
        await File.WriteAllTextAsync(notes, "Hello", TestEnd);
        await File.WriteAllBytesAsync(picture, Pictures.Png(), TestEnd);
        using ConsoleProgram client = Start();
        await client.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
        await client.WaitForAsync("Connected to");

        await client.TypeAsync(
            "go general",
            $"send {notes} Read this",
            $"add sticker wave {picture}",
            $"add emoji wave {picture}",
            $"add sticker notes {notes}",
            "items sticker",
            "send missing",
            $"export {export} 000000",
            $"export {export} {_backupCodes[1]}");

        await client.WaitForAsync(": notes.txt (5 bytes)");
        await client.WaitForAsync("\"wave\"");
        await client.WaitForAsync("Refused: WrongFileType.");
        await client.WaitForAsync("It did not work:");
        await client.WaitForAsync("Refused: WrongCode.");
        await client.WaitForAsync($"Saved as {export}.");

        string file = Regex.Match(client.Output, @"file (\d+): notes").Groups[1].Value;
        string saved = _temporary.File("saved.txt");
        await client.TypeAsync($"save {file} {saved}");
        await client.WaitForAsync($"Saved as {saved}.");
        Assert.Equal("Hello", await File.ReadAllTextAsync(saved, TestEnd));
    }

    [Fact]
    public async Task Person_UsesAForumAndAThumbnail()
    {
        string picture = _temporary.File("forum.png");
        string saved = _temporary.File("saved.png");
        await File.WriteAllBytesAsync(picture, Pictures.Png(), TestEnd);
        using ConsoleProgram client = Start();
        await client.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
        await client.WaitForAsync("Connected to");

        await client.TypeAsync(
            "forum questions",
            "tags questions Solved Linux",
            "go questions",
            "post No sound / What can I do?",
            "posts Solved",
            "new-posts",
            $"thumbnail questions {picture}",
            "show");

        await client.WaitForAsync("Nothing.");
        await client.WaitForAsync(" \"No sound\"");
        await client.WaitForAsync(" (tags Solved ");
        string post = Regex.Match(client.Output, "Post (\\d+) ").Groups[1].Value;
        string thumbnail = Regex.Match(client.Output, @"thumbnail (\d+)\)").Groups[1].Value;
        await client.TypeAsync($"tag-post {post} Solved", "posts Solved", $"save-thumbnail {thumbnail} {saved}");
        await client.WaitForAsync(" \"No sound\" (tags ");
        await client.WaitForAsync($"Saved as {saved}.");
        Assert.Equal(Pictures.Png(), await File.ReadAllBytesAsync(saved, TestEnd));
    }

    [Fact]
    public async Task Person_ShapesTheProfileAndTheServer()
    {
        string picture = _temporary.File("picture.png");
        await File.WriteAllBytesAsync(picture, Pictures.Png(), TestEnd);
        using ConsoleProgram client = Start();
        await client.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
        await client.WaitForAsync("Connected to");

        await client.TypeAsync(
            "about I like pizza.",
            $"picture {picture}",
            "profile Robin",
            $"icon {picture}",
            "describe For everyone.",
            "rules Be kind.",
            "category staff",
            "category-rule staff role user Messages=0",
            "move general staff",
            "slow general 30",
            "role helper",
            "color helper FF8800",
            "mute general",
            "notify server mentions",
            "show");

        await client.WaitForAsync("): I like pizza.");
        await client.WaitForAsync("About: For everyone. (icon ");
        await client.WaitForAsync("(slow mode 30 s)");
        await client.WaitForAsync("(color FF8800)");
        await client.WaitForAsync("Notifications of general: Unspecified, muted");
        await client.WaitForAsync("Notifications of the Server: Mentions");

        string saved = _temporary.File("saved.png");
        string savedIcon = _temporary.File("icon.png");
        string pictureId = Regex.Match(client.Output, @"\(picture (\d+)\)").Groups[1].Value;
        string iconId = Regex.Match(client.Output, @"\(icon (\d+)\)").Groups[1].Value;
        await client.TypeAsync($"save-picture {pictureId} {saved}", $"save-icon {iconId} {savedIcon}");
        await client.WaitForAsync($"Saved as {savedIcon}.");
        await client.TypeAsync("picture", "profile Robin");
        await client.WaitForAsync("Robin: I like pizza.");
        Assert.Equal(Pictures.Png(), await File.ReadAllBytesAsync(saved, TestEnd));
        Assert.Equal(Pictures.Png(), await File.ReadAllBytesAsync(savedIcon, TestEnd));
        Assert.False(client.Output.Contains("Refused", StringComparison.Ordinal), client.Output);
    }

    [Fact]
    public async Task Person_ForwardsSavesAndSchedulesMessages()
    {
        using ConsoleProgram client = Start();
        await client.TypeAsync("yes", "Robin", RunningNode.Password, _backupCodes[0]);
        await client.WaitForAsync("Connected to");
        await client.TypeAsync("channel news", "go general", "say Pizza today", "read");
        await client.WaitForAsync("Robin: Pizza today");
        string message = Regex.Match(client.Output, @"#(\d+) .*Robin: Pizza today").Groups[1].Value;

        await client.TypeAsync(
            $"save-message {message}",
            "saved",
            $"forward {message} news",
            "mentions",
            "later 10 See you",
            "scheduled",
            "go news",
            "read",
            "find-files",
            "find-since 1 pizza");

        await client.WaitForAsync("Robin (forwarded): Pizza today");
        await client.WaitForAsync(": See you");
        await client.WaitForAsync("Nothing.");
        Assert.False(client.Output.Contains("Refused", StringComparison.Ordinal), client.Output);
    }

    [Fact]
    public async Task Person_WhoDoesNotConfirmTheKey_IsNotAskedForThePassword()
    {
        using ConsoleProgram client = Start();
        await client.TypeAsync("no");

        Assert.Equal(1, await client.WaitForExitAsync());
        Assert.DoesNotContain("Password", client.Output, StringComparison.Ordinal);
    }

    private ConsoleProgram Start()
    {
        return new ConsoleProgram([_node.Address.ToString(), _temporary.File("profile.json")]);
    }

    private sealed class ConsoleProgram : IDisposable
    {
        private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(20);

        private readonly Process _process;
        private readonly ConcurrentQueue<string> _lines = new();

        public ConsoleProgram(string[] arguments)
        {
            string name = OperatingSystem.IsWindows() ? "Tavrn.TestClient.exe" : "Tavrn.TestClient";
            _process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name), arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            _process.OutputDataReceived += (_, line) => _lines.Enqueue(line.Data ?? "");
            _process.ErrorDataReceived += (_, line) => _lines.Enqueue(line.Data ?? "");
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        public string Output => string.Join('\n', _lines);

        public async Task TypeAsync(params string[] lines)
        {
            foreach (string line in lines)
            {
                await _process.StandardInput.WriteLineAsync(line);
            }

            await _process.StandardInput.FlushAsync(TestEnd);
        }

        public async Task WaitForAsync(string text)
        {
            long startedAt = Environment.TickCount64;
            while (!Output.Contains(text, StringComparison.Ordinal))
            {
                bool isInTime = Environment.TickCount64 - startedAt < s_patience.TotalMilliseconds;
                Assert.True(isInTime, $"\"{text}\" did not appear in:\n{Output}");
                await Task.Delay(TimeSpan.FromMilliseconds(20), TestEnd);
            }
        }

        public async Task<int> WaitForExitAsync()
        {
            await _process.WaitForExitAsync(TestEnd).WaitAsync(s_patience, TestEnd);
            return _process.ExitCode;
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit();
            }

            _process.Dispose();
        }
    }
}
