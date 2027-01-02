namespace Tavrn.Node.Accounts;

/// <summary>What the apps of an account show about it.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="Username">Its current name.</param>
/// <param name="IsNodeAdmin">Whether the account runs the Node.</param>
/// <param name="HidesOnlineStatus">Whether it looks offline to others.</param>
/// <param name="About">What the person has written into the profile.</param>
/// <param name="Picture">The ID of the profile picture, or 0.</param>
internal sealed record AccountIdentity(
    AccountId Id,
    string Username,
    bool IsNodeAdmin,
    bool HidesOnlineStatus = false,
    string About = "",
    long Picture = 0);
