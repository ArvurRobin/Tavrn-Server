using Tavrn.Node.Accounts;
using Tavrn.Node.Tests.Files;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Chat;

/// <summary>The search also finds messages by their time, author and files, with or without words.</summary>
public sealed class SearchFilterTests : IAsyncLifetime
{
    private readonly TestFiles _files = new();
    private readonly List<ulong> _times = [];

    private TestChat Chat => _files.Chat;

    private TestServers Servers => _files.Chat.Servers;

    /// <summary>Writes one message on each of five days. The second and the fourth have a file.</summary>
    public async ValueTask InitializeAsync()
    {
        await _files.OpenAsync();
        for (int day = 0; day < 5; day++)
        {
            _times.Add((ulong)Servers.Accounts.Clock.Now.ToUnixTimeMilliseconds());
            AccountId author = day < 3 ? Chat.Anna : Chat.Ben;
            ulong[] uploads = day is 1 or 3 ? [await _files.UploadAsync(author, [1, 2, 3])] : [];
            await Servers.SucceedAsync(author, _files.Write(uploads, $"pizza {day}"));
            Servers.Accounts.Clock.Now += TimeSpan.FromDays(1);
        }
    }

    public ValueTask DisposeAsync()
    {
        return _files.DisposeAsync();
    }

    [Theory]
    [InlineData("pizza")]
    [InlineData("")]
    public async Task Filters_CountTogether(string words)
    {
        ulong anna = (ulong)Chat.Anna.Value;
        await AssertFoundAsync("3 1", new SearchMessagesRequest { Words = words, HasFile = true });
        await AssertFoundAsync("1", new SearchMessagesRequest { Words = words, HasFile = true, AuthorId = anna });
        await AssertFoundAsync("2 1 0", new SearchMessagesRequest { Words = words, AuthorId = anna });
        await AssertFoundAsync("4 3", new SearchMessagesRequest { Words = words, SentFromMs = _times[3] });
        await AssertFoundAsync("1 0", new SearchMessagesRequest { Words = words, SentBeforeMs = _times[2] });
        await AssertFoundAsync(
            "2 1",
            new SearchMessagesRequest { Words = words, SentFromMs = _times[0] + 1, SentBeforeMs = _times[2] + 1 });
        await AssertFoundAsync("", new SearchMessagesRequest { Words = words, SentFromMs = ulong.MaxValue });
    }

    [Fact]
    public async Task SearchWithoutWords_LeavesOutWhatIsHiddenOrDeleted()
    {
        ulong hidden = await Chat.CreateHiddenChannelAsync("secret");
        await Chat.SendAsync(Chat.Owner, "hidden", hidden);
        ulong deleted = await Chat.SendAsync(Chat.Owner, "deleted");
        await Chat.DeleteAsync(Chat.Owner, deleted);
        await Chat.SendAsync(Chat.Owner, "shown");

        var request = new SearchMessagesRequest { SentFromMs = _times[4] };
        Assert.Equal(["shown", "pizza 4"], await SearchAsync(Chat.Anna, request));
        request.ChannelId = hidden;
        Assert.Equal(["hidden"], await SearchAsync(Chat.Owner, request));
    }

    [Fact]
    public async Task TitlesOfPosts_FollowTheTimeButHaveNoFiles()
    {
        (ulong forum, _) = await Servers.CreateForumAsync("talks", []);
        var post = new CreatePostRequest { ChannelId = forum, Title = "Pizza for all", Text = "Yes" };
        await Servers.SucceedAsync(Chat.Ben, new Request { CreatePost = post });

        var request = new SearchMessagesRequest { Words = "pizza", SentFromMs = _times[4] };
        Assert.Equal(["Yes", "pizza 4"], await SearchAsync(Chat.Anna, request));
        request.SentBeforeMs = _times[4] + 1;
        Assert.Equal(["pizza 4"], await SearchAsync(Chat.Anna, request));
        request = new SearchMessagesRequest { Words = "pizza", HasFile = true };
        Assert.Equal(["pizza 3", "pizza 1"], await SearchAsync(Chat.Anna, request));
    }

    [Fact]
    public async Task EditedAndDeletedMessagesWithFiles_AreFoundAsTheyAreNow()
    {
        var request = new SearchMessagesRequest { Words = "pizza", HasFile = true };
        ulong[] found =
        [
            .. (await Servers.SucceedAsync(Chat.Owner, new Request { SearchMessages = request.Clone() }))
                .MessagePage.Messages.Select(message => message.MessageId),
        ];

        await Chat.EditAsync(Chat.Ben, found[0], "pizza and soup");
        await Chat.DeleteAsync(Chat.Anna, found[1]);

        Assert.Equal(["pizza and soup"], await SearchAsync(Chat.Anna, request));
        await Servers.Accounts.RunAsync(
            "INSERT INTO message_search (message_search, rank) VALUES ('integrity-check', 1)",
            TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task SearchForNothing_IsRefused(string words)
    {
        var search = new SearchMessagesRequest { Words = words, ChannelId = Chat.Channel };

        ErrorCode error = await Servers.FailAsync(Chat.Anna, new Request { SearchMessages = search });

        Assert.Equal(ErrorCode.InvalidText, error);
    }

    private async Task AssertFoundAsync(string days, SearchMessagesRequest request)
    {
        IEnumerable<string> expected = days.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(day => $"pizza {day}");
        Assert.Equal(expected, await SearchAsync(Chat.Ben, request));
    }

    private async Task<IEnumerable<string>> SearchAsync(AccountId reader, SearchMessagesRequest request)
    {
        Reply reply = await Servers.SucceedAsync(reader, new Request { SearchMessages = request.Clone() });
        return reply.MessagePage.Messages.Select(message => message.Text);
    }
}
