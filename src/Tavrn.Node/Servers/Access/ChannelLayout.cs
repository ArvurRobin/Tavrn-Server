using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers.Access;

/// <summary>What counts about a channel for permissions.</summary>
/// <param name="Kind">Which permission shows it.</param>
/// <param name="Category">Whose rules it follows, or 0.</param>
internal readonly record struct ChannelLayout(ChannelKind Kind, long Category = 0);
