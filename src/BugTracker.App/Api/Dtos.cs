using BugTracker.Core.Model;

namespace BugTracker.App.Api;

public sealed record BackfillDto(bool Pending, DateOnly? NextMonth, DateOnly? Until, bool Cancelled);

public sealed record UnmappedStateDto(string Type, string State);

public sealed record StatusDto(bool Configured, bool HasPat, bool Scanning, ScanRun? LastScan,
    BackfillDto Backfill, IReadOnlyList<UnmappedStateDto> UnmappedStates, bool Demo);
