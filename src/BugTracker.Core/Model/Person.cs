namespace BugTracker.Core.Model;

public sealed class Person
{
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsDeveloper { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsMe { get; set; }
}
