using Google.Protobuf;
using Tavrn.Node.Accounts;
using Tavrn.Node.Tests.Chat;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Personal;

/// <summary>The personal lists: where someone was mentioned, and what someone has saved.</summary>
public sealed class FoundMessageTests : IAsyncLifetime
{
    private readonly TestChat _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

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
    public async Task Mentions_ContainEveryWayToBeMentioned()
    {
        ulong group = await Servers.CreateGroupAsync("Friends", [], _test.Anna);
        ulong role = await Servers.FindRoleAsync(RoleKind.User);
        ulong byName = await _test.SendAsync(_test.Owner, $"Hello <@{_test.Anna.Value}> and <@everyone>");
        ulong byRole = await _test.SendAsync(_test.Owner, $"Hello <@role:{role}>");
        ulong byGroup = await _test.SendAsync(_test.Owner, $"Hello <@group:{group}>");
        ulong everyone = await _test.SendAsync(_test.Owner, "Hello <@everyone>");
        await _test.SendAsync(_test.Owner, $"Hello <@{_test.Ben.Value}>");

        Assert.Equal([everyone, byGroup, byRole, byName], await ListMentionsAsync(_test.Anna));
        Assert.Equal([byName], await ListMentionsAsync(_test.Anna, onlyByName: true));
    }

    [Fact]
    public async Task Mentions_LeaveOutWhatThePersonCannotReadOrHasWritten()
    {
        ulong hidden = await _test.CreateHiddenChannelAsync("secret");
        await _test.SendAsync(_test.Owner, "<@everyone>", hidden);
        ulong deleted = await _test.SendAsync(_test.Owner, "<@everyone>");
        await _test.DeleteAsync(_test.Owner, deleted);
        ulong shown = await _test.SendAsync(_test.Owner, "<@everyone>");

        Assert.Equal([shown], await ListMentionsAsync(_test.Anna));
        Assert.Empty(await ListMentionsAsync(_test.Owner));
    }

    [Fact]
    public async Task Mentions_ComeFromAllServersInTheirOrder()
    {
        ByteString inn = await Servers.CreateServerAsync(_test.Ben, "Inn");
        await JoinAsync(_test.Anna, inn);
        ulong first = await SendToAsync(inn, _test.Ben);
        ulong second = await _test.SendAsync(_test.Owner, "<@everyone>");
        ulong third = await SendToAsync(inn, _test.Ben);

        FoundMessageList list = await AskAsync(_test.Anna, new ListMentionsRequest());
        Assert.Equal([third, second, first], list.Messages.Select(one => one.Message.MessageId));
        Assert.Equal([inn, Servers.Tavern, inn], list.Messages.Select(one => one.ServerId));

        // One of them alone, and only for those who are members of it.
        Assert.Equal([third, first], await ListMentionsAsync(_test.Anna, server: inn));
        var ask = new Request { ServerId = inn, ListMentions = new ListMentionsRequest() };
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(_test.Owner, ask));

        await Servers.SucceedAsync(
            _test.Ben,
            new Request { ServerId = inn, DeleteServer = new DeleteServerRequest() });
        Assert.Equal([second], await ListMentionsAsync(_test.Anna));
    }

    [Fact]
    public async Task LongList_ComesInPages()
    {
        var sent = new List<ulong>();
        for (int i = 0; i < 30; i++)
        {
            sent.Add(await _test.SendAsync(_test.Owner, "<@everyone>"));
        }

        sent.Reverse();
        FoundMessageList first = await AskAsync(_test.Anna, new ListMentionsRequest());
        Assert.Equal((25, true), (first.Messages.Count, first.HasMore));
        FoundMessageList second = await AskAsync(
            _test.Anna,
            new ListMentionsRequest { BeforeMessageId = first.Messages[^1].Message.MessageId });
        Assert.Equal((5, false), (second.Messages.Count, second.HasMore));
        Assert.Equal(sent, first.Messages.Concat(second.Messages).Select(one => one.Message.MessageId));
    }

    [Fact]
    public async Task SavedMessage_StaysUntilItIsTakenOffOrDeleted()
    {
        ulong first = await _test.SendAsync(_test.Ben, "first");
        ulong second = await _test.SendAsync(_test.Ben, "second");
        await SaveAsync(_test.Anna, first);
        await SaveAsync(_test.Anna, second);
        await SaveAsync(_test.Anna, second);

        Assert.Equal([second, first], await ListSavedAsync(_test.Anna));
        Assert.Empty(await ListSavedAsync(_test.Ben));
        Assert.True((await _test.ReadAsync(_test.Anna, first)).OwnMarks.IsSaved);
        Assert.False((await _test.ReadAsync(_test.Ben, first)).OwnMarks.IsSaved);

        await SaveAsync(_test.Anna, second, isSaved: false);
        Assert.Equal([first], await ListSavedAsync(_test.Anna));
        await _test.DeleteAsync(_test.Ben, first);
        Assert.Empty(await ListSavedAsync(_test.Anna));
        Assert.Equal(0, await _test.CountAsync("saved_messages"));
    }

    [Fact]
    public async Task SavedMessage_IsHiddenWhileItCannotBeRead()
    {
        ulong channel = await Servers.CreateChannelAsync("news");
        ulong message = await _test.SendAsync(_test.Owner, "news", channel);
        await SaveAsync(_test.Anna, message);
        var rule = new ChannelRule
        {
            AccountId = (ulong)_test.Anna.Value,
            Levels = { TestServers.Level(Permission.Messages, level: 0) },
        };
        await Servers.SetRuleAsync(channel, rule);
        Assert.Empty(await ListSavedAsync(_test.Anna));
        ulong other = await _test.SendAsync(_test.Owner, "more", channel);
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(_test.Anna, CreateSave(other, isSaved: true)));

        // It can still be taken off the list.
        await SaveAsync(_test.Anna, message, isSaved: false);
        Assert.Equal(0, await _test.CountAsync("saved_messages"));
    }

    [Fact]
    public async Task WhoeverLeaves_LosesTheSavedMessagesOfTheServer()
    {
        await SaveAsync(_test.Anna, await _test.SendAsync(_test.Ben, "first"));

        await Servers.SucceedAsync(_test.Anna, new Request { LeaveServer = new LeaveServerRequest() });

        Assert.Equal(0, await _test.CountAsync("saved_messages"));
    }

    [Fact]
    public async Task SavedMessages_HaveALimit()
    {
        ulong message = await _test.SendAsync(_test.Ben, "one more");
        await Servers.Accounts.RunAsync(
            $"""
            WITH RECURSIVE numbers(number) AS (SELECT 1 UNION ALL SELECT number + 1 FROM numbers WHERE number < 500)
            INSERT INTO messages (message_id, server_number, channel_id, thread_id, author_id, sent_at, text)
            SELECT 1000 + number, server_number, channel_id, 0, author_id, sent_at, 'x' FROM numbers, messages
            WHERE message_id = {message}
            """,
            TestEnd);
        await Servers.Accounts.RunAsync(
            $"""
            INSERT INTO saved_messages (account_id, message_id, server_number)
            SELECT {_test.Anna.Value}, message_id, server_number FROM messages WHERE message_id > 1000
            """,
            TestEnd);

        Assert.Equal(ErrorCode.TooMany, await Servers.FailAsync(_test.Anna, CreateSave(message, isSaved: true)));
        Assert.Equal(500, await _test.CountAsync("saved_messages"));
    }

    private async Task<ulong[]> ListMentionsAsync(
        AccountId account,
        bool onlyByName = false,
        ByteString? server = null)
    {
        FoundMessageList list = await AskAsync(account, new ListMentionsRequest { OnlyByName = onlyByName }, server);
        return [.. list.Messages.Select(one => one.Message.MessageId)];
    }

    private Task<FoundMessageList> AskAsync(
        AccountId account,
        ListMentionsRequest request,
        ByteString? server = null)
    {
        return AskAsync(account, new Request { ListMentions = request }, server);
    }

    private async Task<ulong[]> ListSavedAsync(AccountId account)
    {
        var request = new Request { ListSavedMessages = new ListSavedMessagesRequest() };
        return [.. (await AskAsync(account, request, server: null)).Messages.Select(one => one.Message.MessageId)];
    }

    /// <summary>Asks about all Servers, unless one is named.</summary>
    private async Task<FoundMessageList> AskAsync(AccountId account, Request request, ByteString? server)
    {
        request.ServerId = server ?? ByteString.Empty;
        Reply? reply = await Servers.Requests.TryAnswerAsync(account, request, TestEnd);
        Assert.Equal(ErrorCode.Unspecified, reply!.Error);
        return reply.FoundMessageList;
    }

    private async Task SaveAsync(AccountId account, ulong message, bool isSaved = true)
    {
        await Servers.SucceedAsync(account, CreateSave(message, isSaved));
    }

    private static Request CreateSave(ulong message, bool isSaved)
    {
        return new Request { SaveMessage = new SaveMessageRequest { MessageId = message, IsSaved = isSaved } };
    }

    private async Task JoinAsync(AccountId account, ByteString server)
    {
        await Servers.SucceedAsync(account, new Request { ServerId = server, JoinServer = new JoinServerRequest() });
    }

    /// <summary>Mentions everyone in the first channel of another Server.</summary>
    private async Task<ulong> SendToAsync(ByteString server, AccountId author)
    {
        var load = new Request { ServerId = server, LoadServer = new LoadServerRequest() };
        LoadedServer loaded = (await Servers.SucceedAsync(author, load)).LoadedServer;
        Request send = _test.Write("<@everyone>", loaded.Access.Channels[0].ChannelId);
        send.ServerId = server;
        Servers.Accounts.Clock.Now += TimeSpan.FromSeconds(2);
        return (await Servers.SucceedAsync(author, send)).CreatedId;
    }
}
