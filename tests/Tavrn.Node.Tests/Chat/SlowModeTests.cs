using Tavrn.Node.Accounts;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Chat;

/// <summary>In channels with slow mode, members wait between two messages.</summary>
public sealed class SlowModeTests : IAsyncLifetime
{
    private readonly TestForum _test = new();

    private TestChat Chat => _test.Chat;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        await SetAsync(Chat.Channel, "general", seconds: 60);
        await SetAsync(_test.Id, "questions", seconds: 60);
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Member_WaitsBetweenTwoMessages()
    {
        ulong first = await Chat.SendAsync(Chat.Anna, "first");

        Reply refused = await _test.Servers.AskAsync(Chat.Anna, Chat.Write("second"));
        Assert.Equal((ErrorCode.TryAgain, 58u), (refused.Error, refused.WaitSeconds));

        // Others do not have to wait for that, and the own message can still be corrected.
        await Chat.SendAsync(Chat.Ben, "hello");
        Assert.Equal(ErrorCode.Unspecified, (await Chat.EditAsync(Chat.Anna, first, "First")).Error);

        _test.Servers.Accounts.Clock.Now += TimeSpan.FromMinutes(1);
        await Chat.SendAsync(Chat.Anna, "second");
    }

    [Fact]
    public async Task Moderators_DoNotHaveToWait()
    {
        AccountId moderator = await Chat.AddModeratorAsync("Carl");

        await Chat.SendAsync(moderator, "first");
        await Chat.SendAsync(moderator, "second");
    }

    [Fact]
    public async Task RefusedMessage_DoesNotCount()
    {
        Assert.Equal(ErrorCode.InvalidText, await _test.Servers.FailAsync(Chat.Anna, Chat.Write(" ")));

        await Chat.SendAsync(Chat.Anna, "first");
    }

    [Fact]
    public async Task Forum_CountsPostsAndAnswersAlone()
    {
        ulong post = await _test.PostAsync(Chat.Anna, "Sound");
        ulong other = await _test.PostAsync(Chat.Ben, "Picture");
        Assert.Equal(ErrorCode.TryAgain, await _test.Servers.FailAsync(Chat.Anna, _test.Write("Again")));

        await _test.AnswerAsync(Chat.Anna, post, "More about it");
        await _test.AnswerAsync(Chat.Anna, other, "Something else");
        Request answer = Chat.Write("And more", _test.Id, post);
        Assert.Equal(ErrorCode.TryAgain, await _test.Servers.FailAsync(Chat.Anna, answer));
    }

    [Fact]
    public async Task SlowMode_IsShownAndHasALimit()
    {
        LoadedServer loaded = await _test.Servers.LoadAsync(Chat.Anna);
        Assert.Equal(60u, loaded.Access.Channels.Single(one => one.ChannelId == Chat.Channel).SlowModeSeconds);

        var tooSlow = new ChangeChannelRequest
        {
            ChannelId = Chat.Channel,
            Name = "general",
            SlowModeSeconds = 21_601,
        };
        ErrorCode error = await _test.Servers.FailAsync(Chat.Owner, new Request { ChangeChannel = tooSlow });
        Assert.Equal(ErrorCode.InvalidRequest, error);
    }

    private async Task SetAsync(ulong channel, string name, uint seconds)
    {
        var change = new ChangeChannelRequest { ChannelId = channel, Name = name, SlowModeSeconds = seconds };
        await _test.Servers.SucceedAsync(Chat.Owner, new Request { ChangeChannel = change });
    }
}
