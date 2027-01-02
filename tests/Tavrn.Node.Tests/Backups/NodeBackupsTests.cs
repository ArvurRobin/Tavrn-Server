using System.Text;
using Tavrn.Hosting.Backups;
using Tavrn.Node.Backups;
using Xunit;

namespace Tavrn.Node.Tests.Backups;

public sealed class NodeBackupsTests : IAsyncLifetime
{
    private readonly TestBackups _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Create_HoldsTheDatabaseAndKeysButNotTheKeyOfTheNode()
    {
        string path = await _test.CreateAsync();

        await using FileStream file = File.OpenRead(path);
        using BackupReader backup = BackupReader.TryOpen(file, [_test.Accounts.Keys.BackupKey])!;
        Assert.Equal("tavrn-node", backup.Manifest.Program);
        Assert.Equal(_test.Accounts.Keys.NodeId.Text, backup.Manifest.ProgramId);
        Assert.Equal(20, backup.Manifest.SchemaVersion);
        var names = new List<string>();
        while (backup.ReadNext() is var (name, _))
        {
            names.Add(name);
        }

        Assert.Equal(["secrets.key", "settings.json", "tavrn.db"], names);
    }

    [Fact]
    public async Task Create_LeavesNothingReadableBehind()
    {
        const string Text = "a very private sentence";
        await _test.Chat.SendAsync(_test.Chat.Anna, Text);

        string path = await _test.CreateAsync();

        string content = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path, TestEnd));
        Assert.DoesNotContain(Text, content, StringComparison.Ordinal);
        Assert.DoesNotContain("SQLite", content, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_test.Accounts.FolderPath, "backup-copy*"));
        Assert.Equal(2, Directory.GetFiles(_test.Folder).Length);
    }

    [Fact]
    public async Task Create_WhereTheFolderCannotBeUsed_RemembersTheProblemUntilItWorks()
    {
        string blocked = Path.Combine(_test.Accounts.FolderPath, "file");
        await File.WriteAllTextAsync(blocked, "", TestEnd);
        await _test.SaveSettingsAsync(BackupSettings.Default with { Folder = Path.Combine(blocked, "backups") });

        BackupProblem problem = await _test.Backups.CreateAsync(TestBackups.FullSpeed, TestEnd);

        Assert.Equal(BackupProblem.FolderUnusable, problem);
        Assert.Equal(BackupProblem.FolderUnusable, (await _test.ReadFailureAsync())!.Problem);

        await _test.SaveSettingsAsync(BackupSettings.Default);
        await _test.CreateAsync();
        Assert.Null(await _test.ReadFailureAsync());
    }

    [Fact]
    public async Task Create_WhileAnotherOneRuns_IsRefused()
    {
        // At this speed, the first one certainly still runs.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestEnd);
        Task<BackupProblem> first = _test.Backups.CreateAsync(share: 0.000_1, stop.Token);

        Assert.True(_test.Backups.IsRunning);
        Assert.Equal(BackupProblem.AlreadyRunning, await _test.Backups.CreateAsync(TestBackups.FullSpeed, TestEnd));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(_test.Backups.IsRunning);
        Assert.Empty(_test.List());
        Assert.Empty(Directory.GetFiles(_test.Accounts.FolderPath, "backup-copy*"));
    }

    [Fact]
    public async Task Create_KeepsOldBackupsAsChosenAndForgetsDeletionsThatNoneNeeds()
    {
        // The database notes the real time of a deletion, so the clock of the test begins there too.
        _test.Accounts.Clock.Now = TimeProvider.System.GetUtcNow();
        await _test.SaveSettingsAsync(BackupSettings.Default with { Days = 2, Weeks = 0 });
        ulong message = await _test.Chat.SendAsync(_test.Chat.Anna, "gone");
        await _test.CreateAsync();
        await _test.Chat.DeleteAsync(_test.Chat.Anna, message);

        for (int day = 0; day < 5; day++)
        {
            Assert.Single(await _test.ListDeletionsAsync());
            _test.Accounts.Clock.Now += TimeSpan.FromDays(1);
            await _test.CreateAsync();
        }

        for (int day = 0; day < 5; day++)
        {
            _test.Accounts.Clock.Now += TimeSpan.FromDays(1);
            await _test.CreateAsync();
        }

        Assert.InRange(_test.List().Count, 2, 3);
        Assert.Empty(await _test.ListDeletionsAsync());
        Assert.Empty(ReadDeletionFile()!);
    }

    [Fact]
    public async Task SaveDeletions_WritesTheListNextToTheBackupsWhenItHasChanged()
    {
        await _test.Backups.SaveDeletionsAsync(TestEnd);
        Assert.False(Directory.Exists(_test.Folder), "Without a backup, nobody needs the list.");

        await _test.CreateAsync();
        Assert.Empty(ReadDeletionFile()!);
        ulong message = await _test.Chat.SendAsync(_test.Chat.Anna, "gone");
        await _test.Chat.DeleteAsync(_test.Chat.Anna, message);
        await _test.Backups.SaveDeletionsAsync(TestEnd);
        Assert.Equal((long)message, Assert.Single(ReadDeletionFile()!).Item);

        string path = Path.Combine(_test.Folder, DeletionFile.Name);
        File.Delete(path);
        await _test.Backups.SaveDeletionsAsync(TestEnd);
        Assert.False(File.Exists(path), "Nothing has changed, so nothing is written.");
    }

    [Theory]
    [InlineData(3, 7, 4, "", true)]
    [InlineData(0, 1, 0, "", true)]
    [InlineData(23, 30, 12, "", true)]
    [InlineData(24, 7, 4, "", false)]
    [InlineData(-1, 7, 4, "", false)]
    [InlineData(3, 0, 4, "", false)]
    [InlineData(3, 31, 4, "", false)]
    [InlineData(3, 7, -1, "", false)]
    [InlineData(3, 7, 13, "", false)]
    [InlineData(3, 7, 4, "backups", false)]
    public void Settings_OnlyAllowWhatMakesSense(int hour, int days, int weeks, string folder, bool isAllowed)
    {
        Assert.Equal(isAllowed, new BackupSettings(true, folder, hour, days, weeks).IsAllowed());
    }

    private List<Deletion>? ReadDeletionFile()
    {
        return DeletionFile.Read(_test.Folder, _test.Accounts.Keys.NodeId.Text, [_test.Accounts.Keys.BackupKey]);
    }
}
