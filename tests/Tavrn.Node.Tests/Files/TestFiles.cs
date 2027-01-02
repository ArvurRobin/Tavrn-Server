using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tavrn.Node.Accounts;
using Tavrn.Node.Files;
using Tavrn.Node.Servers;
using Tavrn.Node.Tests.Accounts;
using Tavrn.Node.Tests.Chat;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Xunit;

namespace Tavrn.Node.Tests.Files;

/// <summary>The Server "Tavern" whose members exchange files, without a network in between.</summary>
internal sealed class TestFiles : IAsyncDisposable
{
    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    /// <param name="chat">Shared with another helper, or nothing to get a new one.</param>
    public TestFiles(TestChat? chat = null)
    {
        Chat = chat ?? new TestChat();
    }

    public TestChat Chat { get; }

    public TestAccounts Accounts => Chat.Servers.Accounts;

    public RunningUploads Running { get; } = new();

    public UploadReceiver Receiver { get; private set; } = null!;

    public FileDownloads Downloads { get; private set; } = null!;

    public FileCleaner Cleaner { get; private set; } = null!;

    public async Task OpenAsync()
    {
        await Chat.OpenAsync();
        Attach();
    }

    /// <summary>Begins to work with people who are already there.</summary>
    public void Attach()
    {
        ServerRequests requests = Chat.Servers.Requests;
        Receiver = new UploadReceiver(Accounts.Database, requests, Accounts.Files, Running);
        Downloads = new FileDownloads(requests, Accounts.Database, Accounts.Files, Accounts.Clock);
        Cleaner = new FileCleaner(
            Accounts.Database,
            Accounts.Files,
            Running,
            new NodeDoor(isOpen: true),
            Accounts.Clock,
            NullLogger<FileCleaner>.Instance);
    }

    /// <summary>Returns the ID of a Server in the form that addresses have.</summary>
    public ServerId IdOf(ByteString? server = null)
    {
        Assert.True(ServerId.TryRead((server ?? Chat.Servers.Tavern).Span, out ServerId id));
        return id;
    }

    /// <summary>Announces a file for a message in the channel "general".</summary>
    public async Task<ulong> StartAsync(AccountId author, long size, string name = "notes.txt", ulong channel = 0)
    {
        var start = new StartUploadRequest
        {
            ChannelId = channel == 0 ? Chat.Channel : channel,
            Name = name,
            Size = (ulong)size,
        };
        return (await Chat.Servers.SucceedAsync(author, new Request { StartUpload = start })).CreatedId;
    }

    /// <summary>Announces a picture that will be an item.</summary>
    public async Task<ulong> StartAsync(AccountId author, ItemKind kind, long size, ByteString? server = null)
    {
        var start = new StartUploadRequest { ItemKind = kind, Name = "picture", Size = (ulong)size };
        var request = new Request { ServerId = server ?? Chat.Servers.Tavern, StartUpload = start };
        return (await Chat.Servers.SucceedAsync(author, request)).CreatedId;
    }

    /// <summary>Announces a thumbnail of a channel.</summary>
    public async Task<ulong> StartThumbnailAsync(AccountId author, long size)
    {
        var start = new StartUploadRequest { IsChannelThumbnail = true, Name = "picture", Size = (ulong)size };
        return (await Chat.Servers.SucceedAsync(author, new Request { StartUpload = start })).CreatedId;
    }

    /// <summary>Announces and sends a whole thumbnail of a channel.</summary>
    public async Task<ulong> UploadThumbnailAsync(AccountId author, byte[] picture)
    {
        ulong upload = await StartThumbnailAsync(author, picture.Length);
        Assert.Equal(new ReceivedPart(picture.Length), await SendPartAsync(author, upload, offset: 0, picture));
        return upload;
    }

    /// <summary>Uploads a thumbnail and gives it to a channel.</summary>
    /// <returns>The ID of the thumbnail.</returns>
    public async Task<ulong> AddThumbnailAsync(ulong channel, byte[] picture)
    {
        ulong upload = await UploadThumbnailAsync(Chat.Owner, picture);
        var set = new SetChannelThumbnailRequest { ChannelId = channel, UploadId = upload };
        await Chat.Servers.SucceedAsync(Chat.Owner, new Request { SetChannelThumbnail = set });
        LoadedServer loaded = await Chat.Servers.LoadAsync(Chat.Owner);
        return loaded.Access.Channels.Single(one => one.ChannelId == channel).ThumbnailId;
    }

    /// <summary>Sends a part of a file.</summary>
    public Task<ReceivedPart> SendPartAsync(
        AccountId author,
        ulong upload,
        long offset,
        ReadOnlyMemory<byte> part,
        ByteString? server = null)
    {
        return Receiver.ReceiveAsync(
            author,
            IdOf(server),
            upload,
            offset,
            _ =>
            {
            },
            new MemoryStream(part.ToArray()),
            TestEnd);
    }

    /// <summary>Announces and sends a whole file for a message.</summary>
    public async Task<ulong> UploadAsync(AccountId author, byte[] content, string name = "notes.txt", ulong channel = 0)
    {
        ulong upload = await StartAsync(author, content.Length, name, channel);
        Assert.Equal(new ReceivedPart(content.Length), await SendPartAsync(author, upload, offset: 0, content));
        return upload;
    }

    /// <summary>Uploads a picture and makes it an item.</summary>
    public async Task<ulong> AddItemAsync(
        AccountId author,
        ItemKind kind,
        string name,
        byte[] picture,
        ByteString? server = null)
    {
        ulong upload = await StartAsync(author, kind, picture.Length, server);
        await SendPartAsync(author, upload, offset: 0, picture, server);
        var add = new AddItemRequest { UploadId = upload, Name = name };
        var request = new Request { ServerId = server ?? Chat.Servers.Tavern, AddItem = add };
        return (await Chat.Servers.SucceedAsync(author, request)).CreatedId;
    }

    public Request Write(ulong[] uploads, string text = "", ulong channel = 0, ulong item = 0)
    {
        var send = new SendMessageRequest
        {
            ChannelId = channel == 0 ? Chat.Channel : channel,
            Text = text,
            UploadIds = { uploads },
            ItemId = item,
        };
        return new Request { SendMessage = send };
    }

    /// <summary>Sends a message with files that have arrived.</summary>
    public async Task<ulong> SendAsync(AccountId author, params ulong[] uploads)
    {
        Reply reply = await Chat.Servers.SucceedAsync(author, Write(uploads));
        Accounts.Clock.Now += TimeSpan.FromSeconds(2);
        return reply.CreatedId;
    }

    /// <summary>Downloads a file of a message.</summary>
    public Task<(byte[] Content, HttpResponse Response)> LoadAsync(
        AccountId reader,
        ulong file,
        ByteString? server = null)
    {
        return LoadAsync(context => Downloads.SendFileAsync(context, reader, IdOf(server), file));
    }

    /// <summary>Downloads the picture of an item.</summary>
    public Task<(byte[] Content, HttpResponse Response)> LoadItemAsync(
        AccountId reader,
        ulong item,
        ByteString? server = null)
    {
        return LoadAsync(context => Downloads.SendItemAsync(context, reader, IdOf(server), item));
    }

    /// <summary>Downloads the thumbnail of a channel.</summary>
    public Task<(byte[] Content, HttpResponse Response)> LoadThumbnailAsync(
        AccountId reader,
        ulong thumbnail,
        ByteString? server = null)
    {
        return LoadAsync(context => Downloads.SendThumbnailAsync(context, reader, IdOf(server), thumbnail));
    }

    /// <summary>Returns why a download is refused.</summary>
    public async Task<ErrorCode> FailToLoadAsync(AccountId reader, ulong file, ByteString? server = null)
    {
        return (await Assert.ThrowsAsync<RefusedException>(() => LoadAsync(reader, file, server))).Error;
    }

    /// <summary>Counts the finished files on the disk.</summary>
    public int CountFiles()
    {
        return Accounts.Files.ListContents().Count();
    }

    public async Task<long> ReadStoredBytesAsync()
    {
        Reply reply = await Chat.Servers.SucceedAsync(
            Chat.Owner,
            new Request { ReadSettings = new ReadSettingsRequest() });
        return (long)reply.SettingList.StoredBytes;
    }

    /// <summary>Changes a setting of the Server.</summary>
    public async Task SetAsync(ServerSetting setting, uint value)
    {
        var change = new ChangeSettingRequest { Setting = setting, Value = value };
        await Chat.Servers.SucceedAsync(Chat.Owner, new Request { ChangeSetting = change });
    }

    public async ValueTask DisposeAsync()
    {
        Cleaner?.Dispose();
        await Chat.DisposeAsync();
    }

    /// <summary>Uploads a picture that can become the icon of the Server.</summary>
    public async Task<ulong> UploadIconAsync(byte[] picture)
    {
        var start = new StartUploadRequest { IsServerIcon = true, Name = "picture", Size = (ulong)picture.Length };
        Reply reply = await Chat.Servers.SucceedAsync(Chat.Owner, new Request { StartUpload = start });
        await SendPartAsync(Chat.Owner, reply.CreatedId, offset: 0, picture);
        return reply.CreatedId;
    }

    public async Task SetIconAsync(byte[] picture)
    {
        var set = new SetServerIconRequest { UploadId = await UploadIconAsync(picture) };
        await Chat.Servers.SucceedAsync(Chat.Owner, new Request { SetServerIcon = set });
    }

    /// <summary>Returns what a download writes into its web answer.</summary>
    public static async Task<(byte[] Content, HttpResponse Response)> LoadAsync(Func<HttpContext, Task> load)
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Method = HttpMethods.Get;
        context.Response.Body = body;
        await load(context);
        return (body.ToArray(), context.Response);
    }
}
