using Tavrn.Node.Chat;
using Tavrn.Node.Files;
using Tavrn.Node.Presence;
using Tavrn.Node.Servers.Access;

namespace Tavrn.Node.Servers;

/// <summary>The parts of the Node that answering a request can need, and that keep something in memory.</summary>
/// <param name="Permissions">What each member may do.</param>
/// <param name="Limits">How many messages people and Servers have sent lately.</param>
/// <param name="SlowMode">Who has to wait before sending something again.</param>
/// <param name="Online">Who is online.</param>
/// <param name="Files">Where files are stored.</param>
internal sealed record ServerServices(
    Permissions Permissions,
    MessageLimits Limits,
    SlowMode SlowMode,
    OnlineStatus Online,
    ContentFolder Files);
