using Tavrn.Client;

namespace Tavrn.TestClient;

/// <summary>Carries out what the user types while the client is connected.</summary>
internal sealed class CommandLoop
{
    private const string Help = $"""
        name <new username> <code>   Changes the username. The code is from the authenticator app, or a backup code.
        drop                         Breaks the connection, to see how the client comes back.
        logout                       Logs this device out and forgets the login.
        quit                         Ends the client. It continues with the first missed event next time.

        {ServerCommands.Help}

        {ChatCommands.Help}

        {FileCommands.Help}

        {PersonalCommands.Help}
        """;

    private readonly NodeChannel _channel;
    private readonly NodeClient _client;
    private readonly ServerCommands _servers;
    private readonly ChatCommands _chat;
    private readonly FileCommands _files;
    private readonly PersonalCommands _personal;
    private readonly string _sessionKey;

    public CommandLoop(NodeChannel channel, NodeClient client, JoinedServers servers, string sessionKey)
    {
        _channel = channel;
        _client = client;
        _servers = new ServerCommands(client, servers);
        _chat = new ChatCommands(client, servers, _servers);
        _files = new FileCommands(channel, client, servers, _chat, _servers, sessionKey);
        _personal = new PersonalCommands(client, servers, _chat, _servers);
        _sessionKey = sessionKey;
    }

    /// <summary>Runs until the user wants to stop.</summary>
    /// <param name="stop">Ends the loop when the client has ended for another reason.</param>
    public async Task RunAsync(CancellationToken stop)
    {
        Console.WriteLine("Type \"help\" to see what you can do.");
        while (true)
        {
            // Reading from the console cannot be cancelled, so it runs on the side.
            string? line = await Task.Run(Console.ReadLine, CancellationToken.None).WaitAsync(stop);
            string[] words = (line ?? "quit").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (words)
            {
                case []:
                    break;

                case ["name", string newUsername, .. string[] code] when code.Length > 0:
                    // Authenticator apps show the code in two halves, and people copy the space with it.
                    await ChangeUsernameAsync(newUsername, string.Concat(code), stop);
                    break;

                case ["drop"]:
                    _client.DropConnection();
                    break;

                case ["logout"]:
                    // The Node then ends the live connection, which also ends this loop.
                    await LogOutAsync(stop);
                    break;

                case ["quit"]:
                    return;

                default:
                    await RunServerCommandAsync(words, stop);
                    break;
            }
        }
    }

    private async Task RunServerCommandAsync(string[] words, CancellationToken stop)
    {
        try
        {
            if (!await _files.TryRunAsync(words, stop)
                && !await _personal.TryRunAsync(words, stop)
                && !await _chat.TryRunAsync(words, stop)
                && !await _servers.TryRunAsync(words, stop))
            {
                Console.WriteLine(Help);
            }
        }
        catch (UnknownNameException error)
        {
            Console.WriteLine(error.Message);
        }
    }

    private async Task ChangeUsernameAsync(string newUsername, string code, CancellationToken stop)
    {
        Answers.Show(await _client.ChangeUsernameAsync(newUsername, code, stop));
    }

    private async Task LogOutAsync(CancellationToken stop)
    {
        try
        {
            bool isLoggedOut = await NodeLogin.LogOutAsync(_channel, _sessionKey, stop);
            Console.WriteLine(isLoggedOut ? "Logged out." : "The Node refused to log this device out.");
        }
        catch (HttpRequestException error)
        {
            Console.WriteLine($"The Node cannot be reached: {error.Message}");
        }
    }
}
