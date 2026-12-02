using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.App.Api;

public sealed record BackfillDto(bool Pending, DateOnly? NextMonth, DateOnly? Until, bool Cancelled);

public sealed record UnmappedStateDto(string Type, string State);

public sealed record StatusDto(bool Configured, bool HasPat, bool Scanning, ScanRun? LastScan,
    BackfillDto Backfill, IReadOnlyList<UnmappedStateDto> UnmappedStates, bool Demo);

public sealed record SettingsDto(TrackerSettings Settings, bool HasPat);

public sealed record SavedSettingsDto(TrackerSettings Settings, bool HasPat, bool BackfillSuggested);

public sealed record SettingsRequest(TrackerSettings? Settings, string? Pat, bool? ResetData);

public sealed record ConnectionTestRequest(string? ProjectUrl, string? Pat);

public enum ConnectionKind { Ok, Auth, BadUrl, Other }

public sealed record ConnectionTestDto(bool Ok, ConnectionKind Kind, string? Error = null);

public sealed record StateDto(string Name, bool HistoricalOnly);

public sealed record TypeStatesDto(string Type, IReadOnlyList<StateDto> States);

public sealed record PersonDto(string Key, string DisplayName, bool IsDeveloper, bool IsActive, bool IsMe,
    bool SeenInDevelopment);

public sealed record PersonUpdateRequest(bool IsDeveloper, bool IsActive, bool IsMe);

public sealed record ShareDto(int CauseItemId, string CauseTitle, string DeveloperKey, string DeveloperName,
    string? SprintName, double Weight);

public sealed record ReviewRow(int BugId, string Title, string State, DateTime CreatedUtc, int? ParentId,
    string? ParentTitle, string Status, string? Reason, string? Method, string? Rule, bool Deferred,
    string? FoundSprintName, IReadOnlyList<ShareDto> Shares, string Url);

public sealed record CandidateDto(CandidateFact Fact, IReadOnlyList<string> DeveloperNames, string? SprintName);

public sealed record ReviewDecisionDto(string Outcome, IReadOnlyList<ReviewChoice> Choices, DateTime DecidedUtc);

public sealed record BlindCandidateDto(int ItemId, string Type, string Title, string State,
    IReadOnlyList<string> DeveloperKeys, IReadOnlyList<string> DeveloperNames, string? SprintName,
    int? DaysFromDevFinishToBug);

public sealed record BlindReviewDetailDto(ReviewRow Bug, IReadOnlyList<BlindCandidateDto> Candidates,
    ReviewDecisionDto? Decision);

public sealed record ReviewListDto(int Total, IReadOnlyList<ReviewRow> Items);

public sealed record ReviewDetailDto(ReviewRow Bug, IReadOnlyList<CandidateDto> Candidates, ReviewDecisionDto? Decision);

public sealed record ReviewRequest(ReviewOutcome Outcome, IReadOnlyList<ReviewChoice>? Choices,
    IReadOnlyList<int>? ShownItemIds, bool? SpotCheck);

public sealed record LookupRequest(int WorkItemId);

public sealed record SpotCheckStatDto(string Rule, int Checked, int Agreed);

public sealed record ReviewExportEntry(int BugId, DateTime DecidedUtc, ReviewOutcome Outcome,
    IReadOnlyList<ReviewChoice> Choices, IReadOnlyList<CandidateFact> Candidates, string? SpotCheckRule,
    int? SpotCheckPickItemId);
