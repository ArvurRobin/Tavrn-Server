using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Tavrn.Node.Accounts;
using Tavrn.Node.Exports;
using Tavrn.Node.Servers;
using Tavrn.Node.Tests.Accounts;
using Tavrn.Node.Tests.Files;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Exports;

public sealed class ServerExportTests : IAsyncLifetime
{
    private static readonly string[] s_hidden = ["Anna", "Ben", "example.org", "elsewhere", "Inn", "not sent"];

    private readonly TestFiles _test = new();
    private ExportArchive _archive = null!;
    private ServerExport _export = null!;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestAccounts Accounts => _test.Accounts;

    private AccountId Anna => _test.Chat.Anna;

    private AccountId Owner => _test.Chat.Owner;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        _archive = new ExportArchive(Accounts.Database, Accounts.Files, Accounts.Clock);
        _export = new ServerExport(
            _test.Chat.Servers.Requests,
            Accounts.SecondFactor,
            _archive,
            new ExportSlots(),
            Accounts.Clock);
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Export_ContainsTheServerWithItsFiles()
    {
        byte[] picture = Pictures.Png(320, 240);
        ulong file = await _test.UploadAsync(Anna, picture, "My photo.PNG");
        ulong withFile = await _test.SendAsync(Anna, file);
        ulong sticker = await _test.AddItemAsync(Owner, ItemKind.Sticker, "wave", Pictures.Png(200, 200));
        ulong message = await _test.Chat.SendAsync(Anna, "Grüße");
        await _test.Chat.ReactAsync(_test.Chat.Ben, message, "👍");
        ulong thread = await _test.Chat.CreatePostFromAsync(Anna, message, "Details");
        await _test.Chat.SendAsync(Anna, "Inside", _test.Chat.Forum, thread);
        await _test.Chat.SendAsync(Anna, "Pizza?", poll: new NewPoll { Options = { "Yes", "No" } });

        (JsonNode data, Dictionary<string, byte[]> files) = await ExportAsync();

        Assert.Equal("Tavern", (string)data["server"]![0]!["name"]!);
        Assert.Contains(data["channels"]!.AsArray(), channel => (string)channel!["name"]! == "general");
        Assert.Contains(data["roles"]!.AsArray(), role => (string)role!["name"]! == "Admin");
        Assert.Contains(data["rolePermissions"]!.AsArray(), rule => (string)rule!["permission"]! == "Files");
        Assert.Equal("Details", (string)data["threads"]![0]!["name"]!);
        Assert.Equal(message, (ulong)data["threads"]![0]!["createdFromMessageId"]!);
        Assert.Equal(
            [null, "Grüße", null, "Inside", "Pizza?"],
            data["messages"]!.AsArray().Select(one => (string?)one!["text"]));
        Assert.Equal("Anna", (string)data["messages"]![0]!["author"]!);
        Assert.Equal(thread.ToString(CultureInfo.InvariantCulture), (string)data["messages"]![2]!["threadId"]!);
        Assert.Equal("👍 1", (string)data["reactions"]![0]!["reactions"]!);
        Assert.Equal("Yes 0\nNo 0", (string)data["polls"]![0]!["optionsWithVotes"]!);
        Assert.Equal(withFile, (ulong)data["attachments"]![0]!["messageId"]!);
        Assert.Equal("My photo.PNG", (string)data["attachments"]![0]!["name"]!);
        Assert.Equal(("Sticker", "wave"), Describe(data["items"]![0]!));
        Assert.Equal(picture, files[$"files/{file}.PNG"]);
        Assert.Equal(Pictures.Png(200, 200), files[$"files/{sticker}.png"]);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task Export_ContainsForumsAndThumbnails()
    {
        (ulong forum, ulong[] tags) = await _test.Chat.Servers.CreateForumAsync("questions", ["Solved", "Linux"]);
        byte[] picture = Pictures.Png(64, 64);
        ulong thumbnail = await _test.AddThumbnailAsync(forum, picture);
        var post = new CreatePostRequest { ChannelId = forum, Title = "Sound", Text = "Help", TagIds = { tags } };
        ulong thread = (await _test.Chat.Servers.SucceedAsync(Anna, new Request { CreatePost = post })).CreatedId;

        (JsonNode data, Dictionary<string, byte[]> files) = await ExportAsync();

        JsonNode channel = data["channels"]!.AsArray().Single(one => (string)one!["name"]! == "questions")!;
        Assert.Equal("Forum", (string)channel["kind"]!);
        Assert.Equal(Write(thumbnail), (string)channel["thumbnailId"]!);
        Assert.Equal(["Solved", "Linux"], data["forumTags"]!.AsArray().Select(tag => (string)tag!["name"]!));
        JsonNode saved = Assert.Single(data["threads"]!.AsArray())!;
        Assert.Equal((Write(thread), "Sound"), ((string)saved["threadId"]!, (string)saved["name"]!));
        Assert.Equal(tags.Select(Write).Order(), ((string)saved["tagIds"]!).Split(' ').Order());
        Assert.Equal(picture, files[$"files/{thumbnail}.png"]);
    }

    [Fact]
    public async Task Export_ContainsTheIconAndTheRulesOfCategories()
    {
        await _test.SetIconAsync(Pictures.Png());
        ulong role = await _test.Chat.Servers.FindRoleAsync(RoleKind.User);
        var rule = new ChannelRule { RoleId = role, Levels = { TestServers.Level(Permission.Messages, level: 1) } };
        var create = new CreateCategoryRequest { Name = "News", Rules = { rule } };
        await _test.Chat.Servers.SucceedAsync(Owner, new Request { CreateCategory = create });

        (JsonNode data, Dictionary<string, byte[]> files) = await ExportAsync();

        Assert.Equal(Pictures.Png(), files[$"files/{(string)data["server"]![0]!["iconId"]!}.png"]);
        JsonNode saved = Assert.Single(data["categoryPermissions"]!.AsArray())!;
        Assert.Equal(Write(role), (string)saved["roleId"]!);
    }

    [Fact]
    public async Task Export_LeavesOutOtherServersDeletedThingsAndTheMembers()
    {
        ulong deleted = await _test.SendAsync(Anna, await _test.UploadAsync(Anna, [1]));
        await _test.Chat.DeleteAsync(Anna, deleted);
        ulong channel = await _test.Chat.Servers.CreateChannelAsync("old");
        await _test.Chat.SendAsync(Owner, "in a deleted channel", channel);
        var delete = new DeleteChannelRequest { ChannelId = channel };
        await _test.Chat.Servers.SucceedAsync(Owner, new Request { DeleteChannel = delete });
        ByteString inn = await _test.Chat.Servers.CreateServerAsync(Owner, "Inn");
        await _test.AddItemAsync(Owner, ItemKind.Sticker, "elsewhere", Pictures.Png(), inn);
        await _test.UploadAsync(Anna, [2], "not sent");
        await Accounts.RunAsync("UPDATE accounts SET email = 'anna@example.org' WHERE username = 'Anna'", TestEnd);
        await _test.Chat.SendAsync(Owner, "The only message");

        (JsonNode data, Dictionary<string, byte[]> files) = await ExportAsync();

        Assert.Equal("The only message", (string)Assert.Single(data["messages"]!.AsArray())!["text"]!);
        Assert.Empty(files);
        string text = data.ToJsonString();
        foreach (string hidden in s_hidden)
        {
            Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Allow_NeedsAnAdminAndAFreshCodeAndIsLogged()
    {
        string code = Accounts.ShowNextCode();

        Assert.Equal(ErrorCode.NotAllowed, await FailAsync(Anna, code));
        AccountId stranger = await Accounts.SignUpAsync("Stranger", TestEnd);
        Assert.Equal(ErrorCode.NotFound, await FailAsync(stranger, code));
        Assert.Equal(ErrorCode.WrongCode, await FailAsync(Owner, "000000"));
        Assert.DoesNotContain(
            await _test.Chat.Servers.ReadLogAsync(),
            entry => entry.Action == LoggedAction.ServerExported);

        await _export.AllowAsync(Owner, _test.IdOf(), code, TestEnd);

        LogEntry entry = (await _test.Chat.Servers.ReadLogAsync())[0];
        Assert.Equal((LoggedAction.ServerExported, (ulong)Owner.Value), (entry.Action, entry.ActorId));
        Assert.Equal(ErrorCode.WrongCode, await FailAsync(Owner, code));
    }

    [Fact]
    public async Task Export_ToSomeoneTooSlow_EndsWithoutLookingComplete()
    {
        await _test.Chat.SendAsync(Anna, "Hello");
        using var target = new StuckStream();
        var archive = new ExportArchive(
            Accounts.Database,
            Accounts.Files,
            Accounts.Clock,
            patience: TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => archive.WriteAsync(target, ServerExport.Describe(new ServerNumber(1)), TestEnd));
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(target.ToArray())));
    }

    private static string Write(ulong id)
    {
        return id.ToString(CultureInfo.InvariantCulture);
    }

    private static (string Kind, string Name) Describe(JsonNode item)
    {
        return ((string)item["kind"]!, (string)item["name"]!);
    }

    private async Task<(JsonNode Data, Dictionary<string, byte[]> Files)> ExportAsync()
    {
        using var file = new MemoryStream();
        await _archive.WriteAsync(file, ServerExport.Describe(new ServerNumber(1)), TestEnd);
        return Read(file);
    }

    private static (JsonNode Data, Dictionary<string, byte[]> Files) Read(MemoryStream file)
    {
        using var archive = new ZipArchive(file);
        var files = new Dictionary<string, byte[]>();
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream content = entry.Open();
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            files.Add(entry.FullName, copy.ToArray());
        }

        files.Remove("data.json", out byte[]? data);
        return (JsonNode.Parse(data)!, files);
    }

    private async Task<ErrorCode> FailAsync(AccountId account, string code)
    {
        RefusedException refusal = await Assert.ThrowsAsync<RefusedException>(
            () => _export.AllowAsync(account, _test.IdOf(), code, TestEnd));
        return refusal.Error;
    }
}
