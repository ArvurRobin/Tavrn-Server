using Tavrn.Node.Accounts;
using Tavrn.Node.Tests.Chat;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Personal;

/// <summary>What members want to be notified about is the same on all of their devices and private.</summary>
public sealed class NotificationTests : IAsyncLifetime
{
    private readonly TestChat _test = new();

    private TestServers Servers => _test.Servers;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Settings_AreKeptForOneMember()
    {
        await SetAsync(_test.Anna, channel: 0, NotificationLevel.Mentions);
        await SetAsync(_test.Anna, _test.Channel, NotificationLevel.Nothing, NotificationRules.Forever);

        Assert.Equal(
            [(0ul, NotificationLevel.Mentions, 0ul), (_test.Channel, NotificationLevel.Nothing, 9007199254740991ul)],
            await ListAsync(_test.Anna));
        Assert.Empty(await ListAsync(_test.Ben));
    }

    [Fact]
    public async Task NormalSetting_IsNotStored()
    {
        await SetAsync(_test.Anna, channel: 0, NotificationLevel.Mentions);
        await SetAsync(_test.Anna, channel: 0, NotificationLevel.Everything);
        await SetAsync(_test.Anna, _test.Channel, NotificationLevel.Unspecified, mutedUntil: 1);
        Assert.Equal(0, await _test.CountAsync("notification_settings"));

        // For a channel, "everything" is a choice, because the Server can say something else.
        await SetAsync(_test.Anna, _test.Channel, NotificationLevel.Everything);
        Assert.Single(await ListAsync(_test.Anna));
    }

    [Fact]
    public async Task Setting_GoesWithItsChannelAndWithTheMembership()
    {
        ulong channel = await Servers.CreateChannelAsync("old");
        await SetAsync(_test.Anna, channel, NotificationLevel.Nothing);
        await SetAsync(_test.Anna, channel: 0, NotificationLevel.Nothing);
        var delete = new DeleteChannelRequest { ChannelId = channel };
        await Servers.SucceedAsync(_test.Owner, new Request { DeleteChannel = delete });
        Assert.Equal(1, await _test.CountAsync("notification_settings"));

        await Servers.SucceedAsync(_test.Anna, new Request { LeaveServer = new LeaveServerRequest() });
        Assert.Equal(0, await _test.CountAsync("notification_settings"));
    }

    [Fact]
    public async Task WrongSettings_AreRefused()
    {
        ulong hidden = await _test.CreateHiddenChannelAsync("secret");

        Assert.Equal(ErrorCode.NotFound, await FailAsync(new NotificationSetting { ChannelId = hidden }));
        Assert.Equal(ErrorCode.InvalidRequest, await FailAsync(setting: null));
        Assert.Equal(
            ErrorCode.InvalidRequest,
            await FailAsync(new NotificationSetting { Level = (NotificationLevel)9 }));
        Assert.Equal(
            ErrorCode.InvalidRequest,
            await FailAsync(new NotificationSetting { MutedUntilMs = ulong.MaxValue }));
    }

    private async Task SetAsync(AccountId account, ulong channel, NotificationLevel level, long mutedUntil = 0)
    {
        var setting = new NotificationSetting
        {
            ChannelId = channel,
            Level = level,
            MutedUntilMs = (ulong)mutedUntil,
        };
        await Servers.SucceedAsync(account, CreateSet(setting));
    }

    private Task<ErrorCode> FailAsync(NotificationSetting? setting)
    {
        return Servers.FailAsync(_test.Anna, CreateSet(setting));
    }

    private static Request CreateSet(NotificationSetting? setting)
    {
        return new Request { SetNotifications = new SetNotificationsRequest { Setting = setting } };
    }

    private async Task<IEnumerable<(ulong Channel, NotificationLevel Level, ulong MutedUntil)>> ListAsync(
        AccountId account)
    {
        return (await Servers.LoadAsync(account)).Server.Notifications
            .Select(one => (one.ChannelId, one.Level, one.MutedUntilMs));
    }
}
