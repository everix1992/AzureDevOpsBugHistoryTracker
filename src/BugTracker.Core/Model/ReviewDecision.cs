namespace BugTracker.Core.Model;

public enum ReviewOutcome { Attribute, NoDeveloperCause, Defer }

public sealed record ReviewChoice(int ItemId, string? DeveloperKey);

/// <param name="SpotCheckRule">Set only for blind spot-checks.</param>
public sealed record ReviewDecision(int BugId, ReviewOutcome Outcome, IReadOnlyList<ReviewChoice> Choices,
    DateTime DecidedUtc, string CandidateSnapshotJson,
    string? SpotCheckRule = null, int? SpotCheckPickItemId = null);
