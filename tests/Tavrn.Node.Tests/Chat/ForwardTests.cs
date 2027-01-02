using Google.Protobuf;
using Tavrn.Node.Accounts;
using Tavrn.Node.Tests.Files;
using Tavrn.Node.Tests.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Chat;

/// <summary>Messages are copied into other channels, also into those of other Servers.</summary>
public sealed class ForwardTests : IAsyncLifetime
{
    private readonly TestFiles _files = new();
    private ulong _news;

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    private TestChat Chat => _files.Chat;

    private TestServers Servers => _files.Chat.Servers;

    public async ValueTask InitializeAsync()
    {
        await _files.OpenAsync();
        _news = await Servers.CreateChannelAsync("news");
    }

    public ValueTask DisposeAsync()
    {
        return _files.DisposeAsync();
    }

    [Fact]
    public async Task Copy_NamesItsOriginalAndMentionsNobody()
    {
        string text = $"Look, <@{Chat.Ben.Value}>";
        ulong original = await Chat.SendAsync(Chat.Owner, text);
        ulong sentAt = (await Chat.ReadAsync(Chat.Anna, original)).SentAtMs;

        ulong copy = await ForwardAsync(Chat.Anna, original);

        Message message = Assert.Single((await Chat.LoadAsync(Chat.Ben, _news)).Messages);
        Assert.Equal((copy, text, "Anna"), (message.MessageId, message.Text, message.AuthorName));
        Assert.Equal(
            (sentAt, original, Chat.Channel, 0ul),
            (message.Forwarded.SentAtMs,
                message.Forwarded.MessageId,
                message.Forwarded.ChannelId,
                message.Forwarded.ThreadId));
        Assert.Equal(1, await Chat.CountAsync("mentions"));
        Assert.Null((await Chat.ReadAsync(Chat.Anna, original)).Forwarded);

        // A copy of the copy still leads to the original.
        ulong again = await ForwardAsync(Chat.Ben, copy);
        Assert.Equal(original, (await Chat.LoadAsync(Chat.Ben, _news)).Messages[1].Forwarded.MessageId);
        Assert.Equal(ErrorCode.NotAllowed, (await Chat.EditAsync(Chat.Ben, again, "I never said that")).Error);
    }

    [Fact]
    public async Task Copy_KeepsItsFilesWhenTheOriginalIsDeleted()
    {
        ulong file = await _files.UploadAsync(Chat.Anna, [1, 2, 3], "plan.txt");
        ulong original = await _files.SendAsync(Chat.Anna, file);
        await ForwardAsync(Chat.Ben, original);
        Assert.Equal(6, await _files.ReadStoredBytesAsync());

        await Chat.DeleteAsync(Chat.Anna, original);
        await _files.Cleaner.RunOnceAsync(TestEnd);

        Message copy = Assert.Single((await Chat.LoadAsync(Chat.Ben, _news)).Messages);
        Attachment attachment = Assert.Single(copy.Attachments);
        Assert.Equal("plan.txt", attachment.Name);
        Assert.NotEqual(file, attachment.FileId);
        Assert.Equal([1, 2, 3], (await _files.LoadAsync(Chat.Ben, attachment.FileId)).Content);
        Assert.Equal((3, 1), (await _files.ReadStoredBytesAsync(), _files.CountFiles()));
    }

    [Fact]
    public async Task CopyOnAnotherServer_DoesNotSayWhereItComesFrom()
    {
        ByteString inn = await Servers.CreateServerAsync(Chat.Anna, "Inn");
        ulong file = await _files.UploadAsync(Chat.Ben, [1, 2, 3]);
        ulong original = await _files.SendAsync(Chat.Ben, file);
        var load = new Request { ServerId = inn, LoadServer = new LoadServerRequest() };
        ulong channel = (await Servers.SucceedAsync(Chat.Anna, load)).LoadedServer.Access.Channels[0].ChannelId;
        Request forward = Write(original, channel, Servers.Tavern);
        forward.ServerId = inn;

        ulong copy = (await Servers.SucceedAsync(Chat.Anna, forward)).CreatedId;

        var read = new Request { ServerId = inn, LoadMessages = new LoadMessagesRequest { ChannelId = channel } };
        Message message = (await Servers.SucceedAsync(Chat.Anna, read)).MessagePage.Messages.Single();
        Assert.Equal((copy, 0ul, 0ul), (message.MessageId, message.Forwarded.MessageId, message.Forwarded.ChannelId));
        Assert.NotEqual(0ul, message.Forwarded.SentAtMs);
        Assert.Equal(
            [1, 2, 3],
            (await _files.LoadAsync(Chat.Anna, message.Attachments[0].FileId, inn)).Content);

        // Whoever is not on the Server of the original cannot take anything from there.
        ByteString own = await Servers.CreateServerAsync(Chat.Ben, "Own");
        Request stolen = Write(copy, channel: 0, inn);
        stolen.ServerId = own;
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Chat.Ben, stolen));
    }

    [Fact]
    public async Task Forwarding_NeedsToReadTheOriginalAndToWriteThere()
    {
        ulong hidden = await Chat.CreateHiddenChannelAsync("secret");
        ulong secret = await Chat.SendAsync(Chat.Owner, "secret", hidden);
        ulong original = await Chat.SendAsync(Chat.Owner, "public");
        ulong deleted = await Chat.SendAsync(Chat.Owner, "deleted");
        await Chat.DeleteAsync(Chat.Owner, deleted);
        ulong poll = await Chat.SendAsync(
            Chat.Owner,
            "Pizza?",
            poll: new NewPoll { Options = { "Yes", "No" } });

        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Chat.Anna, Write(secret, _news)));
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Chat.Anna, Write(deleted, _news)));
        Assert.Equal(ErrorCode.NotFound, await Servers.FailAsync(Chat.Anna, Write(original, hidden)));
        Assert.Equal(ErrorCode.InvalidRequest, await Servers.FailAsync(Chat.Anna, Write(poll, _news)));

        var rule = new ChannelRule
        {
            AccountId = (ulong)Chat.Anna.Value,
            Levels = { TestServers.Level(Permission.Messages, PermissionLevels.MessagesRead) },
        };
        await Servers.SetRuleAsync(_news, rule);
        Assert.Equal(ErrorCode.NotAllowed, await Servers.FailAsync(Chat.Anna, Write(original, _news)));
    }

    [Fact]
    public async Task ForwardingFiles_NeedsThePermissionAndTheStorageForThem()
    {
        ulong original = await _files.SendAsync(Chat.Owner, await _files.UploadAsync(Chat.Owner, new byte[600_000]));
        var rule = new ChannelRule
        {
            AccountId = (ulong)Chat.Anna.Value,
            Levels = { TestServers.Level(Permission.Files, level: 0) },
        };
        await Servers.SetRuleAsync(_news, rule);
        Assert.Equal(ErrorCode.NotAllowed, await Servers.FailAsync(Chat.Anna, Write(original, _news)));

        await _files.SetAsync(ServerSetting.StorageMegabytes, 1);
        Assert.Equal(ErrorCode.StorageFull, await Servers.FailAsync(Chat.Ben, Write(original, _news)));
    }

    private async Task<ulong> ForwardAsync(AccountId account, ulong message)
    {
        ulong copy = (await Servers.SucceedAsync(account, Write(message, _news))).CreatedId;
        Servers.Accounts.Clock.Now += TimeSpan.FromSeconds(2);
        return copy;
    }

    private static Request Write(ulong message, ulong channel, ByteString? source = null)
    {
        var forward = new ForwardMessageRequest
        {
            ChannelId = channel,
            SourceMessageId = message,
            SourceServerId = source ?? ByteString.Empty,
        };
        return new Request { ForwardMessage = forward };
    }
}
