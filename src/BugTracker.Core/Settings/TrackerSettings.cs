using BugTracker.Core.Model;

namespace BugTracker.Core.Settings;

public sealed record TrackerSettings
{
    public string ProjectUrl { get; init; } = "";
    public DateOnly TrackingStartDate { get; init; }
    public string[] BugTypes { get; init; } = ["Bug"];
    public string[] StoryTypes { get; init; } = ["User Story"];
    public Dictionary<string, Dictionary<string, StateCategory>> States { get; init; } = new();
    public string IterationRootPath { get; init; } = "";
    public string[] IncludedAreaPaths { get; init; } = [];
    public string[] ExcludedAreaPaths { get; init; } = [];
    public int[] ExcludedAncestorIds { get; init; } = [];
    public string[] NotADefectReasons { get; init; } = [];
    public bool RequireCreatedBeforeBug { get; init; } = true;
    public bool PreferSameParent { get; init; } = true;
    public int ProvisionalSprintCount { get; init; } = 2;
    public string EstimateField { get; init; } = "Microsoft.VSTS.Scheduling.StoryPoints";
    public int ScanIntervalMinutes { get; init; } = 60;
    public int MaxRequestsPerMinute { get; init; } = 120;
    public int Port { get; init; } = 5088;
    public bool StartWithWindows { get; init; }
}
