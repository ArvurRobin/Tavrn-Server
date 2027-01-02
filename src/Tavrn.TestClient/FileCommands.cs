using Google.Protobuf;
using Tavrn.Client;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.TestClient;

/// <summary>Carries out everything about files, stickers, GIFs and custom emojis on the chosen Server.</summary>
internal sealed class FileCommands
{
    public const string Help = """
        send <path> [text]           Sends a file to the chosen channel.
        save <file> <path>           Saves a file of a message. Messages show the numbers of their files.
        add sticker|gif|emoji <name> <path>
        items sticker|gif|emoji [foreign]
                                     Lists them, or those of other Servers that were used here.
        show-item <item>             Sends a sticker or GIF. An emoji belongs into a text: <:name:item>
        save-item <item> <path>      Saves the picture.
        remove-item <item>
        hide-item <item>, unhide-item <item>
                                     For those of other Servers.
        thumbnail <channel> <path>   Gives the channel a picture. Without a path, it is removed.
        save-thumbnail <thumbnail> <path>
        icon [path]                  Gives the Server a picture, or removes it.
        save-icon <icon> <path>
        picture [path]               Gives your profile a picture, or removes it.
        save-picture <picture> <path>
        export <path> <code>         Saves everything on the Server as a ZIP file. Only for Admins.
        """;

    private readonly NodeChannel _channel;
    private readonly NodeClient _client;
    private readonly JoinedServers _servers;
    private readonly ChatCommands _chat;
    private readonly ServerCommands _names;
    private readonly string _sessionKey;

    /// <param name="channel">The way to the Node.</param>
    /// <param name="client">The live connection.</param>
    /// <param name="servers">Knows the chosen Server.</param>
    /// <param name="chat">Knows the chosen channel.</param>
    /// <param name="names">Finds the channel that belongs to a name.</param>
    /// <param name="sessionKey">From the login.</param>
    public FileCommands(
        NodeChannel channel,
        NodeClient client,
        JoinedServers servers,
        ChatCommands chat,
        ServerCommands names,
        string sessionKey)
    {
        _channel = channel;
        _client = client;
        _servers = servers;
        _chat = chat;
        _names = names;
        _sessionKey = sessionKey;
    }

    /// <returns>False if there is no such command.</returns>
    /// <exception cref="UnknownNameException">The user has named something that does not exist.</exception>
    public async Task<bool> TryRunAsync(string[] words, CancellationToken stop)
    {
        try
        {
            return await TryRunUnguardedAsync(words, stop);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            Console.WriteLine($"It did not work: {error.Message}");
            return true;
        }
    }

    private async Task<bool> TryRunUnguardedAsync(string[] words, CancellationToken stop)
    {
        switch (words)
        {
            case ["send", string path, .. string[] text]:
                await SendAsync(path, string.Join(' ', text), stop);
                return true;

            case ["save", string file, string path]:
                await SaveAsync(FileRules.PathOf(GetServer(), ChatCommands.ParseNumber(file)), path, stop);
                return true;

            case ["save-item", string item, string path]:
                await SaveAsync(FileRules.PathOfItem(GetServer(), ChatCommands.ParseNumber(item)), path, stop);
                return true;

            case ["thumbnail", string channel, .. string[] path] when path.Length <= 1:
                await SetThumbnailAsync(channel, path.FirstOrDefault(), stop);
                return true;

            case ["save-thumbnail", string thumbnail, string path]:
                string address = FileRules.PathOfThumbnail(GetServer(), ChatCommands.ParseNumber(thumbnail));
                await SaveAsync(address, path, stop);
                return true;

            case ["icon", .. string[] path] when path.Length <= 1:
                await SetIconAsync(path.FirstOrDefault(), stop);
                return true;

            case ["save-icon", string icon, string path]:
                await SaveAsync(FileRules.PathOfIcon(GetServer(), ChatCommands.ParseNumber(icon)), path, stop);
                return true;

            case ["picture", .. string[] path] when path.Length <= 1:
                await SetPictureAsync(path.FirstOrDefault(), stop);
                return true;

            case ["save-picture", string picture, string path]:
                await SaveAsync(FileRules.PathOfPicture(GetServer(), ChatCommands.ParseNumber(picture)), path, stop);
                return true;

            case ["add", "sticker" or "gif" or "emoji", string name, string path]:
                await AddItemAsync(ParseKind(words[1]), name, path, stop);
                return true;

            case ["export", string path, .. string[] code] when code.Length > 0:
                await ExportAsync(path, string.Concat(code), stop);
                return true;
        }

        if (CreateRequest(words) is not Request request)
        {
            return false;
        }

        ChatAnswers.Show(await AskAsync(request, stop));
        return true;
    }

    private static ItemKind ParseKind(string word)
    {
        return Enum.Parse<ItemKind>(word, ignoreCase: true);
    }

    private Request? CreateRequest(string[] words)
    {
        return words switch
        {
            ["items", "sticker" or "gif" or "emoji", .. string[] rest] => new Request
            {
                ListItems = new ListItemsRequest { Kind = ParseKind(words[1]), IsForeign = rest is ["foreign"] },
            },
            ["show-item", string item] => _chat.Send("", item: ChatCommands.ParseNumber(item)),
            ["remove-item", string item] =>
                new Request { RemoveItem = new RemoveItemRequest { ItemId = ChatCommands.ParseNumber(item) } },
            ["hide-item" or "unhide-item", string item] => new Request
            {
                HideForeignItem = new HideForeignItemRequest
                {
                    ItemId = ChatCommands.ParseNumber(item),
                    IsHidden = words[0] == "hide-item",
                },
            },
            _ => null,
        };
    }

    private async Task SendAsync(string path, string text, CancellationToken stop)
    {
        Request message = _chat.Send(text);
        var start = new StartUploadRequest { ChannelId = message.SendMessage.ChannelId };
        if (await UploadAsync(start, path, stop) is ulong upload)
        {
            message.SendMessage.UploadIds.Add(upload);
            ChatAnswers.Show(await AskAsync(message, stop));
        }
    }

    private async Task AddItemAsync(ItemKind kind, string name, string path, CancellationToken stop)
    {
        if (await UploadAsync(new StartUploadRequest { ItemKind = kind }, path, stop) is ulong upload)
        {
            var add = new AddItemRequest { UploadId = upload, Name = name };
            ChatAnswers.Show(await AskAsync(new Request { AddItem = add }, stop));
        }
    }

    private async Task SetThumbnailAsync(string channel, string? path, CancellationToken stop)
    {
        var set = new SetChannelThumbnailRequest { ChannelId = await _names.FindChannelAsync(channel, stop) };
        if (path is not null)
        {
            if (await UploadAsync(new StartUploadRequest { IsChannelThumbnail = true }, path, stop) is not ulong upload)
            {
                return;
            }

            set.UploadId = upload;
        }

        ChatAnswers.Show(await AskAsync(new Request { SetChannelThumbnail = set }, stop));
    }

    private async Task SetIconAsync(string? path, CancellationToken stop)
    {
        var set = new SetServerIconRequest();
        if (path is not null)
        {
            if (await UploadAsync(new StartUploadRequest { IsServerIcon = true }, path, stop) is not ulong upload)
            {
                return;
            }

            set.UploadId = upload;
        }

        ChatAnswers.Show(await AskAsync(new Request { SetServerIcon = set }, stop));
    }

    private async Task SetPictureAsync(string? path, CancellationToken stop)
    {
        // An empty array would become a picture without content, and not none.
        ReadOnlyMemory<byte>? picture = null;
        if (path is not null)
        {
            picture = await File.ReadAllBytesAsync(path, stop);
        }

        ErrorCode error = await NodeFiles.SetPictureAsync(_channel, _sessionKey, picture, stop);
        Console.WriteLine(error == ErrorCode.Unspecified ? "Done." : $"Refused: {error}.");
    }

    /// <returns>Nothing if the Node does not take the file. The user has seen the reason then.</returns>
    private async Task<ulong?> UploadAsync(StartUploadRequest start, string path, CancellationToken stop)
    {
        await using FileStream file = File.OpenRead(path);
        start.Name = Path.GetFileName(path);
        start.Size = (ulong)file.Length;
        Reply reply = await AskAsync(new Request { StartUpload = start }, stop);
        if (reply.Error != ErrorCode.Unspecified)
        {
            Answers.Show(reply);
            return null;
        }

        ulong upload = reply.CreatedId;
        ErrorCode error = await NodeFiles.UploadAsync(_channel, _sessionKey, GetServer(), upload, file, stop);
        if (error != ErrorCode.Unspecified)
        {
            Console.WriteLine($"Refused: {error}.");
            return null;
        }

        return upload;
    }

    private async Task SaveAsync(string address, string path, CancellationToken stop)
    {
        await WriteAsync(
            path,
            target => NodeFiles.DownloadAsync(_channel, _sessionKey, address, target, offset: 0, stop),
            stop);
    }

    private async Task ExportAsync(string path, string code, CancellationToken stop)
    {
        await WriteAsync(
            path,
            target => NodeFiles.ExportServerAsync(_channel, _sessionKey, GetServer(), code, target, stop),
            stop);
    }

    /// <summary>Writes into a new file, which goes away again if the Node refuses.</summary>
    private static async Task WriteAsync(string path, Func<Stream, Task<ErrorCode>> load, CancellationToken stop)
    {
        ErrorCode error;
        await using (var target = new FileStream(path, FileMode.CreateNew))
        {
            error = await load(target);
            await target.FlushAsync(stop);
        }

        if (error == ErrorCode.Unspecified)
        {
            Console.WriteLine($"Saved as {path}.");
            return;
        }

        File.Delete(path);
        Console.WriteLine($"Refused: {error}.");
    }

    private Task<Reply> AskAsync(Request request, CancellationToken stop)
    {
        request.ServerId = _servers.Chosen ?? ByteString.Empty;
        return _client.ChangeAsync(request, stop);
    }

    private ServerId GetServer()
    {
        return _servers.Chosen is ByteString chosen && ServerId.TryRead(chosen.Span, out ServerId server)
            ? server
            : throw new UnknownNameException("Choose a Server first.");
    }
}
