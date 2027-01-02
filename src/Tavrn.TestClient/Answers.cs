using Tavrn.Protocol.Messages;

namespace Tavrn.TestClient;

/// <summary>Writes the answers of the Node in a way that people can read.</summary>
internal static class Answers
{
    public static void Show(Reply reply)
    {
        if (reply.Error != ErrorCode.Unspecified)
        {
            string wait = reply.WaitSeconds > 0 ? $" Wait {reply.WaitSeconds} seconds." : "";
            Console.WriteLine($"Refused: {reply.Error}.{wait}");
            return;
        }

        switch (reply.ContentCase)
        {
            case Reply.ContentOneofCase.ServerList:
                ShowAll(reply.ServerList.Servers, Describe);
                break;

            case Reply.ContentOneofCase.JoinResult:
                Console.WriteLine(reply.JoinResult.IsWaiting ? "Your application waits for an answer." : "Joined.");
                break;

            case Reply.ContentOneofCase.CreatedInvite:
                Console.WriteLine($"Invitation: {reply.CreatedInvite.Code}");
                break;

            case Reply.ContentOneofCase.ApplicationList:
                ShowAll(reply.ApplicationList.Applications, one => $"{one.Username}: {one.Message}");
                break;

            case Reply.ContentOneofCase.SettingList:
                ShowAll(
                    reply.SettingList.Settings,
                    one => $"{one.Setting}: {one.Value} (allowed: {one.Lowest} to {one.Highest})");
                break;

            case Reply.ContentOneofCase.BanList:
                ShowAll(reply.BanList.Bans, one => $"{one.Username}: {one.Reason}");
                break;

            case Reply.ContentOneofCase.ActionLog:
                ShowAll(reply.ActionLog.Entries, Describe);
                break;

            default:
                Console.WriteLine("Done.");
                break;
        }
    }

    /// <summary>Shows the channels of a Server, what the user may do there, and its roles and groups.</summary>
    public static void Show(LoadedServer loaded)
    {
        Console.WriteLine($"{loaded.Server.Server.DisplayName} ({loaded.Server.Server.Name})");
        if (loaded.Server.IsSuspended)
        {
            Console.WriteLine($"Suspended. {loaded.Server.SuspensionReason}".TrimEnd());
            return;
        }

        string icon = loaded.Server.Server.IconId == 0 ? "" : $" (icon {loaded.Server.Server.IconId})";
        if (loaded.Server.Server.Description + icon != "")
        {
            Console.WriteLine($"About: {loaded.Server.Server.Description}{icon}");
        }

        foreach (NotificationSetting setting in loaded.Server.Notifications)
        {
            string name = loaded.Access.Channels.FirstOrDefault(one => one.ChannelId == setting.ChannelId)?.Name
                ?? "the Server";
            Console.WriteLine($"Notifications of {name}: {setting.Level}{(setting.MutedUntilMs > 0 ? ", muted" : "")}");
        }

        if (loaded.Rules != "")
        {
            Console.WriteLine($"Rules: {loaded.Rules}");
        }

        Console.WriteLine($"You may: {Describe(loaded.Access.Levels)}");
        foreach (Channel channel in loaded.Access.Channels)
        {
            string thumbnail = channel.ThumbnailId == 0 ? "" : $" (thumbnail {channel.ThumbnailId})";
            string tags = channel.Tags.Count == 0
                ? ""
                : $" (tags {string.Join(", ", channel.Tags.Select(tag => $"{tag.Name} {tag.TagId}"))})";
            string slow = channel.SlowModeSeconds == 0 ? "" : $" (slow mode {channel.SlowModeSeconds} s)";
            Console.WriteLine($"  {channel.Kind} {channel.Name}: {Describe(channel.Levels)}{thumbnail}{slow}{tags}");
        }

        foreach (Role role in loaded.Roles.Roles)
        {
            string color = role.Color == 0 ? "" : $" (color {role.Color:X6})";
            Console.WriteLine($"  Role {FindName(role)}: {Describe(role.Levels)}{color}");
        }

        foreach (Group group in loaded.Roles.Groups)
        {
            Console.WriteLine($"  Group {group.Name}: {Describe(group.Levels)}");
        }
    }

    public static void Show(IEnumerable<Member> members, RoleList roles)
    {
        foreach (Member member in members)
        {
            // Just deleted roles can still appear for a moment.
            Role? role = roles.Roles.FirstOrDefault(one => one.RoleId == member.RoleId);
            IEnumerable<string> groups = roles.Groups
                .Where(group => member.GroupIds.Contains(group.GroupId))
                .Select(group => group.Name);
            string words = string.Join(", ", groups.Prepend(role is null ? "unknown role" : FindName(role)));
            Console.WriteLine($"{member.Username}: {words}{(member.TimedOutUntilMs > 0 ? " (time-out)" : "")}");
        }
    }

    /// <summary>The built-in roles have no name of their own, so that apps can translate them.</summary>
    public static string FindName(Role role)
    {
        return role.Kind == RoleKind.Custom ? role.Name : role.Kind.ToString();
    }

    public static void ShowAll<T>(IReadOnlyCollection<T> entries, Func<T, string> describe)
    {
        Console.WriteLine(entries.Count == 0 ? "Nothing." : string.Join('\n', entries.Select(describe)));
    }

    private static string Describe(ListedServer listed)
    {
        string state = listed.IsMember ? ", joined" : listed.HasApplied ? ", applied" : "";
        return $"{listed.Server.Name}: {listed.Server.JoinMode}, {listed.MemberCount} members{state}";
    }

    private static string Describe(LogEntry entry)
    {
        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)entry.HappenedAtMs);
        string what = $"{entry.Action} {entry.AccountName} {entry.Subject}".TrimEnd();
        string reason = entry.Reason == "" ? "" : $" ({entry.Reason})";
        return $"{time.LocalDateTime:g} {entry.ActorName}: {what}{reason}";
    }

    private static string Describe(IEnumerable<PermissionLevel> levels)
    {
        return string.Join(' ', levels.Select(level => $"{level.Permission}={level.Level}"));
    }
}
