using System.Globalization;
using Google.Protobuf;
using Tavrn.Client;
using Tavrn.Protocol.Messages;

namespace Tavrn.TestClient;

/// <summary>
/// Carries out everything about Servers. The user types names, and the client finds the IDs that the Node needs.
/// </summary>
internal sealed class ServerCommands
{
    public const string Help = """
        servers                      Lists the Servers that everyone on the Node can find.
        create <name> <how>          Creates a Server. People get in by: open, invite or application.
        join <name> [message]        Joins a listed Server and accepts its rules, or applies for it.
        invitation <code>            Joins with an invitation and accepts the rules.
        use <name>                   Chooses the Server that all commands below are about.

        show                         Shows the Server, its channels, roles and groups, and what you may do.
        members, bans, log           Lists them.
        settings                     Lists the settings.
        set <setting> <number>       Changes a setting.
        open, invite-only, apply     Chooses how people get in.
        rules <text>                 Changes the rules.
        describe <text>              Changes what strangers read about the Server.
        invite <hours>               Creates an invitation.
        applications                 Lists who wants to join.
        accept <user>, refuse <user>

        channel <name>, voice <name>, forum <name>, delete-channel <name>
        category <name>, delete-category <name>
        move <channel> [category]    Puts a channel into a category, or out of it.
        slow <channel> <seconds>     Lets members wait between two messages.
        tags <forum> <tag> <tag>     Sets what posts can be marked with. Tags that are missing are removed.
        role <name> <levels>         Creates a role, for example: role helper Messages=2 Channels=1
        group <name> <levels>        Creates a group.
        color <role> <color>         The color is written like FF8800. 0 is the normal one.
        delete-role <name>, delete-group <name>
        give <user> <role>
        add <user> <group>, take <user> <group>
        rule <channel> role|group|user <name> <levels>
                                     Sets what counts only in this channel. Without levels, the rule is removed.
        category-rule <category> role|group|user <name> <levels>
                                     The same for all channels of a category.

        time-out <user> <seconds> <reason>
        remove <user> <reason>, ban <user> <reason>, unban <user>
        hand-over <user>, delete, restore
        leave [nothing]              Leaves the Server. With "nothing", your messages there are deleted.
        """;

    private readonly NodeClient _client;
    private readonly JoinedServers _servers;

    public ServerCommands(NodeClient client, JoinedServers servers)
    {
        _client = client;
        _servers = servers;
    }

    /// <returns>False if there is no such command.</returns>
    /// <exception cref="UnknownNameException">The user has named something that does not exist.</exception>
    public async Task<bool> TryRunAsync(string[] words, CancellationToken stop)
    {
        switch (words)
        {
            case ["servers"]:
                Answers.Show(await ReadAsync(new Request { ListServers = new ListServersRequest() }, stop));
                return true;

            case ["create", string name, string how]:
                await CreateAsync(name, ParseJoinMode(how), stop);
                return true;

            case ["join", string name, .. string[] message]:
                await JoinAsync(name, string.Join(' ', message), stop);
                return true;

            case ["invitation", string code]:
                var join = new JoinServerRequest { InviteCode = code, AcceptsRules = true };
                await ChangeAsync(new Request { JoinServer = join }, stop);
                return true;

            case ["use", string name]:
                Console.WriteLine(_servers.TryChoose(name) ? "Done." : "You have not joined such a Server.");
                return true;

            case ["show"]:
                Answers.Show(await LoadAsync(stop));
                return true;

            case ["members"]:
                Answers.Show((await ListMembersAsync(stop)).Members, (await LoadAsync(stop)).Roles);
                return true;
        }

        if (await CreateRequestAsync(words, stop) is not Request request)
        {
            return false;
        }

        await ChangeAsync(request, stop);
        return true;
    }

    private static JoinMode ParseJoinMode(string how)
    {
        return how switch
        {
            "open" => JoinMode.Open,
            "application" or "apply" => JoinMode.Application,
            _ => JoinMode.Invite,
        };
    }

    private static List<PermissionLevel> ParseLevels(string[] words)
    {
        var levels = new List<PermissionLevel>(words.Length);
        foreach (string word in words)
        {
            levels.Add(word.Split('=') is [string name, string number]
                && Enum.TryParse(name, ignoreCase: true, out Permission permission)
                && uint.TryParse(number, out uint level)
                ? new PermissionLevel { Permission = permission, Level = level }
                : throw new UnknownNameException($"\"{word}\" is no level. Type for example Messages=2."));
        }

        return levels;
    }

    private static uint ParseNumber(string word)
    {
        return uint.TryParse(word, out uint number)
            ? number
            : throw new UnknownNameException($"\"{word}\" is no number.");
    }

    /// <summary>Translates the commands that are answered with a single request.</summary>
    private async Task<Request?> CreateRequestAsync(string[] words, CancellationToken stop)
    {
        return words switch
        {
            ["bans"] => new Request { ListBans = new ListBansRequest() },
            ["log"] => new Request { ReadActionLog = new ReadActionLogRequest() },
            ["settings"] => new Request { ReadSettings = new ReadSettingsRequest() },
            ["set", string name, string value] => ChangeSetting(name, ParseNumber(value)),
            ["open"] or ["invite-only"] or ["apply"] =>
                await ChangeServerAsync(server => server.JoinMode = ParseJoinMode(words[0]), stop),
            ["rules", .. string[] text] =>
                await ChangeServerAsync(server => server.Rules = string.Join(' ', text), stop),
            ["describe", .. string[] text] =>
                await ChangeServerAsync(server => server.Description = string.Join(' ', text), stop),
            ["leave"] or ["leave", "nothing"] => new Request
            {
                LeaveServer = new LeaveServerRequest { DeletesMessages = words.Length > 1 },
            },
            ["delete"] => new Request { DeleteServer = new DeleteServerRequest() },
            ["restore"] => new Request { RestoreServer = new RestoreServerRequest() },
            ["invite", string hours] =>
                new Request { CreateInvite = new CreateInviteRequest { ValidHours = ParseNumber(hours) } },
            ["applications"] => new Request { ListApplications = new ListApplicationsRequest() },
            ["accept" or "refuse", string user] => await AnswerAsync(user, isApproved: words[0] == "accept", stop),

            ["channel", string name] => CreateChannel(ChannelKind.Text, name),
            ["voice", string name] => CreateChannel(ChannelKind.Voice, name),
            ["forum", string name] => CreateChannel(ChannelKind.Forum, name),
            ["tags", string forum, .. string[] tags] => await SetTagsAsync(forum, tags, stop),
            ["delete-channel", string name] => new Request
            {
                DeleteChannel = new DeleteChannelRequest { ChannelId = await FindChannelAsync(name, stop) },
            },
            ["category", string name] =>
                new Request { CreateCategory = new CreateCategoryRequest { Name = name } },
            ["delete-category", string name] => new Request
            {
                DeleteCategory = new DeleteCategoryRequest { CategoryId = await FindCategoryAsync(name, stop) },
            },
            ["move", string name, .. string[] category] when category.Length <= 1 =>
                await MoveChannelAsync(name, category.FirstOrDefault(), stop),
            ["slow", string name, string seconds] =>
                await ChangeChannelAsync(name, change => change.SlowModeSeconds = ParseNumber(seconds), stop),
            ["color", string role, string color] => await SetColorAsync(role, color, stop),
            ["role", string name, .. string[] levels] =>
                new Request { CreateRole = new CreateRoleRequest { Name = name, Levels = { ParseLevels(levels) } } },
            ["group", string name, .. string[] levels] =>
                new Request { CreateGroup = new CreateGroupRequest { Name = name, Levels = { ParseLevels(levels) } } },
            ["delete-role", string name] =>
                new Request { DeleteRole = new DeleteRoleRequest { RoleId = await FindRoleAsync(name, stop) } },
            ["delete-group", string name] =>
                new Request { DeleteGroup = new DeleteGroupRequest { GroupId = await FindGroupAsync(name, stop) } },
            ["rule", string channel, string kind, string name, .. string[] levels] =>
                await SetRuleAsync(channel, kind, name, ParseLevels(levels), stop),
            ["category-rule", string category, string kind, string name, .. string[] levels] =>
                await SetCategoryRuleAsync(category, kind, name, ParseLevels(levels), stop),

            [string command, string user, .. string[] rest] =>
                await CreateMemberRequestAsync(command, user, rest, stop),
            _ => null,
        };
    }

    private async Task<Request?> CreateMemberRequestAsync(
        string command,
        string user,
        string[] rest,
        CancellationToken stop)
    {
        string reason = string.Join(' ', rest);
        switch (command)
        {
            case "unban":
                Reply bans = await ReadAsync(new Request { ListBans = new ListBansRequest() }, stop);
                Ban? ban = bans.BanList?.Bans.FirstOrDefault(one => IsSame(one.Username, user));
                return new Request { LiftBan = new LiftBanRequest { AccountId = Found(ban, user).AccountId } };

            case "give" when rest is [string role]:
                var give = new SetMemberRoleRequest
                {
                    AccountId = await FindMemberAsync(user, stop),
                    RoleId = await FindRoleAsync(role, stop),
                };
                return new Request { SetMemberRole = give };

            case "add" or "take" when rest is [string group]:
                var membership = new SetGroupMemberRequest
                {
                    AccountId = await FindMemberAsync(user, stop),
                    GroupId = await FindGroupAsync(group, stop),
                    IsMember = command == "add",
                };
                return new Request { SetGroupMember = membership };

            case "time-out" when rest is [string seconds, .. string[] why]:
                var timeOut = new TimeOutMemberRequest
                {
                    AccountId = await FindMemberAsync(user, stop),
                    Seconds = ParseNumber(seconds),
                    Reason = string.Join(' ', why),
                };
                return new Request { TimeOutMember = timeOut };

            case "remove":
                var remove = new RemoveMemberRequest { AccountId = await FindMemberAsync(user, stop), Reason = reason };
                return new Request { RemoveMember = remove };

            case "ban":
                var banning = new BanMemberRequest { AccountId = await FindMemberAsync(user, stop), Reason = reason };
                return new Request { BanMember = banning };

            case "hand-over":
                var handOver = new HandOverServerRequest { NewOwnerId = await FindMemberAsync(user, stop) };
                return new Request { HandOverServer = handOver };

            default:
                return null;
        }
    }

    private async Task CreateAsync(string name, JoinMode mode, CancellationToken stop)
    {
        var create = new CreateServerRequest { Name = name, DisplayName = name, IsListed = true, JoinMode = mode };
        Reply reply = await _client.ChangeAsync(new Request { CreateServer = create }, stop);
        Answers.Show(reply);
        if (reply.ContentCase == Reply.ContentOneofCase.CreatedServerId)
        {
            // The event about it may come a moment later.
            _servers.Add(new Server { ServerId = reply.CreatedServerId, Name = name });
        }
    }

    private async Task JoinAsync(string name, string message, CancellationToken stop)
    {
        // The list begins after a name, so the part before the last letter leads to this one.
        var list = new ListServersRequest { AfterName = name[..^1] };
        Reply listed = await ReadAsync(new Request { ListServers = list }, stop);
        Server? server = listed.ServerList?.Servers.Select(one => one.Server)
            .FirstOrDefault(one => IsSame(one.Name, name));
        var request = new Request
        {
            ServerId = Found(server, name).ServerId,
            JoinServer = new JoinServerRequest { Message = message, AcceptsRules = true },
        };
        Answers.Show(await _client.ChangeAsync(request, stop));
    }

    private static Request ChangeSetting(string name, uint value)
    {
        return Enum.TryParse(name, ignoreCase: true, out ServerSetting setting)
            ? new Request { ChangeSetting = new ChangeSettingRequest { Setting = setting, Value = value } }
            : throw new UnknownNameException($"There is no setting \"{name}\".");
    }

    private static Request CreateChannel(ChannelKind kind, string name)
    {
        return new Request { CreateChannel = new CreateChannelRequest { Kind = kind, Name = name } };
    }

    /// <summary>Tags that exist already keep their ID, so that the posts keep them.</summary>
    private async Task<Request> SetTagsAsync(string forum, string[] names, CancellationToken stop)
    {
        Channel channel = await LoadChannelAsync(forum, stop);
        IEnumerable<ForumTag> tags = names.Select(name => new ForumTag
        {
            TagId = channel.Tags.FirstOrDefault(tag => IsSame(tag.Name, name))?.TagId ?? 0,
            Name = name,
        });
        var request = new SetForumTagsRequest { ChannelId = channel.ChannelId, Tags = { tags } };
        return new Request { SetForumTags = request };
    }

    /// <summary>A change contains everything about the Server, so the rest has to stay as it is.</summary>
    private async Task<Request> ChangeServerAsync(Action<ChangeServerRequest> change, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        var request = new ChangeServerRequest
        {
            Name = loaded.Server.Server.Name,
            DisplayName = loaded.Server.Server.DisplayName,
            IsListed = loaded.Server.Server.IsListed,
            JoinMode = loaded.Server.Server.JoinMode,
            Rules = loaded.Rules,
            Description = loaded.Server.Server.Description,
        };
        change(request);
        return new Request { ChangeServer = request };
    }

    private async Task<Request> AnswerAsync(string user, bool isApproved, CancellationToken stop)
    {
        Reply reply = await ReadAsync(new Request { ListApplications = new ListApplicationsRequest() }, stop);
        Application? application =
            reply.ApplicationList?.Applications.FirstOrDefault(one => IsSame(one.Username, user));
        var answer = new AnswerApplicationRequest
        {
            AccountId = Found(application, user).AccountId,
            IsApproved = isApproved,
        };
        return new Request { AnswerApplication = answer };
    }

    private async Task<Request> SetRuleAsync(
        string channel,
        string kind,
        string name,
        List<PermissionLevel> levels,
        CancellationToken stop)
    {
        var request = new SetChannelRuleRequest
        {
            ChannelId = await FindChannelAsync(channel, stop),
            Rule = await CreateRuleAsync(kind, name, levels, stop),
        };
        return new Request { SetChannelRule = request };
    }

    private async Task<Request> SetCategoryRuleAsync(
        string category,
        string kind,
        string name,
        List<PermissionLevel> levels,
        CancellationToken stop)
    {
        var request = new SetCategoryRuleRequest
        {
            CategoryId = await FindCategoryAsync(category, stop),
            Rule = await CreateRuleAsync(kind, name, levels, stop),
        };
        return new Request { SetCategoryRule = request };
    }

    private async Task<ChannelRule> CreateRuleAsync(
        string kind,
        string name,
        List<PermissionLevel> levels,
        CancellationToken stop)
    {
        var rule = new ChannelRule { Levels = { levels } };
        switch (kind)
        {
            case "role":
                rule.RoleId = await FindRoleAsync(name, stop);
                break;

            case "group":
                rule.GroupId = await FindGroupAsync(name, stop);
                break;

            default:
                rule.AccountId = await FindMemberAsync(name, stop);
                break;
        }

        return rule;
    }

    private async Task<Request> MoveChannelAsync(string channel, string? category, CancellationToken stop)
    {
        ulong target = category is null ? 0 : await FindCategoryAsync(category, stop);
        return await ChangeChannelAsync(channel, change => change.CategoryId = target, stop);
    }

    /// <summary>A change contains everything about the channel, so the rest has to stay as it is.</summary>
    private async Task<Request> ChangeChannelAsync(
        string name,
        Action<ChangeChannelRequest> change,
        CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        Channel channel = Found(loaded.Access?.Channels.FirstOrDefault(one => IsSame(one.Name, name)), name);
        int position = loaded.Access!.Channels
            .Where(one => one.CategoryId == channel.CategoryId)
            .TakeWhile(one => one != channel)
            .Count();
        var request = new ChangeChannelRequest
        {
            ChannelId = channel.ChannelId,
            Name = channel.Name,
            Topic = channel.Topic,
            CategoryId = channel.CategoryId,
            Position = (uint)position,
            SlowModeSeconds = channel.SlowModeSeconds,
        };
        change(request);
        return new Request { ChangeChannel = request };
    }

    private async Task<Request> SetColorAsync(string name, string color, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        List<Role> roles = [.. loaded.Roles.Roles];
        Role role = Found(roles.Find(one => IsSame(Answers.FindName(one), name)), name);

        // The list begins with the highest role and ends with the User role, which has the lowest place.
        var request = new ChangeRoleRequest
        {
            RoleId = role.RoleId,
            Name = role.Name,
            Levels = { role.Levels },
            Rank = (uint)(roles.Count - 1 - roles.IndexOf(role)),
            Color = uint.TryParse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed)
                ? parsed
                : throw new UnknownNameException($"\"{color}\" is no color. Type for example FF8800."),
        };
        return new Request { ChangeRole = request };
    }

    private async Task<ulong> FindCategoryAsync(string name, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        return Found(loaded.Access?.Categories.FirstOrDefault(one => IsSame(one.Name, name)), name).CategoryId;
    }

    /// <summary>Finds a channel of the chosen Server.</summary>
    /// <exception cref="UnknownNameException">There is none with this name.</exception>
    public async Task<ulong> FindChannelAsync(string name, CancellationToken stop)
    {
        return (await LoadChannelAsync(name, stop)).ChannelId;
    }

    /// <summary>Finds the tags of a forum, whose names stand behind each other.</summary>
    /// <exception cref="UnknownNameException">There is none with one of these names.</exception>
    public async Task<IEnumerable<ulong>> FindTagsAsync(ulong forum, string[] names, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        Channel? channel = loaded.Access?.Channels.FirstOrDefault(one => one.ChannelId == forum);
        return names.Select(
            name => Found(channel?.Tags.FirstOrDefault(tag => IsSame(tag.Name, name)), name).TagId);
    }

    private async Task<Channel> LoadChannelAsync(string name, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        return Found(loaded.Access?.Channels.FirstOrDefault(one => IsSame(one.Name, name)), name);
    }

    private async Task<ulong> FindRoleAsync(string name, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        return Found(loaded.Roles?.Roles.FirstOrDefault(one => IsSame(Answers.FindName(one), name)), name).RoleId;
    }

    private async Task<ulong> FindGroupAsync(string name, CancellationToken stop)
    {
        LoadedServer loaded = await LoadAsync(stop);
        return Found(loaded.Roles?.Groups.FirstOrDefault(one => IsSame(one.Name, name)), name).GroupId;
    }

    /// <summary>Finds a member of the chosen Server.</summary>
    /// <exception cref="UnknownNameException">There is none with this name.</exception>
    public async Task<ulong> FindMemberAsync(string name, CancellationToken stop)
    {
        MemberList list = await ListMembersAsync(stop);
        return Found(list.Members.FirstOrDefault(one => IsSame(one.Username, name)), name).AccountId;
    }

    private async Task<MemberList> ListMembersAsync(CancellationToken stop)
    {
        Reply reply = await ReadAsync(new Request { ListMembers = new ListMembersRequest() }, stop);
        return reply.MemberList ?? throw new UnknownNameException($"Refused: {reply.Error}.");
    }

    private async Task<LoadedServer> LoadAsync(CancellationToken stop)
    {
        Reply reply = await ReadAsync(new Request { LoadServer = new LoadServerRequest() }, stop);
        return reply.LoadedServer ?? throw new UnknownNameException($"Refused: {reply.Error}.");
    }

    private Task<Reply> ReadAsync(Request request, CancellationToken stop)
    {
        request.ServerId = _servers.Chosen ?? ByteString.Empty;
        return _client.SendAsync(request, stop);
    }

    private async Task ChangeAsync(Request request, CancellationToken stop)
    {
        request.ServerId = _servers.Chosen ?? ByteString.Empty;
        Answers.Show(await _client.ChangeAsync(request, stop));
    }

    private static bool IsSame(string name, string typed)
    {
        return name.Equals(typed, StringComparison.OrdinalIgnoreCase);
    }

    private static T Found<T>(T? thing, string name)
        where T : class
    {
        return thing ?? throw new UnknownNameException($"There is no \"{name}\".");
    }
}
