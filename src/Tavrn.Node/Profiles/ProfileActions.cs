using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Profiles;

/// <summary>What people do with their own profile, and how others see it.</summary>
internal static class ProfileActions
{
    /// <summary>Changes what someone tells about themselves.</summary>
    public static Reply ChangeAbout(SqliteConnection connection, AccountId account, ChangeAboutRequest request)
    {
        string? about = EnteredText.TidyText(request.About, ProfileRules.LongestAbout);
        ServerContext.Require(about is not null, ErrorCode.InvalidText);
        ProfileStore.SetAbout(connection, account, about!);

        // Others load it when they open the profile, so only the own devices have to know.
        EventLog.Add(connection, EventKind.AccountChanged, account);
        return new Reply();
    }

    /// <summary>Tells everyone who shows the picture of an account that it is another one.</summary>
    public static void AnnouncePicture(SqliteConnection connection, AccountId account)
    {
        EventLog.Add(connection, EventKind.AccountChanged, account);
        Memberships.Announce(connection, account);
    }

    /// <summary>Shows the profile of someone on the same Server.</summary>
    public static Reply Load(ServerContext context, LoadProfileRequest request)
    {
        var account = new AccountId((long)request.AccountId);
        bool isMember = MemberStore.Find(context.Connection, context.Server, account, context.Now) is not null;
        AccountIdentity? identity = isMember ? AccountStore.FindIdentity(context.Connection, account) : null;
        ServerContext.Require(identity is not null, ErrorCode.NotFound);
        var profile = new Profile
        {
            AccountId = (ulong)account.Value,
            Username = identity!.Username,
            About = identity.About,
            PictureId = (ulong)identity.Picture,
        };
        return new Reply { Profile = profile };
    }
}
