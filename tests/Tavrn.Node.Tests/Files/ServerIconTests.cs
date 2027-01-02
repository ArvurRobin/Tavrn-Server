using Google.Protobuf;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Files;

/// <summary>A Server shows an icon and a description to its members, and to people who may want to join.</summary>
public sealed class ServerIconTests : IAsyncLifetime
{
    private readonly TestFiles _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestServers Servers => _test.Chat.Servers;

    private AccountId Anna => _test.Chat.Anna;

    private AccountId Owner => _test.Chat.Owner;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Icon_IsShownUntilItIsReplacedAndRemoved()
    {
        byte[] first = Pictures.Png(last: 1);
        await _test.SetIconAsync(first);
        ulong old = await FindAsync();
        Assert.Equal(first, await LoadAsync(Anna, old));
        Assert.Equal(LoggedAction.ServerChanged, (await Servers.ReadLogAsync())[0].Action);

        byte[] second = Pictures.Png(last: 2);
        await _test.SetIconAsync(second);
        Assert.Equal(second, await LoadAsync(Anna, await FindAsync()));
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(Anna, old));
        Assert.Equal(second.Length, await _test.ReadStoredBytesAsync());

        await Servers.SucceedAsync(Owner, new Request { SetServerIcon = new SetServerIconRequest() });
        Assert.Equal((0ul, 0L), (await FindAsync(), await _test.ReadStoredBytesAsync()));
        await _test.Cleaner.RunOnceAsync(TestEnd);
        Assert.Equal(0, _test.CountFiles());
    }

    [Fact]
    public async Task Strangers_SeeTheIconOfAListedServerOrWithAnInvitation()
    {
        await _test.SetIconAsync(Pictures.Png());
        ulong icon = await FindAsync();
        AccountId stranger = await Servers.Accounts.SignUpAsync("Stranger", TestEnd);
        await Servers.SetJoinModeAsync(JoinMode.Open);
        Assert.Equal(Pictures.Png(), await LoadAsync(stranger, icon));

        await Servers.SetJoinModeAsync(JoinMode.Invite, isListed: false);
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(stranger, icon));
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(stranger, icon, "wrong"));
        var create = new Request { CreateInvite = new CreateInviteRequest { ValidHours = 1 } };
        string code = (await Servers.SucceedAsync(Owner, create)).CreatedInvite.Code;
        Assert.Equal(Pictures.Png(), await LoadAsync(stranger, icon, code));

        // The invitation does not open any other Server.
        ByteString inn = await Servers.CreateServerAsync(Anna, "Inn");
        Assert.Equal(ErrorCode.NotFound, await FailToLoadAsync(stranger, icon, code, inn));
    }

    [Fact]
    public async Task Uploads_CannotBeUsedForSomethingElse()
    {
        ulong icon = await _test.UploadIconAsync(Pictures.Png());
        ulong thumbnail = await _test.UploadThumbnailAsync(Owner, Pictures.Png());
        var asItem = new Request { AddItem = new AddItemRequest { UploadId = icon, Name = "wave" } };
        var asThumbnail = new SetChannelThumbnailRequest { ChannelId = _test.Chat.Channel, UploadId = icon };
        var asIcon = new Request { SetServerIcon = new SetServerIconRequest { UploadId = thumbnail } };

        Assert.Equal(ErrorCode.InvalidRequest, await Servers.FailAsync(Owner, asItem));
        Assert.Equal(
            ErrorCode.InvalidRequest,
            await Servers.FailAsync(Owner, new Request { SetChannelThumbnail = asThumbnail }));
        Assert.Equal(ErrorCode.InvalidRequest, await Servers.FailAsync(Owner, asIcon));
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Owner, _test.Write([icon])));
    }

    [Fact]
    public async Task Members_CannotUploadOne()
    {
        var start = new StartUploadRequest { IsServerIcon = true, Name = "picture", Size = 100 };

        Assert.Equal(ErrorCode.NotAllowed, await Servers.FailAsync(Anna, new Request { StartUpload = start }));
    }

    [Fact]
    public async Task Description_IsShownToEveryoneWhoCanFindTheServer()
    {
        AccountId stranger = await Servers.Accounts.SignUpAsync("Stranger", TestEnd);
        var change = new ChangeServerRequest
        {
            Name = "Tavern",
            DisplayName = "Tavern",
            IsListed = true,
            JoinMode = JoinMode.Open,
            Description = " For everyone who likes pizza. ",
        };
        await Servers.SucceedAsync(Owner, new Request { ChangeServer = change });

        Reply list = await Servers.SucceedAsync(stranger, new Request { ListServers = new ListServersRequest() });
        Assert.Equal("For everyone who likes pizza.", list.ServerList.Servers.Single().Server.Description);

        change.Description = new string('x', 301);
        Assert.Equal(ErrorCode.InvalidText, await Servers.FailAsync(Owner, new Request { ChangeServer = change }));
    }

    private async Task<ulong> FindAsync()
    {
        return (await Servers.LoadAsync(Anna)).Server.Server.IconId;
    }

    private async Task<byte[]> LoadAsync(
        AccountId reader,
        ulong icon,
        string inviteCode = "",
        ByteString? server = null)
    {
        return (await TestFiles.LoadAsync(
            context => _test.Downloads.SendIconAsync(context, reader, _test.IdOf(server), icon, inviteCode))).Content;
    }

    private async Task<ErrorCode> FailToLoadAsync(
        AccountId reader,
        ulong icon,
        string inviteCode = "",
        ByteString? server = null)
    {
        RefusedException refusal = await Assert.ThrowsAsync<RefusedException>(
            () => LoadAsync(reader, icon, inviteCode, server));
        return refusal.Error;
    }
}
