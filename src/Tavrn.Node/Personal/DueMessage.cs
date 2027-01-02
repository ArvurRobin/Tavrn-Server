using Tavrn.Node.Accounts;
using Tavrn.Protocol;

namespace Tavrn.Node.Personal;

/// <summary>A scheduled message whose time has come.</summary>
/// <param name="Id">Which one.</param>
/// <param name="Server">Where it goes.</param>
/// <param name="Author">Who has written it.</param>
/// <param name="IsAuthorActive">False if the account is suspended or about to be deleted.</param>
internal sealed record DueMessage(long Id, ServerId Server, AccountId Author, bool IsAuthorActive);
