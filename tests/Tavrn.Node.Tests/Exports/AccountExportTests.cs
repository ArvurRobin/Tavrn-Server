using System.IO.Compression;
using System.Text.Json.Nodes;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Exports;
using Tavrn.Node.Profiles;
using Tavrn.Node.Tests.Accounts;
using Tavrn.Node.Tests.Chat;
using Tavrn.Node.Tests.Files;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Exports;

public sealed class AccountExportTests : IAsyncLifetime
{
    private readonly TestChat _test = new();
    private ExportArchive _archive = null!;
    private AccountExport _export = null!;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestAccounts Accounts => _test.Servers.Accounts;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        _archive = new ExportArchive(Accounts.Database, Accounts.Files, Accounts.Clock);
        _export = new AccountExport(_archive, new ExportSlots());
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Export_ContainsEverythingOfTheAccountInReadableForm()
    {
        ulong first = await _test.SendAsync(_test.Anna, "Grüße 👋");
        ulong others = await _test.SendAsync(_test.Ben, "Ben's words");
        await _test.ReactAsync(_test.Anna, others, "👍");
        await _test.SendAsync(_test.Anna, "Pizza?", poll: new NewPoll { Options = { "Yes", "No" } });
        var report = new ReportRequest { MessageId = others, Reason = "Too short" };
        await _test.Servers.SucceedAsync(_test.Anna, new Request { Report = report });

        (string text, JsonNode export) = await ExportAsync(_test.Anna);

        Assert.Equal("Anna", (string)export["account"]![0]!["username"]!);
        Assert.Equal("Tavern", (string)export["servers"]![0]!["name"]!);
        Assert.Equal("User", (string)export["servers"]![0]!["role"]!);
        JsonArray messages = export["messages"]!.AsArray();
        Assert.Equal(["Grüße 👋", "Pizza?"], messages.Select(message => (string)message!["text"]!));
        Assert.Equal(first, (ulong)messages[0]!["messageId"]!);
        Assert.Equal("general", (string)messages[0]!["channel"]!);
        Assert.Equal("Yes\nNo", (string)messages[1]!["pollOptions"]!);
        Assert.Equal("👍", (string)export["reactions"]![0]!["emojis"]!);
        Assert.Equal("Too short", (string)export["openReports"]![0]!["reason"]!);

        // The data of someone else, and secrets that only the Node needs.
        Assert.DoesNotContain("Ben", text, StringComparison.Ordinal);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Export_ContainsTheOwnFilesAndItems()
    {
        var files = new TestFiles(_test);
        files.Attach();
        ulong sent = await files.UploadAsync(_test.Anna, [1, 2, 3], "sent.txt");
        await files.SendAsync(_test.Anna, sent);
        ulong waiting = await files.UploadAsync(_test.Anna, [4], "waiting");
        await files.StartAsync(_test.Anna, size: 10, "unfinished.txt");
        await files.SendAsync(_test.Ben, await files.UploadAsync(_test.Ben, [5], "others.txt"));
        ulong sticker = await files.AddItemAsync(_test.Owner, ItemKind.Sticker, "wave", Pictures.Png());

        using var annas = new ZipArchive(await WriteAsync(_test.Anna));
        using var owners = new ZipArchive(await WriteAsync(_test.Owner));

        Assert.Equal(
            ["data.json", .. new[] { $"files/{sent}.txt", $"files/{waiting}" }.Order()],
            annas.Entries.Select(entry => entry.FullName).Order());
        (string text, JsonNode export) = await ExportAsync(_test.Anna);
        Assert.Equal("sent.txt", (string)Assert.Single(export["attachments"]!.AsArray())!["name"]!);
        Assert.Equal(2, export["waitingUploads"]!.AsArray().Count);
        Assert.DoesNotContain("others.txt", text, StringComparison.Ordinal);
        Assert.NotNull(owners.GetEntry($"files/{sticker}.png"));
    }

    [Fact]
    public async Task Export_ContainsTheProfileAndThePersonalLists()
    {
        var files = new TestFiles(_test);
        files.Attach();
        var pictures = new ProfilePictures(
            Accounts.Database,
            Accounts.Files,
            files.Running,
            new MessageLimits(Accounts.Clock));
        await pictures.SetAsync(_test.Anna, new MemoryStream(Pictures.Png()), TestEnd);
        ulong others = await _test.SendAsync(_test.Ben, "Ben's words");
        DateTimeOffset time = Accounts.Clock.Now.AddHours(1);
        Request[] requests =
        [
            new() { ChangeAbout = new ChangeAboutRequest { About = "I like pizza." } },
            new() { SaveMessage = new SaveMessageRequest { MessageId = others, IsSaved = true } },
            new()
            {
                SetNotifications = new SetNotificationsRequest
                {
                    Setting = new NotificationSetting { ChannelId = _test.Channel, Level = NotificationLevel.Mentions },
                },
            },
            new()
            {
                ScheduleMessage = new ScheduleMessageRequest
                {
                    Message = new SendMessageRequest { ChannelId = _test.Channel, Text = "See you" },
                    SendAtMs = (ulong)time.ToUnixTimeMilliseconds(),
                },
            },
        ];
        foreach (Request request in requests)
        {
            await _test.Servers.SucceedAsync(_test.Anna, request);
        }

        (string text, JsonNode export) = await ExportAsync(_test.Anna);

        Assert.Equal("I like pizza.", (string)export["account"]![0]!["about"]!);
        Assert.Equal(others, (ulong)Assert.Single(export["savedMessages"]!.AsArray())!["messageId"]!);
        JsonNode setting = Assert.Single(export["notifications"]!.AsArray())!;
        Assert.Equal(("general", "Mentions"), ((string)setting["channel"]!, (string)setting["level"]!));
        Assert.Equal("See you", (string)Assert.Single(export["scheduledMessages"]!.AsArray())!["text"]!);
        Assert.DoesNotContain("Ben", text, StringComparison.Ordinal);
        using var archive = new ZipArchive(await WriteAsync(_test.Anna));
        Assert.Single(archive.Entries, entry => entry.FullName.EndsWith(".png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LargeExport_ContainsEveryMessageOnce()
    {
        await Accounts.RunAsync(
            $"""
            WITH RECURSIVE numbers (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 1000)
            INSERT INTO messages (server_number, channel_id, thread_id, author_id, sent_at, text)
            SELECT server_number, channel_id, 0, {_test.Anna.Value}, n, 'Text ' || n
            FROM numbers, channels WHERE channel_id = {_test.Channel}
            """,
            TestEnd);

        (_, JsonNode export) = await ExportAsync(_test.Anna);

        IEnumerable<string> texts = export["messages"]!.AsArray().Select(message => (string)message!["text"]!);
        Assert.Equal(Enumerable.Range(1, 1000).Select(number => $"Text {number}"), texts);
    }

    [Fact]
    public async Task Export_RunsOncePerAccountAndTwiceInTotal()
    {
        var end = new TaskCompletionSource();
        Task<bool> first = _export.TryRunAsync(_test.Anna, () => end.Task);

        Assert.False(await RunShortAsync(_test.Anna));
        Assert.True(await RunShortAsync(_test.Ben));
        Task<bool> second = _export.TryRunAsync(_test.Ben, () => end.Task);
        Assert.False(await RunShortAsync(_test.Owner));

        end.SetResult();
        Assert.True(await first);
        Assert.True(await second);
        Assert.True(await RunShortAsync(_test.Anna));
    }

    private Task<bool> RunShortAsync(AccountId account)
    {
        return _export.TryRunAsync(account, () => Task.CompletedTask);
    }

    private async Task<MemoryStream> WriteAsync(AccountId account)
    {
        var file = new MemoryStream();
        await _archive.WriteAsync(file, AccountExport.Describe(account), TestEnd);
        return file;
    }

    private async Task<(string Text, JsonNode Export)> ExportAsync(AccountId account)
    {
        using var archive = new ZipArchive(await WriteAsync(account));
        using var reader = new StreamReader(archive.GetEntry("data.json")!.Open());
        string text = await reader.ReadToEndAsync(TestEnd);
        return (text, JsonNode.Parse(text)!);
    }
}
