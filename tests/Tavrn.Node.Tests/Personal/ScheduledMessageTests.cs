using Tavrn.Node.Accounts;
using Tavrn.Node.Personal;
using Tavrn.Node.Tests.Chat;
using Tavrn.Node.Tests.Files;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Personal;

/// <summary>Messages that the Node sends by itself when their time has come.</summary>
public sealed class ScheduledMessageTests : IAsyncLifetime
{
    private readonly TestFiles _files = new();
    private ScheduledSender _sender = null!;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestChat Chat => _files.Chat;

    private TestServers Servers => _files.Chat.Servers;

    public async ValueTask InitializeAsync()
    {
        await _files.OpenAsync();
        _sender = CreateSender();
    }

    public ValueTask DisposeAsync()
    {
        _sender.Dispose();
        return _files.DisposeAsync();
    }

    [Fact]
    public async Task Message_IsSentWhenItsTimeHasCome()
    {
        ulong question = await Chat.SendAsync(Chat.Ben, "When?");
        Request request = Write("At <@everyone> o'clock", TimeSpan.FromHours(2));
        request.ScheduleMessage.Message.Text = $"Now <@{Chat.Ben.Value}>";
        request.ScheduleMessage.Message.ReplyToId = question;
        await Servers.SucceedAsync(Chat.Anna, request);

        await PassAsync(TimeSpan.FromMinutes(119));
        Assert.Single((await Chat.LoadAsync(Chat.Ben)).Messages);

        await PassAsync(TimeSpan.FromMinutes(2));
        Message sent = (await Chat.LoadAsync(Chat.Ben)).Messages[1];
        Assert.Equal((ulong)Chat.Anna.Value, sent.AuthorId);
        Assert.Equal(($"Now <@{Chat.Ben.Value}>", question), (sent.Text, sent.ReplyToId));
        Assert.Equal((ulong)Servers.Accounts.Clock.Now.ToUnixTimeMilliseconds(), sent.SentAtMs);
        Assert.Equal(1, await Chat.CountAsync("mentions"));
        Assert.Empty(await ListAsync(Chat.Anna));
    }

    [Fact]
    public async Task ScheduledMessages_AreOnlyShownToTheirAuthor()
    {
        ulong later = await AddAsync("later", TimeSpan.FromHours(3));
        ulong next = await AddAsync("next", TimeSpan.FromHours(1));

        IList<ScheduledMessage> own = await ListAsync(Chat.Anna);
        Assert.Equal([(next, "next"), (later, "later")], own.Select(one => (one.ScheduledId, one.Message.Text)));
        Assert.Empty(await ListAsync(Chat.Owner));
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Chat.Owner, Cancel(next)));

        await Servers.SucceedAsync(Chat.Anna, Cancel(next));
        await PassAsync(TimeSpan.FromHours(2));
        Assert.Empty((await Chat.LoadAsync(Chat.Ben)).Messages);
    }

    [Fact]
    public async Task Files_WaitTogetherWithTheMessage()
    {
        ulong file = await _files.UploadAsync(Chat.Anna, [1, 2, 3], "plan.txt");
        Request request = Write("", TimeSpan.FromDays(5));
        request.ScheduleMessage.Message.UploadIds.Add(file);
        await Servers.SucceedAsync(Chat.Anna, request);
        Attachment waiting = Assert.Single((await ListAsync(Chat.Anna))[0].Attachments);
        Assert.Equal((file, "plan.txt", 3ul), (waiting.FileId, waiting.Name, waiting.Size));

        // Other uploads are deleted after a day.
        Servers.Accounts.Clock.Now += TimeSpan.FromDays(4);
        await _files.Cleaner.RunOnceAsync(TestEnd);
        await PassAsync(TimeSpan.FromDays(1));
        Assert.Equal([1, 2, 3], (await _files.LoadAsync(Chat.Ben, file)).Content);
    }

    [Fact]
    public async Task CancelledMessage_TakesItsFilesAlong()
    {
        Request request = Write("", TimeSpan.FromDays(5));
        request.ScheduleMessage.Message.UploadIds.Add(await _files.UploadAsync(Chat.Anna, [1, 2, 3]));
        ulong scheduled = (await Servers.SucceedAsync(Chat.Anna, request)).CreatedId;

        await Servers.SucceedAsync(Chat.Anna, Cancel(scheduled));

        Assert.Equal(0, await Chat.CountAsync("uploads"));
        await _files.Cleaner.RunOnceAsync(TestEnd);
        Assert.Equal(0, _files.CountFiles());
    }

    [Fact]
    public async Task WhoeverLeaves_SendsNothingAnyMoreAndLeavesNoFiles()
    {
        Request request = Write("", TimeSpan.FromHours(1));
        request.ScheduleMessage.Message.UploadIds.Add(await _files.UploadAsync(Chat.Anna, [1, 2, 3]));
        await Servers.SucceedAsync(Chat.Anna, request);

        await Servers.SucceedAsync(Chat.Anna, new Request { LeaveServer = new LeaveServerRequest() });

        Assert.Equal((0, 0), (await Chat.CountAsync("scheduled_messages"), await Chat.CountAsync("uploads")));
    }

    [Fact]
    public async Task MessageThatIsNoLongerAllowed_StaysWithTheReason()
    {
        ulong scheduled = await AddAsync("later", TimeSpan.FromHours(1));
        var rule = new ChannelRule
        {
            AccountId = (ulong)Chat.Anna.Value,
            Levels = { TestServers.Level(Permission.Messages, PermissionLevels.MessagesRead) },
        };
        await Servers.SetRuleAsync(Chat.Channel, rule);

        await PassAsync(TimeSpan.FromHours(1));
        await PassAsync(TimeSpan.FromHours(1));

        ScheduledMessage failed = Assert.Single(await ListAsync(Chat.Anna));
        Assert.Equal((scheduled, ErrorCode.NotAllowed), (failed.ScheduledId, failed.Error));
        Assert.Empty((await Chat.LoadAsync(Chat.Owner)).Messages);
    }

    [Theory]
    [InlineData("suspended_at = 1, suspension_reason = ''")]
    [InlineData("deleted_at = 1")]
    public async Task MessageOfAClosedAccount_IsNotSent(string change)
    {
        await AddAsync("later", TimeSpan.FromHours(1));
        await Servers.Accounts.RunAsync(
            $"UPDATE accounts SET {change} WHERE account_id = {Chat.Anna.Value}",
            TestEnd);

        await PassAsync(TimeSpan.FromHours(1));

        Assert.Empty((await Chat.LoadAsync(Chat.Owner)).Messages);
        Assert.Equal((long)ErrorCode.NotAllowed, await ReadAsync("SELECT error FROM scheduled_messages"));
    }

    [Fact]
    public async Task MessageThatHasToWaitForSlowMode_ComesLater()
    {
        var slow = new ChangeChannelRequest { ChannelId = Chat.Channel, Name = "general", SlowModeSeconds = 600 };
        await Servers.SucceedAsync(Chat.Owner, new Request { ChangeChannel = slow });
        await AddAsync("first", TimeSpan.FromHours(1));
        await AddAsync("second", TimeSpan.FromHours(1));

        await PassAsync(TimeSpan.FromHours(1));
        Assert.Equal(["first"], await ReadTextsAsync());
        await PassAsync(TimeSpan.FromMinutes(9));
        Assert.Equal(["first"], await ReadTextsAsync());
        await PassAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(["first", "second"], await ReadTextsAsync());
    }

    [Fact]
    public async Task MessageOfARestoredNode_IsHeld()
    {
        await AddAsync("later", TimeSpan.FromHours(1));
        await Servers.Accounts.RunAsync("UPDATE scheduled_messages SET is_held = 1", TestEnd);

        await PassAsync(TimeSpan.FromHours(2));

        Assert.True(Assert.Single(await ListAsync(Chat.Anna)).IsHeld);
        Assert.Empty(await ReadTextsAsync());
    }

    [Fact]
    public async Task WrongMessages_AreRefusedAtOnce()
    {
        Request poll = Write("Pizza?", TimeSpan.FromHours(1));
        poll.ScheduleMessage.Message.Poll = new NewPoll { Options = { "Yes", "No" } };
        ulong hidden = await Chat.CreateHiddenChannelAsync("secret");
        Request elsewhere = Write("x", TimeSpan.FromHours(1));
        elsewhere.ScheduleMessage.Message.ChannelId = hidden;
        var nothing = new Request { ScheduleMessage = new ScheduleMessageRequest() };

        Assert.Equal(ErrorCode.InvalidRequest, await FailAsync(poll));
        Assert.Equal(ErrorCode.NotFound, await FailAsync(elsewhere));
        Assert.Equal(ErrorCode.InvalidRequest, await FailAsync(nothing));
        Assert.Equal(ErrorCode.InvalidText, await FailAsync(Write(" ", TimeSpan.FromHours(1))));
        Assert.Equal(ErrorCode.InvalidRequest, await FailAsync(Write("x", TimeSpan.Zero)));
        Assert.Equal(ErrorCode.InvalidRequest, await FailAsync(Write("x", TimeSpan.FromDays(31))));
    }

    [Fact]
    public async Task ScheduledMessages_HaveALimit()
    {
        for (int i = 0; i < 50; i++)
        {
            await AddAsync("x", TimeSpan.FromDays(1));
        }

        Assert.Equal(ErrorCode.TooMany, await FailAsync(Write("x", TimeSpan.FromDays(1))));
    }

    private ScheduledSender CreateSender()
    {
        return new ScheduledSender(
            Servers.Accounts.Database,
            Servers.Requests,
            new NodeDoor(isOpen: true),
            Servers.Accounts.Clock);
    }

    /// <summary>Lets time pass, and then the Node do its work.</summary>
    private async Task PassAsync(TimeSpan time)
    {
        Servers.Accounts.Clock.Now += time;
        await _sender.RunOnceAsync(TestEnd);
    }

    private async Task<ulong> AddAsync(string text, TimeSpan wait)
    {
        ulong id = (await Servers.SucceedAsync(Chat.Anna, Write(text, wait))).CreatedId;
        Servers.Accounts.Clock.Now += TimeSpan.FromSeconds(1);
        return id;
    }

    private async Task<ErrorCode> FailAsync(Request request)
    {
        Servers.Accounts.Clock.Now += TimeSpan.FromSeconds(1);
        return await Servers.FailAsync(Chat.Anna, request);
    }

    private Request Write(string text, TimeSpan wait)
    {
        var schedule = new ScheduleMessageRequest
        {
            Message = new SendMessageRequest { ChannelId = Chat.Channel, Text = text },
            SendAtMs = (ulong)(Servers.Accounts.Clock.Now + wait).ToUnixTimeMilliseconds(),
        };
        return new Request { ScheduleMessage = schedule };
    }

    private static Request Cancel(ulong scheduled)
    {
        var cancel = new CancelScheduledMessageRequest { ScheduledId = scheduled };
        return new Request { CancelScheduledMessage = cancel };
    }

    private async Task<IList<ScheduledMessage>> ListAsync(AccountId account)
    {
        var request = new Request { ListScheduledMessages = new ListScheduledMessagesRequest() };
        return (await Servers.SucceedAsync(account, request)).ScheduledMessageList.Messages;
    }

    private async Task<IEnumerable<string>> ReadTextsAsync()
    {
        return (await Chat.LoadAsync(Chat.Ben)).Messages.Select(message => message.Text);
    }

    private async Task<object?> ReadAsync(string sql)
    {
        return await Servers.Accounts.ReadAsync(sql, TestEnd);
    }
}
