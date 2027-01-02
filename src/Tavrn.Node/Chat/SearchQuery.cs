namespace Tavrn.Node.Chat;

/// <summary>A search in the form that the index understands.</summary>
/// <param name="Words">
/// The words, the Server and whether there are files, see <see cref="SearchWords"/>. Nothing finds all messages.
/// </param>
/// <param name="Channels">The channels where the person can read, as a JSON list.</param>
/// <param name="Author">Only messages of this account, or 0.</param>
/// <param name="First">Only messages from this one on.</param>
/// <param name="Before">Only messages before this one.</param>
/// <param name="HasFile">Only messages with files.</param>
internal sealed record SearchQuery(
    string? Words,
    string Channels,
    long Author,
    long First,
    long Before,
    bool HasFile);
