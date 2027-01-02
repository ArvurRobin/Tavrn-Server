using Tavrn.Node.Accounts;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.Node.Tests.Chat;

/// <summary>Forums hold posts. Each has a title and a first message, and is answered in a thread of its own.</summary>
public sealed class ForumTests : IAsyncLifetime
{
    private readonly TestForum _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestServers Servers => _test.Servers;

    private AccountId Anna => _test.Chat.Anna;

    private AccountId Ben => _test.Chat.Ben;

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task Replies_AreCountedWithoutTheFirstAndTheDeletedOnes()
    {
        ulong post = await _test.PostAsync(Anna, "Sound");
        Assert.Equal(0u, (await _test.FindAsync(post)).ReplyCount);

        await _test.AnswerAsync(Ben, post, "Is it plugged in?");
        ulong second = await _test.AnswerAsync(Anna, post, "No");
        Assert.Equal(2u, (await _test.FindAsync(post)).ReplyCount);

        await _test.Chat.DeleteAsync(Anna, second);
        Assert.Equal(1u, (await _test.FindAsync(post)).ReplyCount);
    }

    [Fact]
    public async Task Post_IsAThreadWithItsFirstMessage()
    {
        ulong id = await _test.PostAsync(Anna, "Sound", _test.Linux);
        ulong answer = await _test.AnswerAsync(Ben, id, "Is it muted?");

        Post post = Assert.Single((await _test.ListAsync(Ben)).Posts);

        Thread thread = post.Thread;
        Assert.Equal((id, _test.Id, "Sound"), (thread.ThreadId, thread.ChannelId, thread.Name));
        Assert.Equal(((ulong)Anna.Value, answer), (thread.CreatedBy, thread.LastMessageId));
        Assert.Equal([_test.Linux], thread.TagIds);
        Assert.Equal((thread.MessageId, "About Sound"), (post.FirstMessage.MessageId, post.FirstMessage.Text));
        Assert.Equal(id, post.FirstMessage.ThreadId);
        Assert.Empty(post.FirstMessage.CreatedPosts);
        Assert.Equal(
            ["About Sound", "Is it muted?"],
            (await _test.Chat.LoadAsync(Ben, _test.Id, id)).Messages.Select(message => message.Text));
    }

    [Fact]
    public async Task Post_CanAskWithAPoll()
    {
        Request request = _test.Write("Lunch");
        request.CreatePost.Poll = new NewPoll { Options = { "Pizza", "Soup" } };
        await Servers.SucceedAsync(Anna, request);

        Message first = Assert.Single((await _test.ListAsync(Ben)).Posts).FirstMessage;

        Assert.Equal(["Pizza", "Soup"], first.Poll.Options.Select(option => option.Text));
    }

    [Fact]
    public async Task LooseMessages_AreRefusedInAForum()
    {
        Assert.Equal(
            ErrorCode.InvalidRequest,
            await Servers.FailAsync(Anna, _test.Chat.Write("Hello", channel: _test.Id)));
    }

    [Fact]
    public async Task Posts_AreRefusedInOtherChannels()
    {
        Request write = _test.Write("Sound");
        write.CreatePost.ChannelId = _test.Chat.Channel;
        var list = new ListPostsRequest { ChannelId = _test.Chat.Channel };

        Assert.Equal(ErrorCode.InvalidRequest, await Servers.FailAsync(Anna, write));
        Assert.Equal(ErrorCode.InvalidRequest, await Servers.FailAsync(Anna, new Request { ListPosts = list }));
    }

    [Theory]
    [InlineData("", "text")]
    [InlineData("  ", "text")]
    [InlineData("title", "")]
    public async Task Post_WithoutTitleOrContent_LeavesNothingBehind(string title, string text)
    {
        Request request = _test.Write(title);
        request.CreatePost.Text = text;

        Assert.Equal(ErrorCode.InvalidText, await Servers.FailAsync(Anna, request));
        Assert.Equal(0, await _test.Chat.CountAsync("threads"));
    }

    [Fact]
    public async Task Post_NeedsMoreThanAnswering()
    {
        ulong post = await _test.PostAsync(Anna, "Sound");
        AccountId guest = await Servers.AddMemberAsync(
            "Guest",
            [
                TestServers.Level(Permission.Messages, PermissionLevels.MessagesSend),
                TestServers.Level(Permission.ThreadsAndPolls, PermissionLevels.ThreadsAndPollsTakePart),
            ]);

        Assert.Equal(ErrorCode.NotAllowed, await Servers.FailAsync(guest, _test.Write("Mine")));
        await _test.AnswerAsync(guest, post, "Same here");
    }

    [Fact]
    public async Task List_PutsTheLastAnsweredOrTheNewestFirst()
    {
        ulong first = await _test.PostAsync(Anna, "first");
        await _test.PostAsync(Anna, "second");
        await _test.PostAsync(Anna, "third");
        await _test.AnswerAsync(Ben, first, "Up again");

        Assert.Equal(["first", "third", "second"], await _test.ListTitlesAsync());
        Assert.Equal(["third", "second", "first"], await _test.ListTitlesAsync(PostOrder.Newest));
    }

    [Theory]
    [InlineData(PostOrder.LastMessage)]
    [InlineData(PostOrder.Newest)]
    public async Task List_ContinuesWhereTheLastPageEnded(PostOrder order)
    {
        ulong oldest = await _test.PostAsync(Anna, "0");
        for (int number = 1; number < 30; number++)
        {
            await _test.PostAsync(Anna, $"{number}");
        }

        await _test.AnswerAsync(Ben, oldest, "Up again");
        PostList first = await _test.ListAsync(Ben, order);
        Thread last = first.Posts[^1].Thread;
        ulong before = order == PostOrder.Newest ? last.MessageId : last.LastMessageId;
        PostList second = await _test.ListAsync(Ben, order, before);

        Assert.Equal((25, true, 5, false), (first.Posts.Count, first.HasMore, second.Posts.Count, second.HasMore));
        Assert.Equal(30, first.Posts.Concat(second.Posts).DistinctBy(post => post.Thread.ThreadId).Count());
    }

    [Fact]
    public async Task HiddenForum_ShowsNothing()
    {
        ulong post = await _test.PostAsync(Anna, "Sound");
        var rule = new ChannelRule
        {
            AccountId = (ulong)Ben.Value,
            Levels = { TestServers.Level(Permission.Messages, level: 0) },
        };
        await Servers.SetRuleAsync(_test.Id, rule);

        var list = new ListPostsRequest { ChannelId = _test.Id };
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Ben, new Request { ListPosts = list }));
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Ben, _test.Write("Mine")));
        Assert.Equal(ErrorCode.NotFound, (await _test.SetTagsAsync(Ben, post)).Error);
        Assert.Equal(ErrorCode.NotFound, (await _test.DeleteAsync(Ben, post, "x")).Error);
    }

    [Fact]
    public async Task Post_OfferedTwice_IsSavedOnce()
    {
        Request request = _test.Write("Sound");
        Reply first = await Servers.SucceedAsync(Anna, request);
        Reply second = await Servers.SucceedAsync(Anna, request);

        Assert.Equal(first.CreatedId, second.CreatedId);
        Assert.Equal(1, await _test.Chat.CountAsync("threads"));
    }

    [Fact]
    public async Task OwnPost_CanBeDeletedUntilSomeoneElseAnswers()
    {
        ulong quiet = await _test.PostAsync(Anna, "quiet");
        await _test.AnswerAsync(Anna, quiet, "Nobody?");
        ulong answered = await _test.PostAsync(Anna, "answered");
        await _test.AnswerAsync(Ben, answered, "Here");

        Assert.Equal(ErrorCode.NotAllowed, (await _test.DeleteAsync(Ben, quiet)).Error);
        Assert.Equal(ErrorCode.Unspecified, (await _test.DeleteAsync(Anna, quiet)).Error);
        Assert.Equal(ErrorCode.NotAllowed, (await _test.DeleteAsync(Anna, answered, "x")).Error);

        await Servers.Accounts.RemoveMessagesAsync(TestEnd);
        Assert.Equal(["answered"], await _test.ListTitlesAsync());
        Assert.Equal(2, await _test.Chat.CountAsync("messages"));
        Assert.DoesNotContain(await Servers.ReadLogAsync(), entry => entry.Action == LoggedAction.ThreadDeleted);
    }

    [Fact]
    public async Task Moderator_DeletesAPostWithAReasonThatTheAuthorHears()
    {
        AccountId moderator = await _test.Chat.AddModeratorAsync("Mod");
        ulong post = await _test.PostAsync(Anna, "Spam");

        Assert.Equal(ErrorCode.InvalidReason, (await _test.DeleteAsync(moderator, post)).Error);
        Assert.Equal(ErrorCode.Unspecified, (await _test.DeleteAsync(moderator, post, "Advertising")).Error);

        Notice notice = Assert.Single(await _test.Chat.ListNoticesAsync(Anna));
        Assert.Equal((NoticeKind.MessageDeleted, "Advertising"), (notice.Kind, notice.Text));
        LogEntry entry = (await Servers.ReadLogAsync())[0];
        Assert.Equal((LoggedAction.ThreadDeleted, "Spam", "Advertising"), (entry.Action, entry.Subject, entry.Reason));
    }

    [Fact]
    public async Task Unread_CountsNewPostsAndOnlyOpenedAnswers()
    {
        ulong post = await _test.PostAsync(Anna, "Sound");
        Unread unread = Assert.Single(await ListUnreadAsync(Ben));
        Thread thread = await _test.FindAsync(post);
        Assert.Equal((_test.Id, 0ul, thread.MessageId), (unread.ChannelId, unread.ThreadId, unread.NewestMessageId));
        Assert.Empty(await ListUnreadAsync(Anna));

        await MarkReadAsync(Ben, thread: 0, thread.MessageId);
        await _test.AnswerAsync(Anna, post, "Nobody?");
        Assert.Empty(await ListUnreadAsync(Ben));

        await _test.AnswerAsync(Ben, post, "Is it muted?");
        ulong answer = await _test.AnswerAsync(Anna, post, "No");
        unread = Assert.Single(await ListUnreadAsync(Ben));
        Assert.Equal((post, answer), (unread.ThreadId, unread.NewestMessageId));
    }

    [Fact]
    public async Task Mention_InAPostThatWasNeverOpened_IsUnread()
    {
        ulong post = await _test.PostAsync(Anna, "Sound");
        await MarkReadAsync(Ben, thread: 0, (await _test.FindAsync(post)).MessageId);

        await _test.AnswerAsync(Anna, post, $"Ask <@{Ben.Value}>");

        Unread unread = Assert.Single(await ListUnreadAsync(Ben));
        Assert.Equal((post, 1u), (unread.ThreadId, unread.Mentions));
    }

    [Fact]
    public async Task NewMember_StartsWithAllPostsRead()
    {
        await _test.PostAsync(Anna, "Old");
        AccountId newcomer = await Servers.AddMemberAsync("Carla");
        Assert.Empty(await ListUnreadAsync(newcomer));

        await _test.PostAsync(Anna, "New");
        Assert.Single(await ListUnreadAsync(newcomer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingAuthor_TakesTheTitlesAlongWithTheMessages(bool deletesMessages)
    {
        ulong post = await _test.PostAsync(Anna, "My secret");
        await _test.AnswerAsync(Ben, post, "Interesting");

        var leave = new LeaveServerRequest { DeletesMessages = deletesMessages };
        await Servers.SucceedAsync(Anna, new Request { LeaveServer = leave });
        await Servers.Accounts.RemoveMessagesAsync(TestEnd);

        Post left = Assert.Single((await _test.ListAsync(Ben)).Posts);
        Assert.Equal(deletesMessages ? "" : "My secret", left.Thread.Name);
        Assert.Equal(deletesMessages, left.FirstMessage.IsDeleted);
        Assert.Equal(deletesMessages ? 0 : 1, (await _test.Chat.SearchPageAsync(Ben, "secret")).Messages.Count);
    }

    [Fact]
    public async Task DeletedAccount_HidesItsTitlesAtOnce()
    {
        await _test.PostAsync(Anna, "My secret");

        await Servers.Accounts.RunAsync(
            $"UPDATE accounts SET deleted_at = 1, deletes_messages = 1 WHERE account_id = {Anna.Value}",
            TestEnd);

        Thread thread = Assert.Single((await _test.ListAsync(Ben)).Posts).Thread;
        Assert.Equal(("", 0ul), (thread.Name, thread.CreatedBy));
        Assert.Empty((await _test.Chat.SearchPageAsync(Ben, "secret")).Messages);
    }

    [Fact]
    public async Task DeletedForum_TakesEverythingAlong()
    {
        await _test.PostAsync(Anna, "Sound", _test.Linux);

        var delete = new DeleteChannelRequest { ChannelId = _test.Id };
        await Servers.SucceedAsync(_test.Chat.Owner, new Request { DeleteChannel = delete });
        await Servers.Accounts.RemoveMessagesAsync(TestEnd);

        foreach (string table in (string[])["threads", "messages", "forum_tags", "post_tags"])
        {
            Assert.Equal(0, await _test.Chat.CountAsync(table));
        }
    }

    private async Task<IList<Unread>> ListUnreadAsync(AccountId account)
    {
        var load = new Request { LoadUnread = new LoadUnreadRequest() };
        return (await Servers.SucceedAsync(account, load)).UnreadList.Places;
    }

    private async Task MarkReadAsync(AccountId account, ulong thread, ulong message)
    {
        var mark = new MarkReadRequest { ChannelId = _test.Id, ThreadId = thread, MessageId = message };
        await Servers.SucceedAsync(account, new Request { MarkRead = mark });
    }
}
