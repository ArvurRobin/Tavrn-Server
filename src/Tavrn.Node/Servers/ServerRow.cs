using Tavrn.Node.Accounts;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>
/// What the database knows about a Server itself. Only its rules are missing, because they can be long.
/// </summary>
/// <param name="Number">Names it inside the Node.</param>
/// <param name="Id">Names it for apps.</param>
/// <param name="Name">Part of its address.</param>
/// <param name="DisplayName">What people see.</param>
/// <param name="JoinMode">How people get in.</param>
/// <param name="IsListed">Whether everyone on the Node can find it.</param>
/// <param name="Owner">Whom it belongs to.</param>
/// <param name="SuspensionReason">Why a Node Admin has closed it, or nothing if it is open.</param>
/// <param name="DeletedAt">In milliseconds since 1970, UTC, or nothing if it is not deleted.</param>
/// <param name="IsDeletedByNodeAdmin">Whether only a Node Admin can restore it.</param>
/// <param name="Description">What it is about.</param>
/// <param name="Icon">The ID of its picture, or 0.</param>
internal sealed record ServerRow(
    ServerNumber Number,
    ServerId Id,
    string Name,
    string DisplayName,
    JoinMode JoinMode,
    bool IsListed,
    AccountId Owner,
    string? SuspensionReason,
    long? DeletedAt,
    bool IsDeletedByNodeAdmin,
    string Description,
    long Icon)
{
    public bool IsSuspended => SuspensionReason is not null;

    public bool IsDeleted => DeletedAt is not null;

    /// <summary>
    /// Tells whether the time in the archive is over. Parts of the Server can already be gone then, so nobody can
    /// restore it.
    /// </summary>
    public bool IsExpired(DateTimeOffset now)
    {
        return DeletedAt <= (now - ServerMessages.ArchiveTime).ToUnixTimeMilliseconds();
    }
}
