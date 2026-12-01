namespace BugTracker.Core.Model;

public enum ScanKind { Regular, Backfill }
public enum ScanResult { Succeeded, Failed, AuthFailed, Cancelled }

public sealed record ScanRun(int Id, ScanKind Kind, DateTime StartedUtc, DateTime? FinishedUtc, ScanResult Result,
    int ItemsFetched, int RevisionsFetched, string? Error, string? Detail);
