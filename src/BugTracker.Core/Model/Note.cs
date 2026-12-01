namespace BugTracker.Core.Model;

public sealed record Note(int Id, DateOnly Date, string Text);
