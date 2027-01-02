using Tavrn.Node.Accounts;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Chat;

/// <summary>Everything that people add to messages: reactions, mentions and polls.</summary>
public sealed class ConversationTests : IAsyncLifetime
{
    private readonly TestChat _test = new();

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public async Task MentionInsideCode_ReachesNobody()
    {
        await _test.SendAsync(_test.Anna, $"Write `<@{_test.Ben.Value}>` or\n```\n<@everyone>\n```");

        Assert.Equal(0, await _test.CountAsync("mentions"));
    }

    [Fact]
    public async Task Reactions_AreCountedOncePerPersonAndEmoji()
    {
        ulong message = await _test.SendAsync(_test.Anna, "I have a cat");
        await _test.ReactAsync(_test.Anna, message, "👍");
        await _test.ReactAsync(_test.Ben, message, "👍");
        await _test.ReactAsync(_test.Ben, message, "👍");
        await _test.ReactAsync(_test.Ben, message, "🐈‍⬛");

        Message read = await _test.ReadAsync(_test.Anna, message);
        Assert.Equal([("👍", 2u), ("🐈‍⬛", 1u)], read.Reactions.Select(one => (one.Emoji, one.Count)));
        Assert.Equal(["👍"], read.OwnMarks.Reactions);

        var list = new ListReactionsRequest { MessageId = message, Emoji = "🐈‍⬛" };
        Reply who = await _test.Servers.SucceedAsync(_test.Anna, new Request { ListReactions = list });
        Assert.Equal([(ulong)_test.Ben.Value], who.AccountList.AccountIds);

        await _test.ReactAsync(_test.Ben, message, "🐈‍⬛", isSet: false);
        Assert.Single((await _test.ReadAsync(_test.Anna, message)).Reactions);
    }

    [Theory]
    [InlineData("👍🏽", true)]
    [InlineData("❤️", true)]
    [InlineData("1️⃣", true)]
    [InlineData("🇪🇺", true)]
    [InlineData("👩‍👩‍👧‍👦", true)]
    [InlineData("🏴󠁧󠁢󠁳󠁣󠁴󠁿", true)]
    [InlineData("", false)]
    [InlineData("a", false)]
    [InlineData("1", false)]
    [InlineData("👍👍", false)]
    [InlineData("👍 ", false)]
    [InlineData("\u200D", false)]
    public async Task Reaction_IsExactlyOneEmoji(string emoji, bool isAllowed)
    {
        ulong message = await _test.SendAsync(_test.Anna, "x");

        ErrorCode expected = isAllowed ? ErrorCode.Unspecified : ErrorCode.InvalidText;
        Assert.Equal(expected, (await _test.ReactAsync(_test.Ben, message, emoji)).Error);
    }

    [Fact]
    public async Task Message_TakesTwentyDifferentEmojis()
    {
        ulong message = await _test.SendAsync(_test.Anna, "x");
        for (int i = 0; i < 20; i++)
        {
            string emoji = char.ConvertFromUtf32(0x1F600 + i);
            Assert.Equal(ErrorCode.Unspecified, (await _test.ReactAsync(_test.Ben, message, emoji)).Error);
        }

        Assert.Equal(ErrorCode.TooMany, (await _test.ReactAsync(_test.Anna, message, "👍")).Error);
        Assert.Equal(ErrorCode.Unspecified, (await _test.ReactAsync(_test.Anna, message, "😀")).Error);
    }

    [Fact]
    public async Task Mentions_OfManyPeopleNeedTheirOwnPermission()
    {
        await _test.SendAsync(_test.Anna, $"Hi <@{_test.Ben}>, and <@999999999> does not exist");
        Assert.Equal(1L, await _test.CountAsync("mentions"));
        Assert.Equal(
            ErrorCode.NotAllowed,
            await _test.Servers.FailAsync(_test.Anna, _test.Write("Listen <@everyone>")));

        ulong role = await _test.Servers.FindRoleAsync(RoleKind.User);
        Assert.Equal(
            ErrorCode.NotAllowed,
            await _test.Servers.FailAsync(_test.Anna, _test.Write($"Listen <@role:{role}>")));
        await _test.SendAsync(_test.Owner, $"Listen <@everyone> and <@role:{role}>");
        Assert.Equal(3L, await _test.CountAsync("mentions"));
    }

    [Fact]
    public async Task Poll_CountsVotesWithoutSayingWhoseTheyAre()
    {
        ulong message = await _test.SendAsync(_test.Owner, "Pizza?", poll: Poll("Yes", "No", "Maybe"));

        Assert.Equal(ErrorCode.Unspecified, await VoteAsync(_test.Anna, message, 0));
        Assert.Equal(ErrorCode.Unspecified, await VoteAsync(_test.Ben, message, 0));
        Assert.Equal(ErrorCode.Unspecified, await VoteAsync(_test.Ben, message, 2));
        Assert.Equal(ErrorCode.InvalidRequest, await VoteAsync(_test.Ben, message, 0, 1));
        Assert.Equal(ErrorCode.InvalidRequest, await VoteAsync(_test.Ben, message, 3));

        Message read = await _test.ReadAsync(_test.Ben, message);
        Assert.Equal([("Yes", 1u), ("No", 0u), ("Maybe", 1u)], read.Poll.Options.Select(one => (one.Text, one.Votes)));
        Assert.Equal(2u, read.Poll.VoterCount);
        Assert.Equal([2u], read.OwnMarks.Votes);

        await VoteAsync(_test.Ben, message);
        Assert.Equal(1u, (await _test.ReadAsync(_test.Ben, message)).Poll.VoterCount);
    }

    [Fact]
    public async Task Poll_TakesSeveralAnswersIfItSaysSo()
    {
        NewPoll poll = Poll("Mon", "Tue", "Wed");
        poll.AllowsSeveral = true;
        ulong message = await _test.SendAsync(_test.Owner, "When?", poll: poll);

        Assert.Equal(ErrorCode.Unspecified, await VoteAsync(_test.Ben, message, 0, 2, 2));

        Poll read = (await _test.ReadAsync(_test.Ben, message)).Poll;
        Assert.Equal([1u, 0u, 1u], read.Options.Select(option => option.Votes));
        Assert.Equal(1u, read.VoterCount);
    }

    [Fact]
    public async Task ClosedPoll_TakesNoMoreVotes()
    {
        NewPoll quick = Poll("Yes", "No");
        quick.OpenSeconds = 60;
        ulong timed = await _test.SendAsync(_test.Owner, "Quick", poll: quick);
        ulong open = await _test.SendAsync(_test.Owner, "Slow", poll: Poll("Yes", "No"));

        Assert.Equal(ErrorCode.NotAllowed, await CloseAsync(_test.Anna, open));
        Assert.Equal(ErrorCode.Unspecified, await CloseAsync(_test.Owner, open));
        Assert.Equal(ErrorCode.PollClosed, await VoteAsync(_test.Anna, open, 0));

        Assert.Equal(ErrorCode.Unspecified, await VoteAsync(_test.Anna, timed, 0));
        _test.Servers.Accounts.Clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal(ErrorCode.PollClosed, await VoteAsync(_test.Ben, timed, 0));
        Assert.Equal(ErrorCode.NotAllowed, (await _test.EditAsync(_test.Owner, timed, "Another question")).Error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    public async Task Poll_WithTooFewOrTooManyOptions_IsRefused(int count)
    {
        NewPoll poll = Poll([.. Enumerable.Range(0, count).Select(number => $"{number}")]);

        Assert.Equal(
            ErrorCode.InvalidRequest,
            await _test.Servers.FailAsync(_test.Owner, _test.Write("x", poll: poll)));
    }

    [Fact]
    public async Task Poll_ThatShowsItsVoters_NamesThemForEachOption()
    {
        NewPoll poll = Poll("Mon", "Tue");
        poll.ShowsVoters = true;
        poll.AllowsSeveral = true;
        ulong message = await _test.SendAsync(_test.Anna, "When?", poll: poll);

        // People know it before they vote.
        Assert.True((await _test.ReadAsync(_test.Ben, message)).Poll.ShowsVoters);
        await VoteAsync(_test.Ben, message, 0, 1);
        await VoteAsync(_test.Owner, message, 1);

        ulong[] expected = [(ulong)_test.Ben.Value, (ulong)_test.Owner.Value];
        Assert.Equal([(ulong)_test.Ben.Value], (await ListVotersAsync(_test.Anna, message, 0)).AccountList.AccountIds);
        AccountList both = (await ListVotersAsync(_test.Anna, message, 1)).AccountList;
        Assert.Equal(expected.Order(), both.AccountIds);
        Assert.False(both.HasMore);
        Assert.Equal(
            [expected.Max()],
            (await ListVotersAsync(_test.Anna, message, 1, after: expected.Min())).AccountList.AccountIds);
        Assert.Equal(ErrorCode.InvalidRequest, (await ListVotersAsync(_test.Anna, message, 2)).Error);

        await VoteAsync(_test.Ben, message);
        Assert.Empty((await ListVotersAsync(_test.Anna, message, 0)).AccountList.AccountIds);
    }

    [Fact]
    public async Task Poll_ThatIsSecret_ShowsItsVotersToNobody()
    {
        ulong message = await _test.SendAsync(_test.Anna, "Pizza?", poll: Poll("Yes", "No"));
        await VoteAsync(_test.Ben, message, 0);

        Assert.False((await _test.ReadAsync(_test.Ben, message)).Poll.ShowsVoters);
        foreach (AccountId account in (AccountId[])[_test.Anna, _test.Ben, _test.Owner])
        {
            Assert.Equal(ErrorCode.NotAllowed, (await ListVotersAsync(account, message, 0)).Error);
        }

        ulong noPoll = await _test.SendAsync(_test.Anna, "Hello");
        Assert.Equal(ErrorCode.NotFound, (await ListVotersAsync(_test.Anna, noPoll, 0)).Error);
    }

    private static NewPoll Poll(params string[] options)
    {
        return new NewPoll { Options = { options } };
    }

    private async Task<ErrorCode> VoteAsync(AccountId account, ulong message, params uint[] options)
    {
        var vote = new VoteRequest { MessageId = message, Options = { options } };
        return (await _test.Servers.AskAsync(account, new Request { Vote = vote })).Error;
    }

    private Task<Reply> ListVotersAsync(AccountId reader, ulong message, uint option, ulong after = 0)
    {
        var list = new ListVotersRequest { MessageId = message, Option = option, AfterAccountId = after };
        return _test.Servers.AskAsync(reader, new Request { ListVoters = list });
    }

    private async Task<ErrorCode> CloseAsync(AccountId account, ulong message)
    {
        var close = new ClosePollRequest { MessageId = message };
        return (await _test.Servers.AskAsync(account, new Request { ClosePoll = close })).Error;
    }
}
