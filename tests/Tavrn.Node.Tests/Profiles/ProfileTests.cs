using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Profiles;
using Tavrn.Node.Servers;
using Tavrn.Node.Tests.Files;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Profiles;

/// <summary>What people show of themselves: a picture and a short text, the same on all Servers.</summary>
public sealed class ProfileTests : IAsyncLifetime
{
    private readonly TestFiles _test = new();
    private ProfilePictures _pictures = null!;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestServers Servers => _test.Chat.Servers;

    private AccountId Anna => _test.Chat.Anna;

    private AccountId Ben => _test.Chat.Ben;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        _pictures = new ProfilePictures(
            Servers.Accounts.Database,
            Servers.Accounts.Files,
            _test.Running,
            new MessageLimits(Servers.Accounts.Clock));
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task About_IsShownToOtherMembers()
    {
        await ChangeAboutAsync("  I like\npizza. ");

        Profile profile = await LoadAsync(Ben, Anna);
        Assert.Equal(("Anna", "I like\npizza.", 0ul), (profile.Username, profile.About, profile.PictureId));

        await ChangeAboutAsync("");
        Assert.Equal("", (await LoadAsync(Ben, Anna)).About);
    }

    [Fact]
    public async Task About_HasALimit()
    {
        var tooLong = new ChangeAboutRequest { About = new string('x', 501) };

        Assert.Equal(ErrorCode.InvalidText, await Servers.FailAsync(Anna, new Request { ChangeAbout = tooLong }));
    }

    [Fact]
    public async Task Profile_IsOnlyShownOnSharedServers()
    {
        AccountId stranger = await Servers.Accounts.SignUpAsync("Stranger", TestEnd);
        var load = new LoadProfileRequest { AccountId = (ulong)stranger.Value };

        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Anna, new Request { LoadProfile = load }));
    }

    [Fact]
    public async Task Picture_IsShownUntilItIsReplacedAndRemoved()
    {
        byte[] first = Pictures.Png(last: 1);
        await SetAsync(first);
        ulong old = (await LoadAsync(Ben, Anna)).PictureId;
        Assert.Equal(old, await FindInListAsync(Ben, Anna));
        (byte[] content, HttpResponse response) = await LoadPictureAsync(Ben, old);
        Assert.Equal(first, content);
        Assert.Equal("image/png", response.ContentType);
        Assert.Equal(first, (await TestFiles.LoadAsync(one => _test.Downloads.SendOwnPictureAsync(one, Anna))).Content);

        byte[] second = Pictures.Png(last: 2);
        await SetAsync(second);
        ulong current = (await LoadAsync(Ben, Anna)).PictureId;
        Assert.Equal(second, (await LoadPictureAsync(Ben, current)).Content);
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(Ben, old));

        await _pictures.RemoveAsync(Anna, TestEnd);
        Assert.Equal(0ul, (await LoadAsync(Ben, Anna)).PictureId);
        await _test.Cleaner.RunOnceAsync(TestEnd);
        Assert.Equal((0, 0), (_test.CountFiles(), Directory.GetFiles(UploadFolder()).Length));
    }

    [Fact]
    public async Task Picture_IsOnlyLoadedThroughASharedServer()
    {
        await SetAsync(Pictures.Png());
        ulong picture = (await LoadAsync(Ben, Anna)).PictureId;
        ByteString inn = await Servers.CreateServerAsync(Ben, "Inn");

        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(Ben, picture, inn));
        await Servers.SucceedAsync(Anna, new Request { LeaveServer = new LeaveServerRequest() });
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(Ben, picture));
    }

    [Fact]
    public async Task WrongPictures_AreRefusedAndLeaveNothing()
    {
        await SetAsync(Pictures.Png());

        Assert.Equal(ErrorCode.WrongFileType, await FailToSetAsync("Hello"u8.ToArray()));
        Assert.Equal(ErrorCode.WrongFileType, await FailToSetAsync(Pictures.Png(width: 513, height: 512)));
        Assert.Equal(ErrorCode.FileTooLarge, await FailToSetAsync(new byte[256 * 1024 + 1]));
        Assert.NotEqual(0ul, (await LoadAsync(Ben, Anna)).PictureId);
        Assert.Empty(Directory.GetFiles(UploadFolder()));
    }

    [Fact]
    public async Task ManyChanges_HaveToWait()
    {
        for (int i = 0; i < MessageLimits.MostAtOnce; i++)
        {
            await _pictures.RemoveAsync(Anna, TestEnd);
        }

        Assert.Equal(ErrorCode.TryAgain, await FailToSetAsync(Pictures.Png()));
    }

    private string UploadFolder()
    {
        return Path.GetDirectoryName(Servers.Accounts.Files.PathOfUpload(1))!;
    }

    private async Task ChangeAboutAsync(string about)
    {
        var change = new ChangeAboutRequest { About = about };
        await Servers.SucceedAsync(Anna, new Request { ChangeAbout = change });
    }

    private Task SetAsync(byte[] picture)
    {
        return _pictures.SetAsync(Anna, new MemoryStream(picture), TestEnd);
    }

    private async Task<ErrorCode> FailToSetAsync(byte[] picture)
    {
        return (await Assert.ThrowsAsync<RefusedException>(() => SetAsync(picture))).Error;
    }

    private async Task<Profile> LoadAsync(AccountId reader, AccountId account)
    {
        var load = new LoadProfileRequest { AccountId = (ulong)account.Value };
        return (await Servers.SucceedAsync(reader, new Request { LoadProfile = load })).Profile;
    }

    private async Task<ulong> FindInListAsync(AccountId reader, AccountId account)
    {
        Reply reply = await Servers.SucceedAsync(reader, new Request { ListMembers = new ListMembersRequest() });
        return reply.MemberList.Members.Single(one => one.AccountId == (ulong)account.Value).PictureId;
    }

    private Task<(byte[] Content, HttpResponse Response)> LoadPictureAsync(
        AccountId reader,
        ulong picture,
        ByteString? server = null)
    {
        return TestFiles.LoadAsync(
            context => _test.Downloads.SendPictureAsync(context, reader, _test.IdOf(server), picture));
    }

    private async Task<ErrorCode> FailToLoadAsync(AccountId reader, ulong picture, ByteString? server = null)
    {
        return (await Assert.ThrowsAsync<RefusedException>(() => LoadPictureAsync(reader, picture, server))).Error;
    }
}
