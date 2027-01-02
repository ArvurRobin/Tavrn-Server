namespace Tavrn.Node.Servers;

/// <summary>Where a rule counts: in one channel, or in all channels of a category.</summary>
/// <param name="Id">The ID of the channel or category.</param>
/// <param name="IsCategory">Which of the two it is.</param>
internal readonly record struct RulePlace(long Id, bool IsCategory = false);
