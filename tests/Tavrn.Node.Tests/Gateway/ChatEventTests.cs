using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Gateway;

/// <summary>Checks who hears at once of messages, of typing and of the others being online.</summary>
public sealed class ChatEventTests : IAsyncLifetime
{
    private readonly TestLiveServer _test = new();
    private ulong _channel;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
        LoadedServer server = await _test.LoadAsync(_test.Owner);
        _channel = server.Access.Channels.Single(channel => channel.Name == "general").ChannelId;
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Message_AppearsWithEveryoneAndChangesThere()
    {
        ulong id = await SendAsync(_test.Member, "Helo");
        Event sent = await ReceiveMessageAsync(_test.Owner);
        Assert.Equal(
            (_test.Id, id, "Helo", "Member"),
            (sent.ServerId, sent.MessageChanged.MessageId, sent.MessageChanged.Text, sent.MessageChanged.AuthorName));
        Assert.Equal(id, (await ReceiveMessageAsync(_test.Member)).MessageChanged.MessageId);

        var edit = new EditMessageRequest { MessageId = id, Text = "Hello" };
        await _test.SucceedAsync(_test.Member, new Request { EditMessage = edit });
        Assert.Equal("Hello", (await ReceiveMessageAsync(_test.Owner)).MessageChanged.Text);

        var delete = new DeleteMessageRequest { MessageId = id };
        await _test.SucceedAsync(_test.Member, new Request { DeleteMessage = delete });
        Message deleted = (await ReceiveMessageAsync(_test.Owner)).MessageChanged;
        Assert.Equal((true, "", 0ul), (deleted.IsDeleted, deleted.Text, deleted.AuthorId));
    }

    [Fact]
    public async Task MessageInAHiddenChannel_IsOnlyHeardByThoseWhoCanReadIt()
    {
        ulong hidden = await CreateHiddenChannelAsync();
        await SendAsync(_test.Owner, "Secret", hidden);
        await SendAsync(_test.Owner, "Public");

        Assert.Equal("Secret", (await ReceiveMessageAsync(_test.Owner)).MessageChanged.Text);

        // The first message that the member ever hears of.
        Assert.Equal("Public", (await ReceiveMessageAsync(_test.Member)).MessageChanged.Text);
    }

    [Fact]
    public async Task Sticker_AppearsWithEveryoneAndGoesAgain()
    {
        var start = new StartUploadRequest { ItemKind = ItemKind.Sticker, Name = "wave.png", Size = 100 };
        ulong upload = (await _test.SucceedAsync(_test.Owner, new Request { StartUpload = start })).CreatedId;
        await _test.Gateway.Accounts.FinishUploadAsync(_test.Id, upload, TestEnd);
        var add = new AddItemRequest { UploadId = upload, Name = "wave" };
        ulong item = (await _test.SucceedAsync(_test.Owner, new Request { AddItem = add })).CreatedId;
        Event added = await TestLiveServer.ReceiveAsync(_test.Member, Event.ContentOneofCase.ItemChanged);
        Assert.Equal((_test.Id, item, "wave"), (added.ServerId, added.ItemChanged.ItemId, added.ItemChanged.Name));

        var remove = new RemoveItemRequest { ItemId = item };
        await _test.SucceedAsync(_test.Owner, new Request { RemoveItem = remove });
        Event removed = await TestLiveServer.ReceiveAsync(_test.Member, Event.ContentOneofCase.ItemRemoved);
        Assert.Equal(item, removed.ItemRemoved.ItemId);
    }

    [Fact]
    public async Task Post_AppearsWithItsTitleAndItsMessage()
    {
        var create = new CreateChannelRequest { Kind = ChannelKind.Forum, Name = "questions" };
        ulong forum = (await _test.SucceedAsync(_test.Owner, new Request { CreateChannel = create })).CreatedId;
        var post = new CreatePostRequest { ChannelId = forum, Title = "Sound", Text = "Help" };
        ulong thread = (await _test.SucceedAsync(_test.Member, new Request { CreatePost = post })).CreatedId;

        Event added = await TestLiveServer.ReceiveAsync(_test.Owner, Event.ContentOneofCase.ThreadChanged);
        Message first = (await ReceiveMessageAsync(_test.Owner)).MessageChanged;
        Assert.Equal((thread, "Sound"), (added.ThreadChanged.ThreadId, added.ThreadChanged.Name));
        Assert.Equal((thread, "Help"), (first.ThreadId, first.Text));
        Assert.Equal(first.MessageId, added.ThreadChanged.MessageId);

        // Nobody has answered, so the author can delete it.
        var delete = new DeleteThreadRequest { ThreadId = thread };
        await _test.SucceedAsync(_test.Member, new Request { DeleteThread = delete });
        Event removed = await TestLiveServer.ReceiveAsync(_test.Owner, Event.ContentOneofCase.ThreadRemoved);
        Assert.Equal(thread, removed.ThreadRemoved.ThreadId);
    }

    [Fact]
    public async Task OwnReaction_IsOnlyNamedToTheOwnDevices()
    {
        ulong id = await SendAsync(_test.Owner, "Lunch?");
        await ReceiveMessageAsync(_test.Member);
        await ReceiveMessageAsync(_test.Owner);
        var react = new ReactRequest { MessageId = id, Emoji = "👍", IsSet = true };
        await _test.SucceedAsync(_test.Member, new Request { React = react });

        OwnMarks marks =
            (await TestLiveServer.ReceiveAsync(_test.Member, Event.ContentOneofCase.OwnMarksChanged)).OwnMarksChanged;
        Assert.Equal((id, "👍"), (marks.MessageId, Assert.Single(marks.Reactions)));
        Message seen = (await ReceiveMessageAsync(_test.Owner)).MessageChanged;
        Assert.Equal(1u, Assert.Single(seen.Reactions).Count);

        // The Owner hears of the next message without having been told whose reaction it was.
        await SendAsync(_test.Member, "Yes");
        while (true)
        {
            Event next = (await _test.Owner.ReceiveAsync(TestEnd)).Event;
            Assert.NotEqual(Event.ContentOneofCase.OwnMarksChanged, next.ContentCase);
            if (next.MessageChanged?.Text == "Yes")
            {
                break;
            }
        }
    }

    [Fact]
    public async Task PersonalChanges_AreOnlyHeardByTheOwnDevices()
    {
        ulong id = await SendAsync(_test.Owner, "Lunch?");
        var later = new ScheduleMessageRequest
        {
            Message = new SendMessageRequest { ChannelId = _channel, Text = "Later" },
            SendAtMs = (ulong)_test.Gateway.Accounts.Clock.Now.AddHours(1).ToUnixTimeMilliseconds(),
        };
        await _test.SucceedAsync(_test.Member, new Request { ScheduleMessage = later });
        var save = new SaveMessageRequest { MessageId = id, IsSaved = true };
        await _test.SucceedAsync(_test.Member, new Request { SaveMessage = save });

        Event scheduled =
            await TestLiveServer.ReceiveAsync(_test.Member, Event.ContentOneofCase.ScheduledMessagesChanged);
        Event saved = await TestLiveServer.ReceiveAsync(_test.Member, Event.ContentOneofCase.OwnMarksChanged);
        Assert.Equal(_test.Id, scheduled.ServerId);
        Assert.Equal((id, true), (saved.OwnMarksChanged.MessageId, saved.OwnMarksChanged.IsSaved));

        await SendAsync(_test.Member, "Yes");
        while (true)
        {
            Event next = (await _test.Owner.ReceiveAsync(TestEnd)).Event;
            Assert.NotEqual(Event.ContentOneofCase.OwnMarksChanged, next.ContentCase);
            Assert.NotEqual(Event.ContentOneofCase.ScheduledMessagesChanged, next.ContentCase);
            if (next.MessageChanged?.Text == "Yes")
            {
                break;
            }
        }
    }

    [Fact]
    public async Task Return_BringsTheMessagesThatWereMissed()
    {
        AccountId member = _test.GetAccount(_test.Member);
        Session phone = await _test.Gateway.StartSessionAsync(member, TestEnd);
        TestApp leaving = await _test.Gateway.ConnectAsync(phone, TestEnd);
        NodeHello before = await leaving.SayHelloAsync(TestEnd);
        leaving.Abort();
        ulong hidden = await CreateHiddenChannelAsync();
        await SendAsync(_test.Owner, "One");
        await SendAsync(_test.Owner, "Secret", hidden);
        await SendAsync(_test.Owner, "Two");
        long last = await _test.Gateway.Accounts.Database.ReadAsync(EventLog.ReadNewest, TestEnd);
        await _test.Gateway.WaitUntilPassedOnAsync(phone, last, TestEnd);

        TestApp returning = await _test.Gateway.ConnectAsync(phone, TestEnd);
        Assert.True((await returning.SayHelloAsync(TestEnd, (long)before.LastEventId)).IsResumed);

        Assert.Equal("One", (await ReceiveMessageAsync(returning)).MessageChanged.Text);
        Assert.Equal("Two", (await ReceiveMessageAsync(returning)).MessageChanged.Text);
    }

    [Fact]
    public async Task Report_IsAnnouncedOnlyToThoseWhoDecide()
    {
        ulong id = await SendAsync(_test.Owner, "Hm");
        var report = new ReportRequest { MessageId = id, Reason = "Rude" };
        await _test.SucceedAsync(_test.Member, new Request { Report = report });
        await SendAsync(_test.Owner, "Next");

        await TestLiveServer.ReceiveAsync(_test.Owner, Event.ContentOneofCase.ReportsChanged);
        Event next;
        do
        {
            next = (await _test.Member.ReceiveAsync(TestEnd)).Event;
            Assert.NotEqual(Event.ContentOneofCase.ReportsChanged, next.ContentCase);
        }
        while (next.MessageChanged?.Text != "Next");
    }

    [Fact]
    public async Task Typing_IsShownToOtherReadersOnly()
    {
        ulong hidden = await CreateHiddenChannelAsync();
        await TypeAsync(_test.Owner, hidden);
        await TypeAsync(_test.Owner, _channel);

        Typing seen =
            (await TestLiveServer.ReceiveAsync(_test.Member, NodeSignal.ContentOneofCase.Typing)).Typing;
        Assert.Equal(
            (_channel, (ulong)_test.GetAccount(_test.Owner).Value, _test.Id),
            (seen.ChannelId, seen.AccountId, seen.ServerId));

        // Someone who has nothing to do with the Server can neither see nor send it.
        TestApp stranger = await _test.ConnectAsync("Stranger");
        await TypeAsync(stranger, _channel);
        await TypeAsync(_test.Member, _channel);
        seen = (await TestLiveServer.ReceiveAsync(_test.Owner, NodeSignal.ContentOneofCase.Typing)).Typing;
        Assert.Equal((ulong)_test.GetAccount(_test.Member).Value, seen.AccountId);
    }

    [Fact]
    public async Task ReadMarker_MovesOnTheOtherDevicesOfTheSamePerson()
    {
        ulong id = await SendAsync(_test.Owner, "Hello");
        TestApp phone = await _test.ConnectAsync(_test.GetAccount(_test.Member));
        var mark = new MarkReadRequest { ChannelId = _channel, MessageId = id };
        await _test.SucceedAsync(phone, new Request { MarkRead = mark });

        ReadMarkerMoved moved =
            (await TestLiveServer.ReceiveAsync(_test.Member, NodeSignal.ContentOneofCase.ReadMarkerMoved))
            .ReadMarkerMoved;
        Assert.Equal(
            (_test.Id, _channel, id),
            (moved.ServerId, moved.Marker.ChannelId, moved.Marker.MessageId));
    }

    [Fact]
    public async Task Presence_TellsWhoComesAndGoesUnlessTheyHideIt()
    {
        await _test.Gateway.Presence.ReportAsync(TestEnd);
        ulong member = (ulong)_test.GetAccount(_test.Member).Value;
        ulong owner = (ulong)_test.GetAccount(_test.Owner).Value;
        PresenceChanged first = await ReceivePresenceAsync(_test.Owner);
        Assert.Equal([.. new[] { member, owner }.Order()], first.OnlineIds.Order());
        Assert.Equal(2, (await ListOnlineAsync()).Count);

        var hide = new Request { HideOnlineStatus = new HideOnlineStatusRequest { IsHidden = true } };
        await _test.SucceedAsync(_test.Member, hide);
        await _test.Gateway.Presence.ReportAsync(TestEnd);

        Assert.Equal(member, Assert.Single((await ReceivePresenceAsync(_test.Owner)).OfflineIds));
        Assert.Equal([owner], await ListOnlineAsync());
    }

    private static async Task<PresenceChanged> ReceivePresenceAsync(TestApp app)
    {
        return (await TestLiveServer.ReceiveAsync(app, NodeSignal.ContentOneofCase.PresenceChanged)).PresenceChanged;
    }

    private static Task<Event> ReceiveMessageAsync(TestApp app)
    {
        return TestLiveServer.ReceiveAsync(app, Event.ContentOneofCase.MessageChanged);
    }

    private async Task<IList<ulong>> ListOnlineAsync()
    {
        var list = new Request { ListOnline = new ListOnlineRequest() };
        return (await _test.SucceedAsync(_test.Owner, list)).AccountList.AccountIds;
    }

    private async Task<ulong> SendAsync(TestApp app, string text, ulong channel = 0)
    {
        var send = new SendMessageRequest { ChannelId = channel == 0 ? _channel : channel, Text = text };
        return (await _test.SucceedAsync(app, new Request { SendMessage = send })).CreatedId;
    }

    private async Task TypeAsync(TestApp app, ulong channel)
    {
        var typing = new Typing { ServerId = _test.Id, ChannelId = channel };
        await app.SendAsync(new AppMessage { Signal = new AppSignal { Typing = typing } }, TestEnd);
    }

    /// <summary>Creates a channel that only Admins can read.</summary>
    private async Task<ulong> CreateHiddenChannelAsync()
    {
        LoadedServer server = await _test.LoadAsync(_test.Owner);
        ulong user = server.Roles.Roles.Single(role => role.Kind == RoleKind.User).RoleId;
        var hidden = new PermissionLevel { Permission = Permission.Messages };
        var create = new CreateChannelRequest
        {
            Kind = ChannelKind.Text,
            Name = "secret",
            Rules = { new ChannelRule { RoleId = user, Levels = { hidden } } },
        };
        return (await _test.SucceedAsync(_test.Owner, new Request { CreateChannel = create })).CreatedId;
    }
}
