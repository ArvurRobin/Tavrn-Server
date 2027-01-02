using Tavrn.Node.Accounts;
using Tavrn.Node.Backups;
using Tavrn.Node.Chat;
using Tavrn.Node.Files;
using Tavrn.Node.Profiles;
using Tavrn.Node.Tests.Backups;
using Tavrn.Node.Tests.Files;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Restore;

/// <summary>Uploaded files come back together with the database.</summary>
public sealed class RestoredContentsTests : IAsyncLifetime
{
    private readonly TestBackups _test = new();
    private readonly RestoreCommand _other = new();
    private readonly TestFiles _files;

    public RestoredContentsTests()
    {
        _files = new TestFiles(_test.Chat);
    }

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private AccountId Anna => _test.Chat.Anna;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        _files.Attach();
    }

    public async ValueTask DisposeAsync()
    {
        _files.Cleaner.Dispose();
        _other.Dispose();
        await _test.DisposeAsync();
    }

    [Fact]
    public async Task Restore_OnAnotherMachine_BringsTheFilesBack()
    {
        await _files.SendAsync(Anna, await _files.UploadAsync(Anna, "first"u8.ToArray()));
        string older = await _test.CreateAsync();

        // Otherwise only the newer one would be kept.
        _test.Accounts.Clock.Now += TimeSpan.FromDays(1);
        await _files.SendAsync(Anna, await _files.UploadAsync(Anna, "second"u8.ToArray()));
        string newer = await _test.CreateAsync();

        (int exitCode, string output, _) = await RestoreAsync(newer);

        Assert.Equal(ExitCode.Success, exitCode);
        Assert.DoesNotContain("missing", output, StringComparison.Ordinal);
        Assert.Equal(["first", "second"], ReadFiles(_other.Folder));

        // The second file belongs to the data that is replaced now.
        (exitCode, output, string errors) = await RestoreAsync(older);
        Assert.Equal((ExitCode.Success, ""), (exitCode, errors));
        Assert.Equal(["first"], ReadFiles(_other.Folder));
        string replaced = Assert.Single(Directory.GetDirectories(_other.Folder, "replaced-*"));
        Assert.Equal(["second"], ReadFiles(replaced));
        Assert.Contains(replaced, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_RepairsADamagedFile()
    {
        await _files.UploadAsync(Anna, "right"u8.ToArray());
        string backup = await _test.CreateAsync();
        await RestoreAsync(backup);
        string path = Assert.Single(new ContentFolder(_other.Folder).ListContents()).Path;
        await File.WriteAllTextAsync(path, "wrong", TestEnd);

        await RestoreAsync(backup);

        Assert.Equal(["right"], ReadFiles(_other.Folder));
    }

    [Fact]
    public async Task Restore_WithoutTheFolderOfTheFiles_SaysWhatIsMissing()
    {
        await _files.UploadAsync(Anna, [1]);
        string backup = await _test.CreateAsync();
        Directory.Delete(Path.Combine(_test.Folder, BackupMaker.Program + "-files"), recursive: true);

        (int exitCode, string output, _) = await RestoreAsync(backup);

        Assert.Equal(ExitCode.Success, exitCode);
        Assert.Contains("1 uploaded files are missing", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_RemovesStickersAgainThatWereDeletedSince()
    {
        ulong kept = await _files.AddItemAsync(_test.Chat.Owner, ItemKind.Sticker, "kept", Pictures.Png(200, 200));
        ulong gone = await _files.AddItemAsync(_test.Chat.Owner, ItemKind.Sticker, "gone", Pictures.Png());
        string backup = await _test.CreateAsync();
        var remove = new RemoveItemRequest { ItemId = gone };
        await _test.Chat.Servers.SucceedAsync(_test.Chat.Owner, new Request { RemoveItem = remove });
        await _test.Backups.SaveDeletionsAsync(TestEnd);

        await RestoreAsync(backup);

        Assert.Equal((long)kept, _other.Read("SELECT group_concat(item_id) + 0 FROM repository_items"));
    }

    [Fact]
    public async Task Restore_RemovesPostsAndThumbnailsAgainThatWereDeletedSince()
    {
        (ulong forum, ulong[] tags) = await _test.Chat.Servers.CreateForumAsync("questions", ["Solved"]);
        ulong kept = await _files.AddThumbnailAsync(forum, Pictures.Png(last: 1));
        await _files.AddThumbnailAsync(_test.Chat.Channel, Pictures.Png(last: 2));
        ulong gone = await PostAsync(forum, tags);
        ulong stays = await PostAsync(forum, tags);
        string backup = await _test.CreateAsync();
        var delete = new DeleteThreadRequest { ThreadId = gone };
        await _test.Chat.Servers.SucceedAsync(Anna, new Request { DeleteThread = delete });
        var remove = new SetChannelThumbnailRequest { ChannelId = _test.Chat.Channel };
        await _test.Chat.Servers.SucceedAsync(_test.Chat.Owner, new Request { SetChannelThumbnail = remove });
        await _test.Backups.SaveDeletionsAsync(TestEnd);

        await RestoreAsync(backup);

        Assert.Equal((long)kept, _other.Read("SELECT group_concat(thumbnail_id) + 0 FROM channel_thumbnails"));
        Assert.Equal((long)stays, _other.Read("SELECT group_concat(thread_id) + 0 FROM threads"));
        Assert.Equal((long)stays, _other.Read("SELECT group_concat(thread_id) + 0 FROM post_tags"));
    }

    [Fact]
    public async Task Restore_BringsNoOldPicturesBackAndSendsNothingByItself()
    {
        using var pictures = new MemoryStream(Pictures.Png(last: 1));
        var profiles = new ProfilePictures(
            _test.Accounts.Database,
            _test.Accounts.Files,
            _files.Running,
            new MessageLimits(_test.Accounts.Clock));
        await profiles.SetAsync(Anna, pictures, TestEnd);
        await _files.SetIconAsync(Pictures.Png(last: 2));
        var later = new ScheduleMessageRequest
        {
            Message = new SendMessageRequest { ChannelId = _test.Chat.Channel, Text = "later" },
            SendAtMs = (ulong)_test.Accounts.Clock.Now.AddHours(1).ToUnixTimeMilliseconds(),
        };
        await _test.Chat.Servers.SucceedAsync(Anna, new Request { ScheduleMessage = later });
        string backup = await _test.CreateAsync();
        await profiles.RemoveAsync(Anna, TestEnd);
        await _test.Chat.Servers.SucceedAsync(
            _test.Chat.Owner,
            new Request { SetServerIcon = new SetServerIconRequest() });
        await _test.Backups.SaveDeletionsAsync(TestEnd);

        await RestoreAsync(backup);

        Assert.Equal(0L, _other.Read("SELECT COUNT(*) FROM profile_pictures"));
        Assert.Equal(0L, _other.Read("SELECT COUNT(*) FROM server_icons"));
        Assert.Equal(1L, _other.Read("SELECT SUM(is_held) FROM scheduled_messages"));
    }

    private async Task<ulong> PostAsync(ulong forum, ulong[] tags)
    {
        var post = new CreatePostRequest { ChannelId = forum, Title = "Sound", Text = "Help", TagIds = { tags } };
        ulong id = (await _test.Chat.Servers.SucceedAsync(Anna, new Request { CreatePost = post })).CreatedId;
        _test.Accounts.Clock.Now += TimeSpan.FromSeconds(2);
        return id;
    }

    private Task<(int ExitCode, string Output, string Errors)> RestoreAsync(string backup)
    {
        return _other.RunAsync(
            TestBackups.RecoveryPassword,
            "restore",
            backup,
            "--recovery-file",
            _test.SaveRecoveryFile());
    }

    private static string[] ReadFiles(string folder)
    {
        return
        [
            .. new ContentFolder(folder).ListContents().Select(content => File.ReadAllText(content.Path)).Order(),
        ];
    }
}
