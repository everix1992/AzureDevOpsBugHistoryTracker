namespace BugTracker.Data;

public sealed record ScanState(DateOnly? Watermark, DateOnly? BackfillNextMonth, DateOnly? BackfillUntil,
    bool BackfillCancelled, DateOnly? LastReconcile);

/// <summary>Baseline fixed when sampled.</summary>
public sealed record SpotCheckSample(int BugId, string Rule, int PickItemId, DateTime SampledUtc);
