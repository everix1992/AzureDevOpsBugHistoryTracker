# Bug History Tracker, Milestone 1 (raw counts) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers-extended-cc:subagent-driven-development (recommended) or superpowers-extended-cc:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Windows tray app that scans an Azure DevOps project, attributes each bug to the developer whose story caused it, lets the owner review the unsettled ones, and charts bugs caused per developer per sprint.

**Architecture:** One .NET 10 executable hosts an ASP.NET Core API, the built React app, a background scanner and a tray icon. All Azure DevOps access goes through `IAdoClient`; attribution and metrics are pure functions over a `Snapshot` loaded from SQLite. Attributions are derived data, recomputed from stored items, settings and review decisions after every scan or change.

**Tech Stack:** .NET 10 (SDK 10.0.401), ASP.NET Core minimal APIs, EF Core 10 + SQLite, Windows Forms `NotifyIcon`, xUnit; React 19 + TypeScript + Vite, react-router, Recharts, Vitest; Node 26.

**Spec:** `docs/superpowers/specs/2026-12-01-bug-attribution-tracker-design.md`. Read it before any task. Section numbers below (§) refer to it.

**Out of this plan:** Milestone 2 (story points, §8.2) gets its own plan. The first real run against Azure DevOps (§13) can only be done by the owner on the work laptop; Task 16 writes the checklist for it.

## Global Constraints

- **No real data in the repository.** Fixtures, demo data, docs and screenshots use invented people (`dev-a@example.test`, "Developer A"), invented titles and the project name `Demo`. The owner's organisation, project, state names and counts never appear.
- **The PAT is never logged, never returned by the API, never written to a file.** It lives only in Windows Credential Manager under the target `AzureDevOpsBugHistoryTracker:PAT`.
- **Read-only against Azure DevOps.** Only the five calls in §7.4, API version `7.1`.
- **Never get the owner rate limited (§7.3).** Requests to Azure DevOps are sequential, never parallel, and paced to at most `MaxRequestsPerMinute`. Nothing may bypass the client's pacing, for example by creating a second client per call.
- **The development machine cannot reach Azure DevOps.** Nothing in this plan may require a real ADO call. Do not claim real-ADO behaviour is verified.
- **All timestamps are stored and compared in UTC.** Sprint dates are `DateOnly`.
- **Share weights for one attributed bug sum to 1** (tolerance 1e-9).
- **A review decision is never changed by a rule or a scan.**
- **The web server binds to `127.0.0.1` only.** Every request's `Host` hostname must be `127.0.0.1` or `localhost`. Every non-GET request must carry the header `X-BugTracker: 1`. Violations get HTTP 403.
- **GET endpoints are read-only.** No GET handler may call Azure DevOps or write to the store. Anything that loads from ADO or writes is a POST or PUT, which the header rule protects.
- **C#:** `Nullable` enabled, `TreatWarningsAsErrors` true, file-scoped namespaces, namespace = project name + folder.
- **Tests first.** Each task's tests are written and seen failing before the code.
- **Comparing records in tests:** records that hold arrays, lists or dictionaries (`TrackerSettings`, `Attribution`, `ReviewDecision`, `MetricsResult`) are compared with `Assert.Equivalent`, never `Assert.Equal`. Do not reshape a type to make an equality assertion pass.
- **Writes are serialised with scans.** Anything that writes to the store or re-runs attribution outside a scan (settings, people, reviews, on-demand loads) goes through `ScanCoordinator.RunExclusiveAsync` (Task 9) and waits for a running scan instead of failing.
- **Commits:** one per task at least, on the current branch, never pushed. End each message with:
  ```
  Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>
  Claude-Session: https://claude.ai/code/session_01CnMmrXG7kZ5Eib1YgWWgnt
  ```
  A different session uses its own two lines.
- **UI tasks (13 to 15):** load the `frontend-design:frontend-design` skill before building pages, and the `dataviz` skill before building charts.

**User decisions (already made):**

- One process with a browser UI; React front end; Windows only.
- Attribution by rules plus review: "anything that is easily and confidently settled automatically is done so and the others are marked for my review."
- Bugs awaiting review are never counted against anyone.
- A bug counts against the sprint that caused it, not the sprint it was found in.
- The causing story is found through a bug's Related links; the Parent link points at the Feature.
- Developers pass the story itself around. Child tasks are ignored.
- Pull requests are not consulted in this version.
- Production-support bugs are excluded for now, by listing their Feature or Epic, but still stored.
- Raw counts first; the points-normalised view is a later milestone.
- A PAT with Work Items (Read) is entered at first-run setup.
- History scans go back only as far as the owner chooses (this calendar year for now).
- One sequence of sprints under one iteration root; finished sprints get moved under an archive node.
- A bug is in scope by date only if it was created on or after the tracking start date. Nothing about when the app first saw it matters.
- Automatic attributions get a spot-check mode. "It needs to be blind too or I'll be biased to agree with the auto pick." Review must stay "mostly ones that actually need it".
- No sign-in for the local UI: "Single user laptop so yeah it's fine."
- A fixed follow-up window option for the metrics, so recent sprints are not flattered by being young.
- "Making sure our requests don't cause us to get rate limited by ADO": a request rate cap, an early slow-down, and a visible count of waits.

## Review Focus

1. **A state that is not in the state mapping** (added in ADO after setup). Expected: scans and attribution keep working, the item is treated as open and not ignored, and the status endpoint lists the unmapped states. Tests in Tasks 4 and 9.
2. **A link whose target cannot be read** (deleted item, or one the PAT cannot see). Expected: the scan finishes, the link is ignored, and the bug goes to review instead of failing. Tests in Tasks 4 and 8.
3. **A review decision that no longer resolves** (the chosen item's developer was unticked, or the item is gone). Expected: the bug returns to the review queue with reason `ReviewOutdated`; the decision itself is kept. Test in Task 4.
4. **Two scans requested at once** ("Scan now" during a scheduled scan or a backfill). Expected: the second request is refused with HTTP 409 and no data is written twice. Test in Task 9.
5. **A revision whose iteration is not a sprint** (deleted iteration, undated project iteration, or only one date set). Expected: the sprint comes from the date fallback; no exception. Tests in Tasks 2 and 3.

---

## File Structure

```
AzureDevOpsBugHistoryTracker.sln
Directory.Build.props                 nullable, warnings as errors, net10.0 default
.config/dotnet-tools.json             dotnet-ef
src/BugTracker.Core/                  no dependencies; pure
  Model/        WorkItem.cs  Revision.cs  Person.cs  Iteration.cs  Attribution.cs  ReviewDecision.cs  Note.cs  ScanRun.cs
  Settings/     TrackerSettings.cs  StateMap.cs
  Sprints/      SprintCalendar.cs
  Engine/       Snapshot.cs  DeveloperResolver.cs  DevelopmentSprintResolver.cs  ScopeRules.cs
                CandidateRules.cs  AttributionEngine.cs  ReviewCandidates.cs
  Metrics/      MetricsModels.cs  MetricsCalculator.cs
src/BugTracker.Data/                  EF Core SQLite; references Core
  TrackerDbContext.cs  TrackerStore.cs  ScanState.cs  Migrations/
src/BugTracker.Ado/                   references Core
  IAdoClient.cs  AdoModels.cs  AdoHttpClient.cs  AdoMapper.cs  AdoExceptions.cs  FakeAdoClient.cs  DemoDataset.cs
src/BugTracker.App/                   net10.0-windows, WinExe; references all three
  Program.cs  AppHost.cs  AppOptions.cs  AppPaths.cs
  Security/     LocalRequestGuard.cs  ICredentialStore.cs  WindowsCredentialStore.cs  InMemoryCredentialStore.cs
  Scanning/     IAdoClientFactory.cs  AdoClientFactory.cs  Scanner.cs  ScanCoordinator.cs
  Tray/         TrayApplicationContext.cs  TrayIcons.cs  StartupRegistration.cs
  Api/          StatusEndpoints.cs  SettingsEndpoints.cs  PeopleEndpoints.cs  ReviewEndpoints.cs
                MetricsEndpoints.cs  NotesEndpoints.cs  Dtos.cs
  wwwroot/      (build output of web/, git-ignored)
web/                                  Vite + React + TypeScript; build.outDir = ../src/BugTracker.App/wwwroot
  src/main.tsx  src/App.tsx  src/api/client.ts  src/api/types.ts
  src/pages/    SetupPage.tsx  SettingsPage.tsx  ReviewPage.tsx  MetricsPage.tsx
  src/components/  (per task)
tests/BugTracker.Core.Tests/          SnapshotBuilder.cs + one test file per Core class
tests/BugTracker.Data.Tests/
tests/BugTracker.Ado.Tests/           Fixtures/*.json, StubHandler.cs
tests/BugTracker.App.Tests/           net10.0-windows; TestApp.cs + scanner and API tests
docs/first-real-run.md
```

---

### Task 1: Scaffold the solution

**Goal:** An empty solution with all projects, references, tooling and a web shell that builds and tests green.

**Files:**
- Create: `AzureDevOpsBugHistoryTracker.sln`, `Directory.Build.props`, `.gitignore`, `.gitattributes`, `.config/dotnet-tools.json`
- Create: `src/BugTracker.Core/BugTracker.Core.csproj`, `src/BugTracker.Data/BugTracker.Data.csproj`, `src/BugTracker.Ado/BugTracker.Ado.csproj`, `src/BugTracker.App/BugTracker.App.csproj`, `src/BugTracker.App/Program.cs`
- Create: `tests/BugTracker.Core.Tests/`, `tests/BugTracker.Data.Tests/`, `tests/BugTracker.Ado.Tests/`, `tests/BugTracker.App.Tests/` (each with a csproj and one `SmokeTest.cs`)
- Create: `web/` (Vite React-TS template, plus `react-router`, `recharts`, `vitest`, `@testing-library/react`, `jsdom`)

**Acceptance Criteria:**
- [ ] `dotnet build` succeeds with zero warnings
- [ ] `dotnet test` runs four test projects, all passing
- [ ] `npm --prefix web run build` writes `src/BugTracker.App/wwwroot/index.html`
- [ ] `.gitignore` covers `bin/`, `obj/`, `node_modules/`, `src/BugTracker.App/wwwroot/`, `*.db`, `*.db-*`, `.vs/`

**Verify:** `dotnet build && dotnet test && npm --prefix web run build` → all succeed.

**Steps:**

- [ ] **Step 1:** Create the solution and projects with `dotnet new`. `BugTracker.App` uses `Microsoft.NET.Sdk.Web`, `<TargetFramework>net10.0-windows</TargetFramework>`, `<UseWindowsForms>true</UseWindowsForms>`, `<OutputType>WinExe</OutputType>`. `BugTracker.App.Tests` targets `net10.0-windows`. The other projects target `net10.0`.
- [ ] **Step 2:** References: Data → Core; Ado → Core; App → Core, Data, Ado. Each test project references its subject; App.Tests also references Ado and Data.
- [ ] **Step 3:** Packages: Data gets `Microsoft.EntityFrameworkCore.Sqlite` and `Microsoft.EntityFrameworkCore.Design` (10.x). App gets `Meziantou.Framework.Win32.CredentialManager`. App.Tests gets `Microsoft.AspNetCore.TestHost` and `Microsoft.Extensions.TimeProvider.Testing`. `.config/dotnet-tools.json` pins `dotnet-ef` 10.x.
- [ ] **Step 4:** `Program.cs` is a placeholder `Main` that returns 0. Each `SmokeTest.cs` has one passing `[Fact]`.
- [ ] **Step 5:** Scaffold `web/` with `npm create vite@latest web -- --template react-ts`. Set `build.outDir` to `../src/BugTracker.App/wwwroot` with `emptyOutDir: true`, and a dev proxy from `/api` to `http://127.0.0.1:5088`. Add a `test` script running `vitest run`.
- [ ] **Step 6:** Run the Verify command.
- [ ] **Step 7:** Commit: `chore: scaffold solution, projects and web shell`.

---

### Task 2: Core model, settings and sprint calendar

**Goal:** The domain types every other project uses, the state mapping, and the rule for what counts as a sprint (§6.1, §6.4, §10).

**Files:**
- Create: `src/BugTracker.Core/Model/*.cs`, `src/BugTracker.Core/Settings/TrackerSettings.cs`, `src/BugTracker.Core/Settings/StateMap.cs`, `src/BugTracker.Core/Sprints/SprintCalendar.cs`
- Test: `tests/BugTracker.Core.Tests/StateMapTests.cs`, `tests/BugTracker.Core.Tests/SprintCalendarTests.cs`

**Acceptance Criteria:**
- [ ] All types in the Interfaces block exist with exactly these names and members
- [ ] An archive iteration with dated iterations beneath it is not a sprint; its dated children are
- [ ] Iterations outside the root, or with only one date, are not sprints
- [ ] `Containing` returns the sprint with the latest start when ranges overlap
- [ ] `StateMap.Categorize` is case-insensitive and returns null for an unmapped state

**Verify:** `dotnet test tests/BugTracker.Core.Tests` → all pass.

**Interfaces:**

```csharp
// Model/WorkItem.cs
public sealed class WorkItem {
    public int Id { get; set; }            public string Type { get; set; } = "";
    public string Title { get; set; } = ""; public string State { get; set; } = "";
    public DateTime CreatedUtc { get; set; } public DateTime ChangedUtc { get; set; }
    public int Rev { get; set; }           public string AreaPath { get; set; } = "";
    public int? IterationId { get; set; }  public string IterationPath { get; set; } = "";
    public int? ParentId { get; set; }     public double? Estimate { get; set; }
    public string? Severity { get; set; }  public string? Reason { get; set; }   // System.Reason
    public bool IsGone { get; set; }       // no longer a bug in this project: deleted, moved or retyped
}
public sealed record WorkItemLink(int SourceId, int TargetId, string LinkType);
public static class LinkTypes {
    public const string Related = "System.LinkTypes.Related";
    public const string Parent  = "System.LinkTypes.Hierarchy-Reverse";
    public const string Child   = "System.LinkTypes.Hierarchy-Forward";
}
// Model/Revision.cs
public sealed record Revision(int WorkItemId, int Rev, DateTime ChangedUtc, string State,
                              string? AssignedToKey, int? IterationId, string IterationPath, double? Estimate);
// Model/Person.cs
public sealed class Person { public string Key { get; set; } = ""; public string DisplayName { get; set; } = "";
    public bool IsDeveloper { get; set; } public bool IsActive { get; set; } = true; public bool IsMe { get; set; } }
// Model/Iteration.cs
public sealed record IterationNode(int Id, string Path, string Name, DateOnly? Start, DateOnly? Finish);
public sealed record Sprint(int IterationId, string Path, string Name, DateOnly Start, DateOnly Finish);
// Model/Attribution.cs
public enum StateCategory { New, InDevelopment, Resolved, Closed, Ignored }
public enum AttributionStatus { Attributed, NeedsReview, NoDeveloperCause, OutOfScope }
public enum AttributionMethod { Rule, Review }
public enum ReviewReason { NoRelatedStory, SeveralCandidates, NoDeveloperFound, ReviewOutdated }
public enum OutOfScopeReason { BeforeStartDate, IgnoredState, AreaFilter, ExcludedAncestor, NotADefect, Gone }
public sealed record AttributionShare(int BugId, int CauseItemId, string DeveloperKey, int? SprintIterationId,
    double Weight, int? LagDays);  // whole days from the cause's development finishing to the bug being created; null when that moment is unknown
public sealed record Attribution(int BugId, AttributionStatus Status, AttributionMethod? Method, string? Rule,
    ReviewReason? ReviewReason, OutOfScopeReason? OutOfScopeReason, bool Deferred,
    int? FoundSprintIterationId, IReadOnlyList<AttributionShare> Shares);
// Model/ReviewDecision.cs
public enum ReviewOutcome { Attribute, NoDeveloperCause, Defer }
public sealed record ReviewChoice(int ItemId, string? DeveloperKey);
public sealed record ReviewDecision(int BugId, ReviewOutcome Outcome, IReadOnlyList<ReviewChoice> Choices,
    DateTime DecidedUtc, string CandidateSnapshotJson,
    string? SpotCheckRule = null, int? SpotCheckPickItemId = null);   // set only for blind spot-checks (§6.8)
// Model/Note.cs, Model/ScanRun.cs
public sealed record Note(int Id, DateOnly Date, string Text);
public enum ScanKind { Regular, Backfill }
public enum ScanResult { Succeeded, Failed, AuthFailed, Cancelled }
public sealed record ScanRun(int Id, ScanKind Kind, DateTime StartedUtc, DateTime? FinishedUtc, ScanResult Result,
    int ItemsFetched, int RevisionsFetched, string? Error, string? Detail);
// Settings/TrackerSettings.cs  (a record with init properties and these defaults)
public sealed record TrackerSettings {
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
// Settings/StateMap.cs
public sealed class StateMap {
    public StateMap(TrackerSettings settings);
    public StateCategory? Categorize(string workItemType, string state);
}
// Sprints/SprintCalendar.cs
public sealed class SprintCalendar {
    public static SprintCalendar Build(IEnumerable<IterationNode> nodes, string rootPath);
    public IReadOnlyList<Sprint> Sprints { get; }   // ordered by Start, then Path
    public Sprint? ById(int? iterationId);
    public Sprint? Containing(DateTime utc);        // by UTC date; latest Start wins
}
```

Iteration paths use the work item form, `Demo\2026-03`, with no leading backslash. An empty `rootPath` means the whole tree. A node is under the root when its path equals the root or starts with `root + "\"`, compared case-insensitively.

**Steps:**

- [ ] **Step 1: Write the failing tests.**

| Test | Given | Expect |
|---|---|---|
| `Categorize_IsCaseInsensitive` | map `Bug: {"Coding": InDevelopment}` | `Categorize("bug","CODING") == InDevelopment` |
| `Categorize_ReturnsNullForUnmappedState` | same map | `Categorize("Bug","Brand New State") == null` |
| `Build_TreatsDatedArchiveAsContainer` | `Demo\Past` (2018-11-01..2018-11-30), `Demo\Past\2026-01` (2026-01-01..01-31), `Demo\2026-02` (02-01..02-28), `Demo\ProjectX` undated; root `Demo` | `Sprints` names are `["2026-01","2026-02"]` |
| `Build_IgnoresNodesOutsideRoot` | adds `Other\2026-02` dated | still two sprints |
| `Build_IgnoresNodeWithOnlyOneDate` | adds `Demo\Half` with start only | still two sprints |
| `Containing_PicksLatestStartOnOverlap` | sprints A 03-01..03-31 and B 03-15..04-15 | `Containing(2026-03-20)` is B |
| `Containing_ReturnsNullOutsideAnySprint` | the two sprints above | `Containing(2025-01-01) == null` |
| `ById_ReturnsNullForNonSprintIteration` | id of `Demo\ProjectX`, and `null` | both return null |

- [ ] **Step 2:** Run `dotnet test tests/BugTracker.Core.Tests` → fails to compile.
- [ ] **Step 3:** Implement the types in the Interfaces block.
- [ ] **Step 4:** Run the tests → pass.
- [ ] **Step 5:** Commit: `feat(core): domain model, state map and sprint calendar`.

---

### Task 3: Developer and development-sprint resolution

**Goal:** Work out who developed an item and which sprint its development belongs to (§6.3, §6.4).

**Files:**
- Create: `src/BugTracker.Core/Engine/DeveloperResolver.cs`, `src/BugTracker.Core/Engine/DevelopmentSprintResolver.cs`
- Test: `tests/BugTracker.Core.Tests/DeveloperResolverTests.cs`, `tests/BugTracker.Core.Tests/DevelopmentSprintResolverTests.cs`

**Acceptance Criteria:**
- [ ] Developers are the distinct assignees of revisions whose state is `InDevelopment`, kept only if on the developer list, in order of first appearance
- [ ] Revisions after the cut-off are ignored when resolving developers; a revision exactly at the cut-off counts
- [ ] The development sprint is the sprint of the last `InDevelopment` revision before the first move to `Resolved` or `Closed`
- [ ] Fallbacks apply in the order of §6.4 and never throw

**Verify:** `dotnet test tests/BugTracker.Core.Tests --filter "FullyQualifiedName~Resolver"` → all pass.

**Interfaces:**

```csharp
public static class DeveloperResolver {
    public static IReadOnlyList<string> Resolve(string workItemType, IEnumerable<Revision> revisions,
        StateMap states, IReadOnlySet<string> developerKeys, DateTime? cutoffUtc = null);
}
public sealed record DevelopmentSprint(Sprint? Sprint, DateTime? DevFinishedUtc);
public static class DevelopmentSprintResolver {
    public static DevelopmentSprint Resolve(WorkItem item, IEnumerable<Revision> revisions,
        StateMap states, SprintCalendar calendar);
}
```

Revisions are processed in `Rev` order. The exit revision is the first revision `r[i]` where `r[i-1]` is `InDevelopment` and `r[i]` is `Resolved` or `Closed`. Then `DevFinishedUtc = r[i].ChangedUtc` and `Sprint = calendar.ById(r[i-1].IterationId) ?? calendar.Containing(r[i].ChangedUtc)`. The sprint comes from `r[i-1]`, the last revision still in development, because the exit save can change the sprint as well as the state. With no exit revision, `DevFinishedUtc` is null and `Sprint = calendar.ById(item.IterationId)`.

`DeveloperResolver` skips every revision whose `ChangedUtc` is after `cutoffUtc` when one is given. A revision exactly at the cut-off counts (§6.3).

**Steps:**

- [ ] **Step 1: Write the failing tests.** States used: `New`, `Coding` (InDevelopment), `Retired Coding` (InDevelopment), `Awaiting Test` (Resolved), `Closed`. Developer list: `dev-a`, `dev-b`.

| Test | Given revisions (state / assignee / sprint) | Expect |
|---|---|---|
| `Resolve_DropsPeopleNotOnDeveloperList` | New/ba-a, Coding/dev-a, Coding/qa-a, Awaiting Test/qa-a | `["dev-a"]` |
| `Resolve_ReturnsBothDevelopersInOrder` | Coding/dev-b, Coding/dev-a, Coding/dev-b | `["dev-b","dev-a"]` |
| `Resolve_CountsEveryInDevelopmentState` | Retired Coding/dev-a | `["dev-a"]` |
| `Resolve_IsEmptyWhenNeverInDevelopment` | New/dev-a, Closed/dev-a | empty |
| `Sprint_UsesFirstExitDespiteLaterBounce` | Coding in S1, Awaiting Test in S1, Coding in S2, Awaiting Test in S2 | sprint S1; `DevFinishedUtc` = second revision's time |
| `Sprint_IgnoresSprintChangedInTheExitSave` | Coding in S1; the next revision is Awaiting Test and already in S2 | sprint S1 |
| `Sprint_FallsBackToDateWhenIterationIsUndated` | the last in-development revision sits in undated `Demo\ProjectX`; the exit revision is changed 2026-02-10 | sprint `2026-02` |
| `Sprint_FallsBackToDateWhenIterationIdUnknown` | the last in-development revision has iteration id 9999; the exit revision is changed 2026-02-10 | sprint `2026-02` |
| `Resolve_IgnoresRevisionsAfterCutoff` | Coding/dev-a on 2026-01-10, Coding/dev-b on 2026-03-01; cut-off 2026-02-01 | `["dev-a"]` |
| `Resolve_CountsRevisionExactlyAtCutoff` | Coding/dev-a at 2026-02-01T09:30:00Z; cut-off 2026-02-01T09:30:00Z | `["dev-a"]`; with the cut-off one second earlier, empty |
| `Sprint_UsesCurrentIterationWhenStillInDevelopment` | Coding only; item's current iteration is S2 | sprint S2; `DevFinishedUtc` null |
| `Sprint_IsNullWhenNothingMatches` | no exit; item's iteration undated | `Sprint` null |

- [ ] **Step 2:** Run the Verify command → fails to compile.
- [ ] **Step 3:** Implement both classes.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(core): developer and development-sprint resolution`.

---

### Task 4: Attribution engine

**Goal:** Turn a `Snapshot` and settings into one `Attribution` per bug, honouring scope rules, automatic rules and review decisions (§6.2, §6.3, §6.5 to §6.7, §6.9).

**Files:**
- Create: `src/BugTracker.Core/Engine/Snapshot.cs`, `ScopeRules.cs`, `CandidateRules.cs`, `AttributionEngine.cs` (same folder)
- Create: `tests/BugTracker.Core.Tests/SnapshotBuilder.cs`
- Test: `tests/BugTracker.Core.Tests/ScopeRulesTests.cs`, `CandidateRulesTests.cs`, `AttributionEngineTests.cs`

**Acceptance Criteria:**
- [ ] Every item whose type is in `BugTypes` gets exactly one `Attribution`
- [ ] Scope checks run in this order: `Gone`, `IgnoredState`, `NotADefect`, `ExcludedAncestor`, `AreaFilter`, `BeforeStartDate`
- [ ] A developer who first held the causing item after the bug was created gets no share
- [ ] Rule steps 1 to 6 of §6.5 are implemented, with rule names `single-related-story` and `single-after-same-parent`
- [ ] `RequireCreatedBeforeBug` and `PreferSameParent` switch steps 3 and 4 off
- [ ] Weights split evenly across chosen items, then across each item's developers, and sum to 1
- [ ] A review decision always wins over the rules; one that no longer resolves gives `NeedsReview` with `ReviewOutdated`
- [ ] Links to items missing from the snapshot are ignored; unmapped states never put a bug out of scope

**Verify:** `dotnet test tests/BugTracker.Core.Tests` → all pass.

**Interfaces:**

```csharp
public sealed class Snapshot {
    public required IReadOnlyDictionary<int, WorkItem> Items { get; init; }
    public required ILookup<int, WorkItemLink> LinksBySource { get; init; }
    public required ILookup<int, Revision> RevisionsByItem { get; init; }
    public required SprintCalendar Calendar { get; init; }
    public required IReadOnlySet<string> DeveloperKeys { get; init; }
    public required IReadOnlyDictionary<int, ReviewDecision> Reviews { get; init; }
}
public static class ScopeRules {
    public static OutOfScopeReason? Evaluate(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states);
}
public sealed record RuleOutcome(int? StoryId, string? Rule, ReviewReason? Reason);
public static class CandidateRules {
    public static RuleOutcome Evaluate(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states);
}
public static class AttributionEngine {
    public static IReadOnlyList<Attribution> Run(Snapshot s, TrackerSettings settings);
}
```

Decisions the tests do not fully pin:

- **Date scope:** a bug is in by date when `CreatedUtc` (as a UTC date) is on or after `TrackingStartDate`. Nothing else is considered.
- **`Gone`:** `IsGone` is true. **`NotADefect`:** `Reason` is in `NotADefectReasons`, compared case-insensitively. **`IgnoredState`:** the current state's category is `Ignored`; an unmapped state is not ignored.
- **Developer cut-off:** wherever the engine resolves an item's developers for a bug, it passes the bug's `CreatedUtc` as `cutoffUtc`.
- **`LagDays`** on a share is the whole days from the cause item's `DevFinishedUtc` to the bug's `CreatedUtc`, never below 0 (a bug raised before development finished has lag 0). It is null when the item has no `DevFinishedUtc`.
- **Gone items** (`IsGone`) are treated as missing everywhere: as link targets, as rule candidates and as review choices.
- **Area filter:** an empty include list means everything. A path matches a filter entry when equal to it or under it (`entry + "\"`), case-insensitively. Exclusion wins.
- **Ancestors:** follow `ParentId` through `Items` for at most 20 hops, stopping on a repeat. The bug's own id counts.
- **Rule outcomes:** no related story-type items, or none left after steps 2 and 3, gives `NoRelatedStory`. More than one left after step 4, or none left after step 4 when several entered it, gives `SeveralCandidates`. Exactly one left with no developers gives `NoDeveloperFound`.
- **Review `Attribute`:** each choice's developers are `[choice.DeveloperKey]` when set, otherwise `DeveloperResolver` on the chosen item. The result is `NeedsReview` / `ReviewOutdated` with no shares if, for any choice, the item is missing or gone, a set `DeveloperKey` is not in `DeveloperKeys`, or no developers are resolved.
- **Review `Defer`:** evaluated as if there were no decision; if the result is `NeedsReview`, `Deferred` is true.
- **`FoundSprintIterationId`** is `Calendar.Containing(bug.CreatedUtc)?.IterationId` for every attribution.
- **`SnapshotBuilder`** is a fluent test helper. Minimum surface: `Sprint(id, name, start, finish)`, `Feature(id)`, `Story(id, parent, created, devBy, devSprint, state)`, `Bug(id, parent, created, related, state)`, `Developers(params keys)`, `Review(decision)`, `Settings(Func<TrackerSettings,TrackerSettings>)`, `Build()` returning `(Snapshot, TrackerSettings)`. `Story(... devBy: ["dev-a"], devSprint: 3)` generates revisions New → Coding (assigned to each developer in turn, on the sprint's first day) → Awaiting Test on that sprint's last day. `Bug(...)` also takes an optional `reason` and `gone`; `Story(...)` takes an optional `gone`. The builder throws if a story's `created` is after its development start, so fixtures stay chronologically possible. A story with no `devSprint` gets only a `New` revision at its created date.

**Steps:**

- [ ] **Step 1: Write `SnapshotBuilder` and the failing tests.** Example of the style:

```csharp
[Fact]
public void SingleRelatedStory_IsAttributedToItsDeveloper_InDevelopmentSprint()
{
    var (s, settings) = new SnapshotBuilder()
        .Sprint(1, "2026-01", "2026-01-01", "2026-01-31").Sprint(2, "2026-02", "2026-02-01", "2026-02-28")
        .Developers("dev-a").Feature(10)
        .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
        .Bug(500, parent: 10, created: "2026-02-10", related: [100])
        .Build();

    var a = Assert.Single(AttributionEngine.Run(s, settings));

    Assert.Equal(AttributionStatus.Attributed, a.Status);
    Assert.Equal(AttributionMethod.Rule, a.Method);
    Assert.Equal("single-related-story", a.Rule);
    Assert.Equal(2, a.FoundSprintIterationId);
    var share = Assert.Single(a.Shares);
    Assert.Equal(new AttributionShare(500, 100, "dev-a", 1, 1.0, LagDays: 10), share);  // 31 Jan to 10 Feb
}
```

| Test | Given | Expect |
|---|---|---|
| `StoryCreatedAfterBug_IsDropped` | only related story created after the bug | `NeedsReview` / `NoRelatedStory` |
| `CreatedBeforeRuleOff_KeepsLaterStoryAsCandidate` | same, `RequireCreatedBeforeBug=false` | `NeedsReview` / `NoDeveloperFound`: the story stays a candidate, but nobody developed it before the bug was raised |
| `TwoStories_OneUnderBugsParent_UsesSameParentRule` | stories 100 (parent 10) and 101 (parent 11); bug parent 10 | `Attributed` to 100, rule `single-after-same-parent` |
| `SameParentRuleOff_NeedsReview` | same, `PreferSameParent=false` | `NeedsReview` / `SeveralCandidates` |
| `TwoStoriesSameParent_NeedsReview` | both under parent 10 | `NeedsReview` / `SeveralCandidates` |
| `NoRelatedLinks_NeedsReview` | bug with no links | `NeedsReview` / `NoRelatedStory` |
| `OnlyRelatedToBug_NeedsReview` | bug related to another bug only | `NeedsReview` / `NoRelatedStory` |
| `IgnoredStory_IsDropped` | single related story in an Ignored state | `NeedsReview` / `NoRelatedStory` |
| `SingleStoryWithoutDeveloper_NeedsReview` | story developed only by `qa-a` | `NeedsReview` / `NoDeveloperFound` |
| `StoryWithTwoDevelopers_SplitsHalfEach` | `devBy: ["dev-a","dev-b"]` | two shares, weight 0.5 each |
| `RelatedLinkToMissingItem_IsIgnored` | related ids `[100, 9999]`; 9999 not in snapshot | `Attributed` to 100 |
| `DuplicateRelatedLinks_CountOnce` | related ids `[100, 100]` | `Attributed` to 100 |
| `ReviewDecision_BeatsTheRule` | rule would pick 100; review `Attribute` chose 101 | shares point at 101, method `Review` |
| `ReviewToTwoItems_SplitsEvenly` | review chose 100 (dev-a) and 101 (dev-a, dev-b) | weights 0.5, 0.25, 0.25; sum 1 |
| `ReviewWithDeveloperOverride_UsesIt` | choice `(102, "dev-b")` where 102 has no developer | one share for dev-b, weight 1 |
| `ReviewToRelatedBug_UsesThatBugsFixer` | review chose bug 501, fixed by dev-b in sprint 1 | one share: cause 501, dev-b, sprint 1, weight 1 |
| `DeveloperWhoJoinedAfterTheBug_GetsNoShare` | story 100: dev-a in sprint 1; bug raised 2026-02-10; dev-b takes the story back into Coding on 2026-03-05 | one share, dev-a, weight 1 |
| `LagDays_IsZeroWhenBugRaisedBeforeDevFinished` | story in Coding (dev-a) from 2026-01-01, bug raised 2026-01-15, story moves to Awaiting Test on 2026-01-31 | share `LagDays == 0` |
| `LagDays_IsNullWhenCauseNeverFinishedDevelopment` | story still in Coding (dev-a) when the bug is raised and ever after | one share for dev-a, `LagDays == null` |
| `ReviewOverrideForUntickedDeveloper_IsOutdated` | review choice `(100, "dev-b")`; dev-b is not in the developer list | `NeedsReview` / `ReviewOutdated` |
| `ReviewWhoseItemIsMarkedGone_IsOutdated` | review chose story 100, which is stored with `IsGone = true` | `NeedsReview` / `ReviewOutdated` |
| `GoneStory_IsNotACandidate` | the single related story has `IsGone = true` | `NeedsReview` / `NoRelatedStory` |
| `ReviewedNoDeveloperCause_HasNoShares` | outcome `NoDeveloperCause` | status `NoDeveloperCause`, shares empty |
| `ReviewWhoseDeveloperWasUnticked_IsOutdated` | review chose 100; developer list is now empty | `NeedsReview` / `ReviewOutdated`, shares empty |
| `ReviewWhoseItemIsGone_IsOutdated` | review chose 9999 | `NeedsReview` / `ReviewOutdated` |
| `Deferred_StaysInQueueWithFlag` | outcome `Defer`, no related story | `NeedsReview`, `Deferred == true` |
| `Scope_CreatedBeforeStart_IsOut` | created the day before the start date, still open | `OutOfScope` / `BeforeStartDate` |
| `Scope_CreatedOnStartDate_IsIn` | created on the start date | not `OutOfScope` |
| `Scope_NotADefectReason_IsOut` | `Reason = "Duplicate"`, `NotADefectReasons = ["duplicate"]` | `OutOfScope` / `NotADefect` |
| `Scope_Gone_IsOut` | `IsGone = true` | `OutOfScope` / `Gone` |
| `Scope_IgnoredState_IsOut` | current state Ignored | `OutOfScope` / `IgnoredState` |
| `Scope_ExcludedGrandparent_IsOut` | bug → feature 10 → epic 1; `ExcludedAncestorIds=[1]` | `OutOfScope` / `ExcludedAncestor` |
| `Scope_ParentCycle_Terminates` | 10's parent is 11, 11's parent is 10 | returns without hanging; not excluded |
| `Scope_ExcludedAreaWins` | area `Demo\DBA`; include `Demo`, exclude `Demo\DBA` | `OutOfScope` / `AreaFilter` |
| `Scope_UnmappedState_StaysIn` | current state `Brand New State`, not in the map | not `OutOfScope` |
| `NonBugItems_GetNoAttribution` | snapshot with stories and features only | result empty |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement `Snapshot`, `ScopeRules`, `CandidateRules`, `AttributionEngine`.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(core): attribution engine with scope rules, automatic rules and reviews`.

---

### Task 5: Metrics calculator

**Goal:** Compute the trend, comparison, team median and coverage from attributions (§8.1, §8.3, §7.2 "before the start date").

**Files:**
- Create: `src/BugTracker.Core/Metrics/MetricsModels.cs`, `src/BugTracker.Core/Metrics/MetricsCalculator.cs`
- Test: `tests/BugTracker.Core.Tests/MetricsCalculatorTests.cs`

**Acceptance Criteria:**
- [ ] A sprint is charted when it starts on or after `TrackingStartDate`, starts on or before `today`, and lies within the query's range
- [ ] Bugs per developer per sprint is the sum of share weights
- [ ] The last `ProvisionalSprintCount` charted sprints are flagged provisional
- [ ] Shares in sprints that started before `TrackingStartDate` are totalled per developer as `BeforeTracking`; shares with no sprint are totalled as `NoSprintBugs`
- [ ] Coverage counts bugs by the sprint they were found in
- [ ] The method filter counts all, automatic-only or reviewed-only attributions
- [ ] With a follow-up window of N days, only shares with `LagDays <= N` count and only sprints that ended at least N days before `today` are charted
- [ ] The result reports lag statistics, the number of bugs still awaiting review that could land on the sprints shown, and each developer's reviewed total
- [ ] Empty input returns an empty result without throwing

**Verify:** `dotnet test tests/BugTracker.Core.Tests --filter "FullyQualifiedName~Metrics"` → all pass.

**Interfaces:**

```csharp
public enum MethodFilter { All, AutomaticOnly, ReviewedOnly }
public sealed record MetricsQuery(int? FromSprintId, int? ToSprintId, IReadOnlyList<string>? DeveloperKeys,
    MethodFilter Filter, bool IncludeInactive, int? FollowUpDays);
public sealed record LagStats(int Bugs, int? MedianDays, int? P80Days, double UnknownLagBugs);
public sealed record SprintRef(int SprintId, string Name, DateOnly Start, DateOnly Finish, bool Provisional);
public sealed record SprintPoint(int SprintId, double Bugs, double? Rolling3);
public sealed record DeveloperSeries(string DeveloperKey, string DisplayName, bool IsMe, IReadOnlyList<SprintPoint> Points);
public sealed record ComparisonRow(string DeveloperKey, string DisplayName, bool IsMe, double Bugs,
    double ReviewedBugs, double BeforeTracking);   // ReviewedBugs: the part of Bugs that came from review
public sealed record CoverageRow(int SprintId, int Attributed, int AwaitingReview, int NoDeveloperCause, int OutOfScope);
public sealed record MetricsResult(IReadOnlyList<SprintRef> Sprints, IReadOnlyList<DeveloperSeries> Series,
    IReadOnlyList<SprintPoint> TeamMedian, IReadOnlyList<ComparisonRow> Comparison, double MedianBugs,
    IReadOnlyList<CoverageRow> Coverage, double NoSprintBugs,
    int AwaitingReview, LagStats Lag, int SprintsHiddenAsTooYoung);
public static class MetricsCalculator {
    public static MetricsResult Compute(IReadOnlyList<Attribution> attributions, SprintCalendar calendar,
        IReadOnlyList<Person> people, TrackerSettings settings, MetricsQuery query, DateOnly today);
}
```

- **Developers shown:** people with `IsDeveloper`, and `IsActive` unless `IncludeInactive`, narrowed to `DeveloperKeys` when given. Every shown developer has a point for every charted sprint (zero when no shares).
- **`Rolling3`:** the mean of this sprint and the two charted sprints before it; null for the first two charted sprints.
- **Median:** of the shown developers' values; the mean of the middle two for an even count; 0 for none. `TeamMedian` is per sprint, `MedianBugs` is over the comparison totals.
- **`Filter`:** `AutomaticOnly` counts only attributions whose `Method` is `Rule`; `ReviewedOnly` only those whose `Method` is `Review`. Coverage, `AwaitingReview` and `Lag` are unaffected by it.
- **`FollowUpDays = N`:** shares whose `LagDays` is above N, or null, are not counted in the trend, comparison or totals. A sprint is charted only if `Finish.AddDays(N) <= today`; `SprintsHiddenAsTooYoung` is how many otherwise-charted sprints that removed. No sprint is flagged provisional while a window is set.
- **`Lag`:** over every share of every `Attributed` attribution, ignoring the filter, the window and the range. Shares are weighted by `Weight`, so each bug counts once however it is split. `UnknownLagBugs` is the summed weight of shares with null `LagDays`. `Bugs` is the number of attributions with at least one non-null share. `MedianDays` and `P80Days` are weighted nearest-rank percentiles over the non-null shares: sort by `LagDays`; the result is the smallest `LagDays` at which the cumulative weight reaches p × the total non-null weight. Both are null when there are no non-null shares.
- **`AwaitingReview`:** the number of `NeedsReview` attributions whose found sprint starts on or after the first charted sprint's start, plus those with no found sprint.
- **Range:** `FromSprintId`/`ToSprintId` are inclusive and null means open-ended. Provisional flags are decided before the range is applied.

**Steps:**

- [ ] **Step 1: Write the failing tests.** Calendar: monthly sprints 1 to 6 for January to June 2026. Start date 2026-02-01, today 2026-05-20.

| Test | Given | Expect |
|---|---|---|
| `ChartedSprints_StartAtTrackingStart_AndStopAtToday` | as above | sprint ids `[2,3,4,5]` |
| `LastTwoChartedSprints_AreProvisional` | as above | only 4 and 5 provisional |
| `Bugs_AreSummedShareWeights` | dev-a has shares 1.0 and 0.5 in sprint 3 | dev-a's sprint 3 `Bugs == 1.5` |
| `DeveloperWithNoShares_GetsZeroPoints` | dev-b has none | four points, all 0 |
| `Rolling3_IsNullUntilThreeSprints` | dev-a bugs 3, 0, 3, 0 in sprints 2 to 5 | `Rolling3` = null, null, 2, 1 |
| `SharesBeforeTrackingStart_GoToBeforeTracking` | dev-a share 1.0 in sprint 1 | comparison `BeforeTracking == 1`, `Bugs` excludes it |
| `SharesWithoutSprint_GoToNoSprintBugs` | share with null sprint, weight 0.5 | `NoSprintBugs == 0.5` |
| `Filter_SelectsByMethod` | one rule-made and one reviewed bug for dev-a in sprint 3 | `All` → 2; `AutomaticOnly` → 1; `ReviewedOnly` → 1 |
| `Comparison_ReportsReviewedBugs` | same data, filter `All` | `Bugs == 2`, `ReviewedBugs == 1` |
| `FollowUp_CountsOnlySharesWithinWindow` | dev-a in sprint 2 has shares with `LagDays` 10 and 75; `FollowUpDays = 60` | sprint 2 `Bugs == 1` |
| `FollowUp_HidesSprintsYoungerThanWindow` | today 2026-05-20, `FollowUpDays = 60` | sprints `[2]` only (February ended 81 days ago; March ended 50 days ago); `SprintsHiddenAsTooYoung == 3`; none provisional |
| `Lag_ReportsMedianAndP80` | five bugs, one share each, `LagDays` 1, 2, 3, 4, 100 | `Lag == (5, 3, 4, 0)` |
| `Lag_CountsEachBugOnceHoweverSplit` | eight bugs with one share each at 1 day; two bugs each split into six shares of weight 1/6 at 100 days | `Lag == (10, 1, 1, 0)` |
| `Lag_ReportsUnknownSeparately` | one bug at 5 days; one bug with a single share of null lag | `Lag == (1, 5, 5, 1)` |
| `Lag_IsNullWithoutShares` | no attributed bugs | `Lag == (0, null, null, 0)` |
| `FollowUp_ExcludesUnknownLag` | dev-a in sprint 2 has one share with null `LagDays`; `FollowUpDays = 60` | sprint 2 `Bugs == 0`; with the window off, 1 |
| `AwaitingReview_CountsFromFirstChartedSprint` | needs-review bugs found in sprints 1, 3 and 5, and one with no found sprint | `AwaitingReview == 3` |
| `InactiveDevelopers_AreHiddenByDefault` | dev-c inactive | absent; present with `IncludeInactive` |
| `Median_AveragesMiddleTwo` | comparison totals 1, 2, 4, 10 | `MedianBugs == 3` |
| `Coverage_CountsByFoundSprint` | found in sprint 3: 2 attributed, 1 needs review, 1 no developer cause, 1 out of scope | row `(3, 2, 1, 1, 1)` |
| `Range_NarrowsSprintsAndTotals` | `FromSprintId=3, ToSprintId=4` | sprints `[3,4]`; totals only from those |
| `EmptyInput_ReturnsEmptyResult` | no attributions, no people, no sprints | all lists empty, no exception |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement the models and calculator.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(core): metrics calculator`.

---

### Task 6: SQLite store

**Goal:** Persist everything in §10 and load a `Snapshot` from it.

**Files:**
- Create: `src/BugTracker.Data/TrackerDbContext.cs`, `src/BugTracker.Data/TrackerDbContextFactory.cs`, `src/BugTracker.Data/TrackerStore.cs`, `src/BugTracker.Data/ScanState.cs`, `src/BugTracker.Data/Migrations/` (generated)
- Test: `tests/BugTracker.Data.Tests/TrackerStoreTests.cs`

**Acceptance Criteria:**
- [ ] Every method in the Interfaces block round-trips against a temporary SQLite file
- [ ] Re-upserting a work item replaces the links whose source is that item; an upsert carrying a lower `Rev` than the stored one is ignored
- [ ] `ResetDataAsync` clears everything except settings
- [ ] `UpsertPeopleAsync` never changes `IsDeveloper`, `IsActive` or `IsMe`; setting `IsMe` on one person clears it on all others
- [ ] `ReplaceAttributionsAsync` leaves review decisions untouched
- [ ] `LoadSnapshotAsync` builds the calendar from `IterationRootPath` and the developer set from people with `IsDeveloper`

**Verify:** `dotnet test tests/BugTracker.Data.Tests` → all pass.

**Interfaces:**

```csharp
public sealed record ScanState(DateOnly? Watermark, DateOnly? BackfillNextMonth, DateOnly? BackfillUntil,
    bool BackfillCancelled, DateOnly? LastReconcile);
public sealed record SpotCheckSample(int BugId, string Rule, int PickItemId, DateTime SampledUtc);   // baseline fixed when sampled (§6.8)

public sealed class TrackerStore {
    public TrackerStore(IDbContextFactory<TrackerDbContext> factory);
    public Task MigrateAsync();
    public Task<TrackerSettings> GetSettingsAsync();                  // defaults when never saved
    public Task SaveSettingsAsync(TrackerSettings settings);
    public Task UpsertWorkItemsAsync(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<WorkItemLink> links);
    public Task<IReadOnlyDictionary<int, int>> GetStoredRevsAsync();  // item id -> highest stored revision number, 0 if none
    public Task<IReadOnlySet<int>> GetKnownIdsAsync();
    public Task ReplaceRevisionsAsync(int workItemId, IReadOnlyCollection<Revision> revisions);
    public Task UpsertPeopleAsync(IReadOnlyCollection<(string Key, string DisplayName)> people);
    public Task<IReadOnlyList<Person>> GetPeopleAsync();
    public Task SetPersonFlagsAsync(string key, bool isDeveloper, bool isActive, bool isMe);
    public Task ReplaceIterationsAsync(IReadOnlyCollection<IterationNode> nodes);
    public Task<Snapshot> LoadSnapshotAsync(TrackerSettings settings);
    public Task ReplaceAttributionsAsync(IReadOnlyCollection<Attribution> attributions);
    public Task<IReadOnlyList<Attribution>> GetAttributionsAsync();
    public Task SaveReviewAsync(ReviewDecision decision);             // appends to the log; never replaces or deletes
    public Task<IReadOnlyList<ReviewDecision>> GetReviewsAsync();     // the effective decision per bug: its latest entry
    public Task<IReadOnlyList<ReviewDecision>> GetReviewLogAsync();   // every entry, oldest first
    public Task SaveSpotCheckSamplesAsync(IReadOnlyCollection<SpotCheckSample> samples);   // one per bug; replaces
    public Task<SpotCheckSample?> GetSpotCheckSampleAsync(int bugId);
    public Task DeleteSpotCheckSampleAsync(int bugId);
    public Task<IReadOnlyList<Note>> GetNotesAsync();
    public Task<Note> AddNoteAsync(DateOnly date, string text);
    public Task DeleteNoteAsync(int id);
    public Task<ScanRun> AddScanRunAsync(ScanRun run);                // returns it with its id
    public Task<IReadOnlyList<ScanRun>> GetRecentScanRunsAsync(int count);
    public Task<ScanState> GetScanStateAsync();
    public Task SaveScanStateAsync(ScanState state);
    public Task MarkGoneAsync(IReadOnlyCollection<int> ids);          // sets IsGone; never deletes
    public Task ResetDataAsync();                                     // everything except settings
}
```

Settings and scan state are stored as JSON in a key/value table. `ReviewDecision.Choices` is stored as JSON. Schema, table names and indexes are the implementer's choice. `LoadSnapshotAsync` fills `Snapshot.Reviews` from `GetReviewsAsync` (effective decisions only).

Migrations: add `src/BugTracker.Data/TrackerDbContextFactory.cs`, an `IDesignTimeDbContextFactory<TrackerDbContext>` that builds the context over a throwaway SQLite file, so the tool does not need the application host (which does not exist until Task 9). Then create the initial migration with `dotnet ef migrations add Initial --project src/BugTracker.Data --startup-project src/BugTracker.Data`, and confirm `MigrateAsync` creates the schema on an empty file.

**Steps:**

- [ ] **Step 1: Write the failing tests.** Each test creates a store over a new file in a temp directory and deletes it afterwards.

| Test | Expect |
|---|---|
| `Settings_DefaultThenRoundTrip` | fresh store returns `new TrackerSettings()` values; a saved record with a state map and arrays reads back equal |
| `UpsertWorkItems_IgnoresLowerRev` | store item 1 at `Rev` 9 in state `Closed`, upsert it at `Rev` 8 in state `New` → still `Rev` 9, `Closed`, with its `Rev` 9 links |
| `MarkGone_SetsFlagAndKeepsItem` | mark item 1 gone → still stored, `IsGone` true; a later upsert of item 1 clears the flag only if it sets `IsGone = false` |
| `ResetData_KeepsOnlySettings` | store items, links, revisions, people, a review, a note, a scan run and scan state; reset → all empty or default; settings unchanged |
| `UpsertWorkItems_ReplacesLinksOfThatSource` | item 1 with links to 2 and 3, upsert item 1 with a link to 4 only → item 1 has one link, to 4 |
| `ReplaceRevisions_AndStoredRevs` | store revisions 1 to 3 for item 7 → `GetStoredRevsAsync()[7] == 3` |
| `UpsertPeople_NeverTouchesFlags` | set flags on `dev-a`, upsert again with a new display name → name changed, flags kept |
| `SetPersonFlags_IsMeIsExclusive` | mark `dev-a` then `dev-b` as me → only `dev-b` is me |
| `LoadSnapshot_BuildsCalendarAndDeveloperSet` | iterations under two roots, root set to one; two people, one a developer → calendar has that root's sprints; `DeveloperKeys` has one key; items, links, revisions and reviews are present |
| `ReplaceAttributions_KeepsReviews` | save a review, replace attributions twice → review still returned; attributions and shares equal the second set |
| `Reviews_AreAppendOnly_LatestIsEffective` | save a spot-check decision for bug 500, then a second decision for bug 500 → `GetReviewsAsync` returns only the second; `GetReviewLogAsync` returns both in order, the first still carrying its `SpotCheckRule`, `SpotCheckPickItemId` and snapshot |
| `SpotCheckSamples_SaveGetDelete` | save a sample for bug 500, save another for bug 500 → get returns the second; delete → get returns null |
| `Migrate_CreatesSchemaOnEmptyFile` | `MigrateAsync` on a new file, then `GetSettingsAsync` → defaults, no exception |
| `Notes_AddListDelete` | add two, delete one → one left |
| `ScanRuns_RecentFirst` | add three → `GetRecentScanRunsAsync(2)` returns the latest two, newest first |
| `ScanState_RoundTrip` | default is all null/false; saved value reads back equal |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement the context, the store and the initial migration.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(data): SQLite store`.

---

### Task 7: Azure DevOps client

**Goal:** The only code that talks to Azure DevOps, plus an in-memory fake and a demo dataset (§5 seams, §7.3, §7.4).

**Files:**
- Create: `src/BugTracker.Ado/IAdoClient.cs`, `AdoModels.cs`, `AdoExceptions.cs`, `AdoHttpClient.cs`, `AdoMapper.cs`, `FakeAdoClient.cs`, `DemoDataset.cs`
- Create: `tests/BugTracker.Ado.Tests/StubHandler.cs`, `tests/BugTracker.Ado.Tests/Fixtures/{wiql,workitemsbatch,revisions-page1,revisions-page2,iterations,states,signin}.{json,html}`
- Test: `tests/BugTracker.Ado.Tests/AdoHttpClientTests.cs`, `AdoMapperTests.cs`, `FakeAdoClientTests.cs`

**Acceptance Criteria:**
- [ ] Each `IAdoClient` method issues the request described below and parses the fixture response
- [ ] A response that is not JSON, or has status 203 or 401, throws `AdoAuthenticationException`
- [ ] Status 429 is retried after the `Retry-After` delay, at most 5 times; a `Retry-After` header on a successful response delays the next request
- [ ] Requests are spaced so that no more than `maxRequestsPerMinute` are sent in a minute, and when rate-limit headers show under a fifth of the allowance left the client pauses until the reset time (at most 300 seconds)
- [ ] `ThrottleWaits` counts every near-limit pause, `Retry-After` wait and 429 wait
- [ ] The PAT appears in no exception message
- [ ] Only `https://dev.azure.com/…` and `https://{name}.visualstudio.com/…` project URLs are accepted, and a redirect response is an error, never followed
- [ ] An iteration tree cut short at the requested depth fails instead of returning a partial tree
- [ ] `FakeAdoClient` answers the same interface from in-memory lists; `DemoDataset.Build` returns one populated with invented data

**Verify:** `dotnet test tests/BugTracker.Ado.Tests` → all pass.

**Interfaces:**

```csharp
public interface IAdoClient {
    Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since, CancellationToken ct);
    Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types, DateOnly fromInclusive, DateOnly toExclusive, CancellationToken ct);
    Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct);
    Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct);
    Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct);
    int ThrottleWaits { get; }   // waits this client instance has made because of rate limiting
}
public sealed record AdoRelation(string Rel, int TargetId);
public sealed record AdoWorkItem(int Id, int Rev, IReadOnlyDictionary<string, JsonElement> Fields, IReadOnlyList<AdoRelation> Relations);
public sealed record AdoRevision(int Id, int Rev, IReadOnlyDictionary<string, JsonElement> Fields);
public sealed class AdoAuthenticationException : Exception { }
public sealed class AdoRequestException : Exception { public HttpStatusCode? Status { get; } }

public sealed class AdoHttpClient : IAdoClient {
    public AdoHttpClient(HttpClient http, string projectUrl, string pat, int maxRequestsPerMinute = 120,
                         Func<TimeSpan, CancellationToken, Task>? delay = null, TimeProvider? time = null);
}
public static class AdoMapper {
    public static WorkItem ToWorkItem(AdoWorkItem item, string estimateField);
    public static IReadOnlyList<WorkItemLink> ToLinks(AdoWorkItem item);
    public static Revision ToRevision(AdoRevision revision, string estimateField);
    public static string? ProjectOf(AdoWorkItem item);          // System.TeamProject
    public static (string Key, string DisplayName)? ToPerson(AdoRevision revision);
    public static string NormalizeIterationPath(string classificationNodePath);
}
public static class AdoUrl {
    public static bool IsAllowedProjectUrl(string url);   // absolute https; host dev.azure.com or *.visualstudio.com; has a project segment
    public static string ProjectName(string projectUrl);  // last path segment, URL-decoded
}
public sealed class FakeAdoClient : IAdoClient {
    public List<AdoWorkItem> Items { get; } = [];
    public Dictionary<int, List<AdoRevision>> Revisions { get; } = [];
    public List<IterationNode> Iterations { get; } = [];
    public Dictionary<string, List<string>> States { get; } = [];
    public Exception? FailWith { get; set; }          // thrown by every call when set
    public int ThrottleWaits { get; set; }            // tests set it to simulate throttling
    public List<string> Calls { get; } = [];          // e.g. "GetRevisions:100"
}
public static class DemoDataset { public static FakeAdoClient Build(DateOnly today); }
```

Requests (`{project}` is the project URL without a trailing slash or anything from `/_` on; `{org}` is `{project}` minus its last segment):

| Method | Request |
|---|---|
| `Find*` | `POST {project}/_apis/wit/wiql?api-version=7.1`, body `{"query": "..."}`. Query: `SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] IN ('A','B') AND ...` with `[System.ChangedDate] >= 'yyyy-MM-dd'`, or `[System.CreatedDate] >= '…' AND [System.CreatedDate] < '…'`. Single quotes in names are doubled. Returns `workItems[].id`. Exactly 20,000 results throws `AdoRequestException` ("result truncated"). |
| `GetWorkItemsAsync` | `POST {org}/_apis/wit/workitemsbatch?api-version=7.1`, 200 ids per call, body `{"ids":[…],"$expand":"Relations","errorPolicy":"Omit"}`. Null entries in `value` are skipped. Only relations whose `rel` starts with `System.LinkTypes.` become `AdoRelation`; the target id is the last URL segment. |
| `GetRevisionsAsync` | `GET {org}/_apis/wit/workItems/{id}/revisions?$top=200&$skip={n}&api-version=7.1`, repeated until a page has fewer than 200 entries. |
| `GetIterationsAsync` | `GET {project}/_apis/wit/classificationnodes/iterations?$depth=14&api-version=7.1`. The tree is flattened, the root included. `Start`/`Finish` come from `attributes.startDate`/`finishDate` as UTC dates. Paths go through `NormalizeIterationPath`. |
| `GetStatesAsync` | `GET {project}/_apis/wit/workitemtypes/{type}/states?api-version=7.1`, returns `value[].name`. |

- **Auth:** header `Authorization: Basic base64(":" + pat)`.
- **`NormalizeIterationPath`:** `\Demo\Iteration\2026-03` → `Demo\2026-03`; `\Demo\Iteration` → `Demo`.
- **`ToWorkItem`:** reads `System.WorkItemType`, `System.Title`, `System.State`, `System.CreatedDate`, `System.ChangedDate`, `System.AreaPath`, `System.IterationId`, `System.IterationPath`, the estimate field and `Microsoft.VSTS.Common.Severity`. `ParentId` is the target of the `Parent` relation. `Reason` is `System.Reason`. `IsGone` is false. `ToRevision` reads the estimate field too.
- **Allowed hosts:** the `AdoHttpClient` constructor throws `ArgumentException` when `AdoUrl.IsAllowedProjectUrl` is false. Every request URL is built from the project URL; a URL found in a response is never requested.
- **Redirects:** the client is used with an `HttpClient` whose handler has `AllowAutoRedirect = false` (Task 9 wires it). Any 3xx response throws `AdoRequestException`.
- **Iteration depth:** if a node at depth 14 has `hasChildren` true, `GetIterationsAsync` throws `AdoRequestException` ("iteration tree deeper than expected").
- **Assignee key:** `System.AssignedTo` may be an object or a string. For an object the key is its `id`, else `uniqueName`, else `displayName`. For a string the key and display name are the string. Missing means null.
- **Retry:** on 429 wait `Retry-After` seconds (30 if absent, capped at 300) through the `delay` function, then repeat.
- **Pacing:** before each request, if less than `60 / maxRequestsPerMinute` seconds have passed (by `time`) since the previous request was sent, wait the difference through `delay`. This spacing wait is not a throttle wait.
- **Near-limit pause:** after a successful response that carries both `X-RateLimit-Remaining` and `X-RateLimit-Limit`, if remaining < 20% of limit, wait before the next request until `X-RateLimit-Reset` (epoch seconds), or 30 seconds when that header is missing or unparsable; never more than 300 seconds, never less than 0. Missing or unparsable rate-limit headers are ignored, never an error.
- **`ThrottleWaits`** goes up by one for each near-limit pause, each wait caused by `Retry-After` on a successful response, and each 429 wait. All waits go through `delay`, so tests never sleep.
- **`DemoDataset`:** monthly sprints for the 8 months up to `today` under `Demo`, one archive node holding the oldest three, two undated project iterations, 3 features plus one "Support" feature, about 30 stories and 40 bugs across 4 developers, a QA and a BA, with states `New`, `Coding`, `Awaiting Test`, `Closed`, `Removed`. It must include at least one bug of each kind: single related story, two related stories under different features, two under the same feature, no links, related only to a bug, under the Support feature, and a story with two developers.

**Steps:**

- [ ] **Step 1: Write the fixtures and failing tests.** Fixtures follow the public API reference response shapes, with invented content.

| Test | Expect |
|---|---|
| `FindChangedSince_PostsWiqlAndReturnsIds` | request URL and body as above for types `["Bug","User Story"]`, since 2026-03-01; returns the fixture ids |
| `Find_EscapesQuotesInTypeNames` | type `O'Brien` appears as `'O''Brien'` |
| `GetWorkItems_BatchesBy200_AndSkipsNulls` | 450 ids → 3 requests of 200, 200, 50; a null in `value` is skipped |
| `GetWorkItems_KeepsOnlyWorkItemRelations` | fixture with Related, Parent, ArtifactLink, AttachedFile → two relations |
| `GetRevisions_FollowsPagesUntilShort` | page 1 has 200, page 2 has 3 → 203 revisions, 2 requests |
| `GetIterations_FlattensAndNormalises` | fixture tree → paths `Demo`, `Demo\Past`, `Demo\Past\2026-01`, …; dates as `DateOnly` |
| `GetStates_ReturnsNames` | fixture → `["New","Coding","Closed"]` |
| `SignInPage_ThrowsAuthentication` | 203 with `text/html` → `AdoAuthenticationException` |
| `Unauthorized_ThrowsAuthentication` | 401 → `AdoAuthenticationException` |
| `TooManyRequests_WaitsAndRetries` | 429 with `Retry-After: 7`, then 200 → one delay of 7 s, result returned |
| `TooManyRequests_GivesUpAfterFive` | always 429 → `AdoRequestException` after 5 retries |
| `Pacing_SpacesRequests` | `maxRequestsPerMinute: 120`, fake time not advancing; three calls → two spacing delays of 0.5 s; `ThrottleWaits == 0` |
| `Pacing_NoDelayWhenEnoughTimePassed` | fake time advanced 2 s between calls → no delay |
| `NearLimit_PausesUntilReset` | response with `X-RateLimit-Limit: 200`, `X-RateLimit-Remaining: 30`, `X-RateLimit-Reset` 45 s ahead of fake time → the next call is preceded by a 45 s delay; `ThrottleWaits == 1` |
| `NearLimit_NotTriggeredAboveThreshold` | `Remaining: 150` of `200` → no pause; `ThrottleWaits == 0` |
| `NearLimit_CapsAndDefaults` | reset 2,000 s ahead → 300 s delay; reset header missing → 30 s delay; reset in the past → no delay |
| `RateLimitHeaders_GarbageIsIgnored` | `X-RateLimit-Remaining: abc` → no pause, no exception |
| `ThrottleWaits_CountsRetryAfterAnd429` | one 200 with `Retry-After: 5`, then one 429 followed by 200 → `ThrottleWaits == 2` |
| `ServerError_MessageOmitsPat` | 500 → `AdoRequestException` whose message lacks the PAT |
| `Mapper_ReadsFieldsAndParent` | fixture item → every `WorkItem` field as listed above |
| `Mapper_AssigneeObjectStringAndMissing` | keys: the object's `id`; the raw string; null |
| `Fake_FiltersLikeTheRealQueries` | changed-since and created-between each return the matching ids |
| `Constructor_RejectsDisallowedHosts` | `http://dev.azure.com/o/p`, `https://example.test/o/p`, `https://dev.azure.com.evil.test/o/p` → `ArgumentException`; `https://dev.azure.com/o/p` and `https://o.visualstudio.com/p` are accepted |
| `Redirect_IsAnErrorAndNotFollowed` | 302 with a `Location` header → `AdoRequestException`; the stub saw exactly one request |
| `GetIterations_FailsWhenTreeIsCutShort` | a depth-14 node with `hasChildren: true` → `AdoRequestException` |
| `Mapper_ReadsReasonAndRevisionEstimate` | fixture bug with `System.Reason = "Duplicate"`; revision with Story Points 5 → `Reason == "Duplicate"`, `Estimate == 5` |
| `Demo_ContainsEveryBugKind` | each kind listed above is present; no string contains `@` outside `example.test` |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement the client, mapper, fake and demo dataset.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(ado): Azure DevOps client, fake client and demo dataset`.

---

### Task 8: Scanner

**Goal:** The scan pipeline of §7.1 and the month-by-month backfill of §7.2, tested against `FakeAdoClient`.

**Files:**
- Create: `src/BugTracker.App/Scanning/IAdoClientFactory.cs`, `src/BugTracker.App/Scanning/Scanner.cs`
- Create: `tests/BugTracker.App.Tests/ScannerFixture.cs`
- Test: `tests/BugTracker.App.Tests/ScannerTests.cs`

**Acceptance Criteria:**
- [ ] A regular scan runs the seven steps of §7.1 and stores attributions
- [ ] Once a day a regular scan re-fetches every stored bug and every stored ancestor of a bug, which picks up link changes that did not move the changed date and marks deleted, moved or retyped bugs as gone
- [ ] A link added to an already-scanned bug changes its attribution on the next scan
- [ ] Related items and revisions are fetched for in-scope bugs only, so the scan never walks further along the Related graph than one hop from an in-scope bug
- [ ] Candidate and reviewed causes are kept fresh: their histories are refetched when behind, and the daily reconcile marks a deleted, moved or retyped cause as gone
- [ ] For every in-scope bug that needs review, the other stories under its parent are stored with their histories
- [ ] Revisions are fetched only when the stored revision number is behind
- [ ] The watermark moves only when the scan succeeds; an authentication failure is recorded as `AuthFailed`
- [ ] A scan uses one client for all its requests, and records how many times that client had to wait for rate limiting
- [ ] Backfill handles one calendar month per call and remembers where it is; scheduling a backfill while one is pending widens the range and never drops pending months

**Verify:** `dotnet test tests/BugTracker.App.Tests --filter "FullyQualifiedName~Scanner"` → all pass.

**Interfaces:**

```csharp
public interface IAdoClientFactory { IAdoClient Create(); }   // throws AdoAuthenticationException when no PAT is stored

public sealed class Scanner {
    public Scanner(TrackerStore store, IAdoClientFactory ado, TimeProvider time, ILogger<Scanner> log);
    public Task<ScanRun> RunRegularAsync(CancellationToken ct);
    public Task<ScanRun?> RunBackfillMonthAsync(CancellationToken ct);      // null when no backfill is pending
    public Task EnsureLoadedAsync(IReadOnlyCollection<int> ids, CancellationToken ct);  // items, links and revisions
    public Task RecomputeAsync(CancellationToken ct);                       // re-run the engine, store attributions
    public Task ScheduleBackfillAsync(DateOnly from, DateOnly until);       // merges with any pending backfill; clears BackfillCancelled
    public Task LoadSiblingsAsync(int bugId, CancellationToken ct);         // stores the story-type children of the bug's parent, with revisions
}
```

Pipeline, shared by both scan kinds once the ids are found:

1. Replace stored iterations from `GetIterationsAsync`.
2. Find ids.
   - Regular, two queries, because a query returns bare ids: `FindChangedSinceAsync(BugTypes, since)`, keeping every id; and `FindChangedSinceAsync(StoryTypes, since)`, keeping only ids already stored. `since` is the watermark minus one day, or today when there is no watermark (Task 10 sets the watermark to the setup day when the app is first configured).
   - Daily reconcile, regular scans only: when `ScanState.LastReconcile` is before today, also add every stored bug-type id, every stored item that is an ancestor of a stored bug, and every stored **cause item**. A cause item is a `Related` target of an in-scope bug whose type is a story type or a bug type, or an item chosen in an effective review decision.
   - Backfill: `FindCreatedBetweenAsync(BugTypes, monthStart, nextMonthStart)`.
3. Fetch and upsert those items with their links. A stored bug that was asked for and either was not returned, came back with a type outside `BugTypes`, or has `AdoMapper.ProjectOf` different from `AdoUrl.ProjectName(ProjectUrl)`, goes to `MarkGoneAsync` instead. A bug that comes back normally has `IsGone` false again. During a reconcile the same applies to cause items: one that is not returned, is in another project, or now has a type that is neither a story type nor a bug type, is marked gone.
4. For every stored bug-type item, fetch and upsert any missing item in its chain of parents (up to 20 levels). Then load a snapshot and evaluate `ScopeRules` for every stored bug. For the **in-scope bugs only**, fetch and upsert any `Related` target that is not stored. Ids the client does not return are skipped. A related bug stored this way is not expanded further unless it is itself in scope.
5. For every cause item (defined in step 2), fetch revisions when `GetStoredRevsAsync` is below the item's `Rev`. Upsert the people found. Then run `AttributionEngine.Run` in memory, and for every bug it reports as `NeedsReview`, do what `LoadSiblingsAsync` does: take the `Child` links of the bug's parent, fetch and upsert the children not yet stored, and fetch revisions for the story-type children that are behind. A bug with no parent has no siblings. Stories stored this way are "already stored", so later change queries keep them current.
6. `RecomputeAsync`.
7. Add a `ScanRun`. One client from `IAdoClientFactory.Create()` serves the whole scan, so its pacing applies across every request; when its `ThrottleWaits` is above zero, the run's `Detail` is `throttled N times` (failed runs record it too). On success a regular scan sets the watermark to the scan's start date (UTC), and `LastReconcile` to that date if it reconciled; a backfill advances `BackfillNextMonth` by one month and clears it once it passes `BackfillUntil`.

Any exception ends the scan with `Failed` (`AuthFailed` for `AdoAuthenticationException`), stores the message in `Error`, and leaves the scan state unchanged. Cancellation gives `Cancelled`.

`ScheduleBackfillAsync(from, until)`: with no backfill pending, `BackfillNextMonth` is the first day of `from`'s month and `BackfillUntil` is `until`. With one pending, `BackfillNextMonth` becomes the earlier of the two starts and `BackfillUntil` the later of the two ends, so no waiting month is lost (months already done may be repeated, which is harmless). Either way `BackfillCancelled` is cleared.

**Steps:**

- [ ] **Step 1: Write `ScannerFixture` and the failing tests.** The fixture gives each test a temp-file store, a `FakeAdoClient`, a `FakeTimeProvider`, and settings with the demo state map and `dev-a`/`dev-b` ticked as developers.

| Test | Expect |
|---|---|
| `FirstScan_StoresBugStoryAndAttribution` | fake has feature, story (dev-a) and related bug created today → one `Attributed` attribution for dev-a; run `Succeeded`; watermark = today |
| `OldBugChangedToday_IsStoredButOutOfScope` | bug created a year ago, changed today → stored, `OutOfScope` / `BeforeStartDate`, and its related items are never fetched |
| `Reconcile_PicksUpSilentLinkChange` | scan; add a Related link to the bug in the fake **without** changing its changed date or rev; advance the clock one day; scan → attribution goes from `NeedsReview` to `Attributed` |
| `Reconcile_MarksDeletedBugGone` | scan; remove the bug from the fake; next day's scan → still stored, `IsGone`, attribution `OutOfScope` / `Gone` |
| `Reconcile_MarksRetypedBugGone` | scan; change the bug's type to `Task` in the fake; next day's scan → `OutOfScope` / `Gone` |
| `Reconcile_MarksMovedBugGone` | scan; set the bug's `System.TeamProject` to `Other` in the fake; next day's scan → `OutOfScope` / `Gone` |
| `Reconcile_RefreshesMovedFeature` | scan; re-parent the bug's feature under an epic listed in `ExcludedAncestorIds`, without touching the bug; next day's scan → `OutOfScope` / `ExcludedAncestor` |
| `Reconcile_RunsOncePerDay` | two scans on the same day after the first reconcile → `Calls` shows the stored bugs were re-fetched once |
| `UnknownStories_AreNotStored` | a changed story no bug relates to → not stored, and `Calls` shows it was never fetched |
| `OutOfScopeRelatedBug_IsNotExpanded` | in-scope bug 500 is related to bug 400 (created and closed before the start date), which is related to story 300 → 400 is stored and `OutOfScope`; 300 is not stored; `Calls` has no `GetRevisions:300`; a second scan changes nothing |
| `LateLink_IsPickedUpOnNextScan` | scan; then add a Related link to the bug in the fake and bump its changed date and rev; scan → attribution goes from `NeedsReview` to `Attributed` |
| `Revisions_FetchedOnlyWhenBehind` | two scans with nothing changed → `Calls` has one `GetRevisions:{storyId}` |
| `ChangedStory_RefetchesRevisions` | scan with story 100 (dev-a, finished 2026-01-31) and bug 500 raised 2026-02-10. Then in the fake: on 2026-03-05 the story goes back to Coding under dev-b (rev bumped), and bug 501, raised 2026-03-20, is related to it. Second scan refetches the story's revisions → bug 500 still has one share (dev-a); bug 501 has two shares of 0.5 (dev-a, dev-b) |
| `ReviewedCause_StaysFresh` | review attributes bug 500 to story 101, which no bug is related to; later 101's rev is bumped in the fake → the next scan refetches `GetRevisions:101` |
| `Reconcile_MarksRetypedCauseGone` | scan; change related story 100's type to `Task` in the fake; next day's scan → 100 is `IsGone`; bug 500 goes from `Attributed` to `NeedsReview` / `NoRelatedStory` |
| `NeedsReviewBug_GetsSiblingsStored` | bug 500 with no related links under feature 10, which also has stories 101 and 102 in the fake → after the scan both are stored with revisions |
| `AttributedBug_DoesNotLoadSiblings` | bug 500 settled by the single-related-story rule; feature 10 has another story 102 → 102 is not stored |
| `ScheduleBackfill_MergesWithPending` | pending June to December with only June done (next month July); schedule January to June → next month January, until December; `BackfillCancelled` false |
| `UnreadableLinkTarget_DoesNotFailScan` | bug related to id 9999 that the fake does not have → run `Succeeded`; bug `NeedsReview` |
| `ParentChain_IsStored` | bug → feature → epic → all three stored |
| `AuthFailure_IsRecorded_AndWatermarkKept` | `FailWith = new AdoAuthenticationException()` → run `AuthFailed`; watermark unchanged |
| `Failure_MidScan_KeepsWatermark` | fake throws on `GetRevisions` → run `Failed` with `Error` set; watermark unchanged |
| `ThrottleWaits_AreRecordedOnTheRun` | fake's `ThrottleWaits = 3` → run `Detail == "throttled 3 times"`; with 0 → `Detail` is null |
| `OneClientPerScan` | a counting factory → `Create()` was called exactly once for a regular scan that fetched items, related items and revisions |
| `Backfill_OneMonthPerCall_ThenDone` | schedule 2026-01-10 until 2026-03-15; three calls process January, February, March bugs; fourth call returns null |
| `Backfill_ResumesAfterRestart` | one call, then a new `Scanner` over the same store → next call processes February |
| `Recompute_AppliesSettingsChange` | exclude the bug's feature in settings, `RecomputeAsync` → attribution `OutOfScope` |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement `Scanner`.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(app): scanner pipeline and backfill`.

---

### Task 9: Application host, scan scheduling and tray

**Goal:** The executable: web host bound to loopback with the request guard, PAT storage, single instance, scheduled scans, tray icon, demo mode, and the status and scan endpoints (§5, §7.3).

**Files:**
- Create: `src/BugTracker.App/AppOptions.cs`, `AppPaths.cs`, `AppHost.cs`; modify `Program.cs`
- Create: `src/BugTracker.App/Security/LocalRequestGuard.cs`, `ICredentialStore.cs`, `WindowsCredentialStore.cs`, `InMemoryCredentialStore.cs`
- Create: `src/BugTracker.App/Scanning/AdoClientFactory.cs`, `ScanCoordinator.cs`
- Create: `src/BugTracker.App/Tray/TrayApplicationContext.cs`, `TrayIcons.cs`, `StartupRegistration.cs`
- Create: `src/BugTracker.App/Api/StatusEndpoints.cs`, `Api/Dtos.cs`
- Create: `tests/BugTracker.App.Tests/TestApp.cs`
- Test: `tests/BugTracker.App.Tests/LocalRequestGuardTests.cs`, `StatusEndpointsTests.cs`, `ScanCoordinatorTests.cs`

**Acceptance Criteria:**
- [ ] The server listens on `http://127.0.0.1:{Port}` only and serves `wwwroot` with a fallback to `index.html` for non-API paths
- [ ] The request guard enforces the Host and `X-BugTracker` rules from Global Constraints
- [ ] Every response carries `Content-Security-Policy: frame-ancestors 'none'`, and the `HttpClient` used for Azure DevOps does not follow redirects
- [ ] `POST /api/scan` starts a scan and returns 202, or 409 when a scan or backfill step is running
- [ ] `GET /api/status` reports configured, PAT presence, scanning, last scan, backfill progress, unmapped states and demo mode
- [ ] The coordinator runs a regular scan at start and every `ScanIntervalMinutes`, and one backfill month at a time between them unless cancelled
- [ ] `--demo` runs against `DemoDataset` with an in-memory PAT store, a temp data directory, and settings pre-filled so the dashboard has data; `--demo-fresh` is the same without the pre-filled settings, so the setup wizard runs against the fake
- [ ] A second launch opens the dashboard and exits
- [ ] `ScanCoordinator.RunExclusiveAsync` lets other writers wait on the same gate as scans
- [ ] `WindowsCredentialStore` round-trips a secret, and `AdoClientFactory` throws `AdoAuthenticationException` when no PAT is stored
- [ ] The environment variable `BUGTRACKER_DATA_DIR` overrides the data directory

**Verify:** `dotnet test tests/BugTracker.App.Tests` → all pass. Then `dotnet run --project src/BugTracker.App -- --demo`; `curl http://127.0.0.1:5088/api/status` → JSON with `"demo":true` and `"configured":true`. With it running, confirm by hand that the tray icon appears, "Scan now" updates the last-scan line without an error, and Exit closes the process.

**Interfaces:**

```csharp
public sealed class AppOptions {
    public string DataDirectory { get; init; } = AppPaths.DefaultDataDirectory;   // %LOCALAPPDATA%\AzureDevOpsBugHistoryTracker
    public bool Demo { get; init; }
    public bool DemoPrefill { get; init; } = true;                  // false for --demo-fresh
    public bool RunScheduler { get; init; } = true;
    public ICredentialStore? CredentialStore { get; init; }         // test override
    public IAdoClientFactory? AdoClientFactory { get; init; }       // test override
    public TimeProvider? TimeProvider { get; init; }                // test override
    public Action<WebApplicationBuilder>? Configure { get; init; }  // tests call UseTestServer here
}
public static class AppHost { public static WebApplication Build(AppOptions options); }

public interface ICredentialStore { string? ReadPat(); void WritePat(string pat); void DeletePat(); }
public sealed class WindowsCredentialStore : ICredentialStore {
    public WindowsCredentialStore(string targetName = "AzureDevOpsBugHistoryTracker:PAT");
}
public sealed class AdoClientFactory : IAdoClientFactory {      // real AdoHttpClient from stored settings and PAT
    public AdoClientFactory(TrackerStore store, ICredentialStore credentials, IHttpClientFactory http);
}

public sealed class ScanCoordinator : BackgroundService {
    public bool IsScanning { get; }
    public bool TryRequestScan();            // false when busy
    public Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);  // waits for the gate
    public Task RunOnceAsync(CancellationToken ct);   // one regular scan plus pending backfill months; used by tests
    public event Action<ScanRun>? ScanFinished;
}

// Api/Dtos.cs
public sealed record BackfillDto(bool Pending, DateOnly? NextMonth, DateOnly? Until, bool Cancelled);
public sealed record UnmappedStateDto(string Type, string State);
public sealed record StatusDto(bool Configured, bool HasPat, bool Scanning, ScanRun? LastScan,
    BackfillDto Backfill, IReadOnlyList<UnmappedStateDto> UnmappedStates, bool Demo);
```

- **Endpoints:** `GET /api/status`, `POST /api/scan`, `GET /api/scans` (latest 50 `ScanRun`), `POST /api/backfill/cancel`, `POST /api/backfill/resume`.
- **Configured** means: `ProjectUrl` is set, a PAT is stored, and `States` is not empty.
- **Project URLs in tests and demo mode** use an allowed host: `https://dev.azure.com/demo-org/Demo`. Nothing is ever sent there, because tests and demo mode use `FakeAdoClient`.
- **Azure DevOps `HttpClient`:** registered as a named client whose primary handler has `AllowAutoRedirect = false`; `AdoClientFactory` uses it, and passes `settings.MaxRequestsPerMinute` to the client.
- **Unmapped states:** distinct (type, state) pairs for which `StateMap.Categorize` returns null, taken from the current state of stored bug-type and story-type items and from every stored revision of those items (using the item's current type).
- **JSON:** camelCase, enums as strings, `DateOnly` as `yyyy-MM-dd`.
- **Coordinator:** one `SemaphoreSlim(1)` guards every scan and backfill step. It does nothing while the app is not configured. Scan failures never stop the loop.
- **One cycle (`RunOnceAsync`):** run a regular scan; then run backfill months one at a time while one is pending and not cancelled. Stop the cycle early when a backfill month does not succeed (it is retried next cycle, never immediately), when `ScanIntervalMinutes` has passed since the cycle's regular scan started (so the next regular scan is not delayed), or on cancellation, which is checked between months. The background loop runs a cycle, then waits until the next regular scan is due or `TryRequestScan` is called.
- **`Program.Main`** is `[STAThread]`. It takes a named mutex (`Local\AzureDevOpsBugHistoryTracker`); if already held, it opens `http://127.0.0.1:{Port}/` in the default browser and exits. Otherwise it builds and starts the host, runs `Application.Run(new TrayApplicationContext(...))`, then stops the host. `Main` is synchronous: it starts and stops the host with `GetAwaiter().GetResult()` and never awaits, so it stays on the STA thread. The tray context captures the Windows Forms `SynchronizationContext` when it is created and posts every `ScanFinished` update through it; no tray or menu object is touched from a background thread. Exit calls `Application.ExitThread()`; the host is stopped after `Application.Run` returns.
- **Tray:** menu items Open dashboard, Scan now, a disabled line with the last scan's local time and result, Exit. Icons are drawn at runtime by `TrayIcons` (no binary assets): one normal, one for a failed last scan. A scan ending `AuthFailed` shows the text "PAT invalid or expired".
- **`StartupRegistration.Apply(bool enabled)`** adds or removes the `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `AzureDevOpsBugHistoryTracker`.
- **`TestApp`** builds the host with a temp data directory, `InMemoryCredentialStore`, a `FakeAdoClient` factory, `RunScheduler = false` and `UseTestServer`, and exposes an `HttpClient` that sends `X-BugTracker: 1`.

**Steps:**

- [ ] **Step 1: Write `TestApp` and the failing tests.**

| Test | Expect |
|---|---|
| `Guard_RejectsForeignHost` | `Host: evil.example` → 403 |
| `Guard_AllowsLocalhostAndLoopback` | `Host: localhost` and `Host: 127.0.0.1:5088` → not 403 |
| `Guard_RejectsPostWithoutHeader` | `POST /api/scan` without `X-BugTracker` → 403 |
| `Guard_AllowsGetWithoutHeader` | `GET /api/status` without the header → 200 |
| `Responses_ForbidFraming` | `GET /api/status` and `GET /` both carry `Content-Security-Policy` containing `frame-ancestors 'none'` |
| `AdoHttpClient_DoesNotFollowRedirects` | the named `HttpClient` registered for Azure DevOps has a primary handler with `AllowAutoRedirect == false` |
| `Status_NotConfiguredOnFreshStore` | `configured == false`, `hasPat == false`, `lastScan == null` |
| `Status_ListsUnmappedStates` | stored bug in state `Brand New State` not in the map → `unmappedStates` contains it |
| `Status_ListsUnmappedHistoricalStates` | stored story now `Closed` (mapped) with a revision in `Retired Coding` (not mapped) → `unmappedStates` contains `User Story` / `Retired Coding` |
| `Coordinator_FailedBackfillMonth_IsNotRetriedInTheSameCycle` | backfill pending; the fake fails every backfill query → one `RunOnceAsync` records exactly one failed backfill run; the cursor has not moved |
| `Coordinator_YieldsToRegularScanWhenIntervalPasses` | three months pending; the fake time provider advances past `ScanIntervalMinutes` during the first month → the cycle ends after that month; the next cycle starts with a regular scan |
| `Scan_Returns202_ThenStatusShowsLastScan` | configured app; `POST /api/scan`, wait for `ScanFinished` → `lastScan.result == "Succeeded"` |
| `Scan_Returns409_WhenBusy` | fake client blocks inside a call; second `POST /api/scan` → 409; after release exactly one `ScanRun` exists |
| `Coordinator_SkipsWhenNotConfigured` | `RunOnceAsync` on a fresh store → no `ScanRun` |
| `Coordinator_RunsBackfillMonthsUntilDone` | backfill scheduled over three months; `RunOnceAsync` → one regular run and three backfill runs |
| `Coordinator_StopsBackfillWhenCancelled` | `POST /api/backfill/cancel` then `RunOnceAsync` → no backfill run; after `resume` they run |
| `Coordinator_SurvivesFailedScan` | fake throws, then succeeds → second `RunOnceAsync` records `Succeeded` |
| `RunExclusive_WaitsForRunningScan` | fake client blocks inside a scan; `RunExclusiveAsync` work has not started; after release it runs and returns its value |
| `WindowsCredentialStore_RoundTrip` | target `AzureDevOpsBugHistoryTracker:Test:{guid}`: read is null, write then read returns the value, delete then read is null (always delete in cleanup) |
| `AdoClientFactory_ThrowsAuthWithoutPat` | settings with a project URL, empty credential store → `Create()` throws `AdoAuthenticationException` |
| `AdoClientFactory_BuildsClientWithPat` | PAT stored → `Create()` returns an `AdoHttpClient` |

- [ ] **Step 2:** Run `dotnet test tests/BugTracker.App.Tests` → fails.
- [ ] **Step 3:** Implement the host, guard, credential stores, factory, coordinator, endpoints, tray and `Program.Main`.
- [ ] **Step 4:** Run the tests → pass. Run the demo check in Verify.
- [ ] **Step 5:** Commit: `feat(app): host, request guard, scan scheduling, tray and demo mode`.

---

### Task 10: Settings, connection and people API

**Goal:** Endpoints behind first-run setup and the settings page (§9.1, §9.4, §9.5).

**Files:**
- Create: `src/BugTracker.App/Api/SettingsEndpoints.cs`, `src/BugTracker.App/Api/PeopleEndpoints.cs`; modify `Api/Dtos.cs`, `AppHost.cs`
- Test: `tests/BugTracker.App.Tests/SettingsEndpointsTests.cs`, `PeopleEndpointsTests.cs`

**Acceptance Criteria:**
- [ ] The PAT can be written through the API and is never present in any response
- [ ] Saving settings re-runs attribution and requests a scan, so bugs newly in scope get their causes fetched
- [ ] Changing the bug types, story types or estimate field is reported back as needing a backfill, and an endpoint starts one from the tracking start date to today
- [ ] Moving `TrackingStartDate` earlier schedules a backfill from the new date to the old one; the first save with a past date schedules one from that date to today
- [ ] The first save that makes the app configured sets the scan watermark to today
- [ ] The connection test reports success, authentication failure, and other failures distinctly
- [ ] The people list marks who has held an item in an In development state
- [ ] A save that arrives during a scan waits for it and is then applied
- [ ] A project URL that `AdoUrl.IsAllowedProjectUrl` rejects is refused, by save and by the connection test, before any request is made
- [ ] Changing the project URL once data is stored needs an explicit reset, which clears stored data
- [ ] The states endpoint also returns states found only in stored history, and a reasons endpoint lists the closing reasons found on stored bugs

**Verify:** `dotnet test tests/BugTracker.App.Tests --filter "FullyQualifiedName~SettingsEndpoints|FullyQualifiedName~PeopleEndpoints"` → all pass.

**Interfaces:**

| Endpoint | Body / result |
|---|---|
| `GET /api/settings` | `{ settings: TrackerSettings, hasPat: bool }` |
| `PUT /api/settings` | body `{ settings: TrackerSettings, pat?: string, resetData?: bool }`; 200 with the same shape as GET; 400 with `{ error }` when `ProjectUrl` fails `AdoUrl.IsAllowedProjectUrl`, `ScanIntervalMinutes < 5`, `MaxRequestsPerMinute` is outside 10 to 600, or `Port` is outside 1024 to 65535; 409 with `{ error, needsReset: true }` when `ProjectUrl` differs from the stored one, work items are stored, and `resetData` is not true. With `resetData: true` it calls `ResetDataAsync`, saves, and then initialises exactly as a first configuration does: watermark = today, and a backfill from `TrackingStartDate` to today when that date is in the past. Every successful save calls `ScanCoordinator.TryRequestScan()` after re-running attribution. The response also carries `backfillSuggested: bool`, true when `BugTypes`, `StoryTypes` or `EstimateField` changed and data is stored. |
| `POST /api/backfill/start` | no body; schedules a backfill from `TrackingStartDate` to today (merging with any pending one) and returns the status `BackfillDto`; 409 when the app is not configured |
| `POST /api/connection/test` | body `{ projectUrl: string, pat?: string }` (stored PAT when omitted); result `{ ok: bool, kind: "Ok"\|"Auth"\|"BadUrl"\|"Other", error?: string }` |
| `GET /api/ado/states` | `[{ type: string, states: [{ name: string, historicalOnly: bool }] }]` for each configured bug and story type: the type's live states, plus states seen in stored items and revisions of that type that are no longer among them |
| `GET /api/settings/reasons` | `string[]`: distinct `Reason` values on stored bug-type items, sorted |
| `GET /api/people` | `[{ key, displayName, isDeveloper, isActive, isMe, seenInDevelopment }]`, those seen in development first, then by name |
| `PUT /api/people/{key}` | body `{ isDeveloper, isActive, isMe }`; 404 for an unknown key; re-runs attribution |

The connection test calls `GetIterationsAsync` with a client built from the given values. `StartWithWindows` changes call `StartupRegistration.Apply`, skipped in demo mode and when a test credential store is in use.

**Steps:**

- [ ] **Step 1: Write the failing tests.**

| Test | Expect |
|---|---|
| `Put_StoresPat_AndNeverReturnsIt` | PUT with `pat: "secret-token"` → response and a following GET do not contain `secret-token`; `hasPat == true`; the credential store holds it |
| `Put_WithoutPat_KeepsStoredPat` | second PUT without `pat` → credential store unchanged |
| `Put_RejectsBadUrl` | `projectUrl: "not a url"` → 400; `"https://example.test/o/p"` → 400; nothing is sent to the fake |
| `Test_ReportsBadUrl_WithoutCallingOut` | `projectUrl: "http://dev.azure.com/o/p"` → `{ ok: false, kind: "BadUrl" }`; the fake's `Calls` is empty |
| `Put_ChangedProjectUrl_NeedsReset` | scanned data; PUT with another allowed URL → 409 with `needsReset`; with `resetData: true` → 200, no work items or reviews stored |
| `Reset_InitialisesLikeFirstSetup` | today 2026-12-01, `TrackingStartDate` 2026-01-01 unchanged; PUT a new project URL with `resetData: true` → watermark 2026-12-01; backfill pending from 2026-01-01 until 2026-12-01 |
| `Put_RequestsAScan` | configured app; PUT any valid change → a `ScanRun` is recorded after the save without calling `POST /api/scan` |
| `Put_TypeChange_SuggestsBackfill` | scanned data; PUT adding `Defect` to `bugTypes` → `backfillSuggested == true`; a PUT changing only `scanIntervalMinutes` → false |
| `BackfillStart_SchedulesFromStartDateToToday` | start 2026-03-10, today 2026-12-01 → backfill pending, `nextMonth` 2026-03-01, `until` 2026-12-01 |
| `Put_EarlierStartDate_DuringPendingBackfill_KeepsPendingMonths` | pending June to December with next month July; PUT start date 2026-01-01 → next month 2026-01-01, until December |
| `States_IncludeHistoricalOnes` | fake's live states lack `Retired Coding`, but a stored revision has it → returned with `historicalOnly: true` |
| `Reasons_ListsDistinctValues` | stored bugs with reasons `Fixed`, `Duplicate`, `Fixed`, null → `["Duplicate","Fixed"]` |
| `Put_RejectsTinyInterval` | `scanIntervalMinutes: 1` → 400 |
| `Put_RejectsRequestRateOutOfRange` | `maxRequestsPerMinute: 5` → 400; `601` → 400; `60` → 200 |
| `Put_ReRunsAttribution` | scanned data with one attributed bug; PUT adding its feature to `excludedAncestorIds` → that bug's attribution is `OutOfScope` |
| `Put_EarlierStartDate_SchedulesBackfill` | start 2026-06-01 → PUT 2026-01-01 → status backfill `pending`, `nextMonth` 2026-01-01, `until` 2026-06-01 |
| `FirstPut_WithPastDate_SchedulesBackfillToToday` | fresh store, today 2026-12-01, start 2026-01-01 → backfill until 2026-12-01 |
| `FirstPut_SetsWatermarkToToday` | fresh store, today 2026-12-01; PUT a complete configuration → scan state watermark is 2026-12-01; a later PUT does not move it |
| `Test_ReportsOk` | fake client works → `{ ok: true, kind: "Ok" }` |
| `Test_ReportsAuth` | fake throws `AdoAuthenticationException` → `{ ok: false, kind: "Auth" }` |
| `Test_ReportsOther_WithoutPat` | fake throws `AdoRequestException` → `kind: "Other"`; `error` lacks the PAT |
| `States_ReadsEachConfiguredType` | fake states for `Bug` and `User Story` → both returned |
| `People_FlagsSeenInDevelopment` | dev-a held a story in `Coding`; ba-a only in `New` → flags true / false; dev-a listed first |
| `PutPerson_UpdatesFlags_AndReRuns` | tick dev-a as developer → a bug previously `NoDeveloperFound` becomes `Attributed` |
| `PutPerson_UnknownKey_404` | 404 |
| `PutPerson_DuringScan_WaitsAndIsApplied` | fake client blocks inside a scan; PUT ticking dev-a is sent and has not completed; release the scan → PUT returns 200 and the final attributions count dev-a as a developer |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement the endpoints.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(app): settings, connection test and people endpoints`.

---

### Task 11: Review API

**Goal:** Candidate listing, review decisions with snapshots, the blind spot-check of automatic attributions, and the export (§6.7, §6.8, §9.3).

**Files:**
- Create: `src/BugTracker.Core/Engine/ReviewCandidates.cs`, `src/BugTracker.App/Api/ReviewEndpoints.cs`; modify `Api/Dtos.cs`, `AppHost.cs`
- Test: `tests/BugTracker.Core.Tests/ReviewCandidatesTests.cs`, `tests/BugTracker.App.Tests/ReviewEndpointsTests.cs`

**Acceptance Criteria:**
- [ ] Candidates are listed in the order: related stories, related bugs, sibling stories (most recently finished first)
- [ ] No GET in this task calls Azure DevOps or writes to the store; loading missing siblings and looking up an id are POSTs
- [ ] A decision is appended to the review log with a snapshot of exactly the candidates the client says it showed (`shownItemIds`), then attribution is re-run
- [ ] "Only where I am a candidate" counts every candidate source, including stored sibling stories
- [ ] `Attribute` is rejected when a chosen item has no developer and none is supplied
- [ ] The queue can be filtered by status, reason, found sprint, and "only where I am a candidate"
- [ ] Review saves, sibling loads and lookups go through `RunExclusiveAsync`
- [ ] Spot-check serves a random sample of rule-attributed bugs with no review, and its responses reveal neither the rule's pick, nor the current shares, nor which candidates are Related links
- [ ] A spot-check decision records the rule and pick that were fixed when the sample was drawn, is refused if the automatic attribution has changed since, and cannot be a Defer
- [ ] Spot-check stats come from the review log, so re-reviewing a bug later does not change them

**Verify:** `dotnet test --filter "FullyQualifiedName~Review"` → all pass.

**Interfaces:**

```csharp
// Core
public sealed record CandidateFact(int ItemId, string Type, string Title, string State, string Source,
    bool SameParentAsBug, bool CreatedBeforeBug, int? DaysFromDevFinishToBug,
    IReadOnlyList<string> DeveloperKeys, int? SprintIterationId);
public static class ReviewCandidates {
    public const string RelatedStory = "RelatedStory", RelatedBug = "RelatedBug", SiblingStory = "SiblingStory", Lookup = "Lookup";
    public static IReadOnlyList<CandidateFact> For(WorkItem bug, Snapshot s, TrackerSettings settings);
    public static CandidateFact Describe(WorkItem bug, WorkItem item, string source, Snapshot s, TrackerSettings settings);
}
```

- **Related stories / bugs:** `Related` targets present in the snapshot whose type is a story type / bug type. No rule filtering; the facts show why a rule would drop them.
- **Sibling stories:** story-type items whose `ParentId` equals the bug's `ParentId`, not already listed, whose `DevFinishedUtc` is before the bug's `CreatedUtc`; ordered by `DevFinishedUtc` descending.
- **`DaysFromDevFinishToBug`:** whole days from `DevFinishedUtc` to the bug's `CreatedUtc`; null without a `DevFinishedUtc`.

| Endpoint | Body / result |
|---|---|
| `GET /api/review?status=&reason=&foundSprintId=&mine=&skip=&take=` | `{ total, items: ReviewRow[] }`; `status` defaults to `NeedsReview`, `take` to 50 (max 200); ordered by bug created date, newest first |
| `GET /api/review/{bugId}` | `{ bug: ReviewRow, candidates: CandidateDto[], decision: ReviewDecisionDto \| null }`; 404 for an unknown or non-bug id. Candidates come from the store only, siblings included. |
| `POST /api/review/{bugId}/siblings` | stores the bug's missing sibling stories through `Scanner.LoadSiblingsAsync`, then returns the same shape as the GET. For bugs the scan did not load siblings for (those a rule settled). |
| `POST /api/review/{bugId}/lookup` | body `{ workItemId }`; `CandidateDto` with source `Lookup`; 404 when ADO does not return the item |
| `PUT /api/review/{bugId}` | body `{ outcome, choices: [{ itemId, developerKey? }], shownItemIds: int[], spotCheck?: bool }`; result `ReviewRow`. 400 when `Attribute` has no choices; when two choices name the same item (the engine splits weight per choice, so a repeated item would get a double share); when a choice's item is missing or gone; when a `developerKey` is not a ticked developer; or when a choice resolves no developer and gives none. The stored snapshot is the `CandidateFact` list for `shownItemIds` plus any chosen item not among them. With `spotCheck: true`: 400 if the outcome is `Defer`; 409 if the bug has no `SpotCheckSample`, or its current attribution is no longer by that sample's rule to that sample's pick (the sample is then deleted). Otherwise the sample's rule and pick are stored on the decision and the sample is deleted. |
| `POST /api/review/spotcheck?take=` | draws a sample and returns `ReviewRow[]`: up to `take` (default 10, max 50) bugs chosen at random from those attributed by a rule with no review decision. For each it loads siblings (`LoadSiblingsAsync`) and saves a `SpotCheckSample` holding the rule and the rule's picked item. Each row is blinded: `Status` is `"SpotCheck"`, and `Reason`, `Method`, `Rule` and `Shares` are empty. Skipping a sampled bug needs no request. |
| `GET /api/review/{bugId}?blind=true` | as the normal GET but blinded: the bug row as above, `decision` null, and candidates as one list of related stories, related bugs and sibling stories (stored when the sample was drawn) ordered by `DevFinishedUtc` descending with nulls last, every candidate's `Source` set to `"Candidate"`; 404 when the bug has no `SpotCheckSample` |
| `GET /api/review/spotcheck/stats` | `[{ rule, checked, agreed }]`, computed from `GetReviewLogAsync`: per `SpotCheckRule`, the number of spot-check entries, and how many have outcome `Attribute` with exactly one choice equal to `SpotCheckPickItemId` |
| `GET /api/review/export` | `[{ bugId, decidedUtc, outcome, choices, candidates: CandidateFact[], spotCheckRule, spotCheckPickItemId }]` |

```csharp
public sealed record ShareDto(int CauseItemId, string CauseTitle, string DeveloperKey, string DeveloperName, string? SprintName, double Weight);
public sealed record ReviewRow(int BugId, string Title, string State, DateTime CreatedUtc, int? ParentId, string? ParentTitle,
    string Status, string? Reason, string? Method, string? Rule, bool Deferred, string? FoundSprintName,
    IReadOnlyList<ShareDto> Shares, string Url);
public sealed record CandidateDto(CandidateFact Fact, IReadOnlyList<string> DeveloperNames, string? SprintName);
public sealed record ReviewDecisionDto(string Outcome, IReadOnlyList<ReviewChoice> Choices, DateTime DecidedUtc);
```

- **`Reason`** is the `ReviewReason` or `OutOfScopeReason` name, whichever applies.
- **`Url`** is `{ProjectUrl}/_workitems/edit/{bugId}`.
- **`mine=true`** keeps bugs where the person marked `IsMe` is among the `DeveloperKeys` of any candidate `ReviewCandidates.For` returns from the store: related stories, related bugs and sibling stories. Scans store siblings for every bug that needs review (Task 8), so unlinked bugs are covered.
- **The snapshot** stored with a decision describes what the reviewer was shown: the client sends back the item ids it displayed, and the server stores their `CandidateFact`s as they are at save time. The export reads the whole review log, one entry per decision ever made.
- **Every POST and PUT here** runs inside `ScanCoordinator.RunExclusiveAsync`.

**Steps:**

- [ ] **Step 1: Write the failing tests.**

| Test | Expect |
|---|---|
| `For_OrdersRelatedStoriesThenBugsThenSiblings` | bug related to story 100 and bug 501, with siblings 101 (finished 5 days before) and 102 (finished 20 days before) → item ids `[100, 501, 101, 102]` |
| `For_ExcludesSiblingsFinishedAfterTheBug` | sibling finished after the bug was created → absent |
| `Describe_ReportsFacts` | story under the same parent, created before, dev finished 9 days before, developed by dev-b in sprint 2 → `SameParentAsBug`, `CreatedBeforeBug`, `DaysFromDevFinishToBug == 9`, `DeveloperKeys == ["dev-b"]`, `SprintIterationId == 2` |
| `List_DefaultsToNeedsReview_NewestFirst` | three bugs needing review, one attributed → `total == 3`; newest first |
| `List_FiltersByReasonAndFoundSprint` | `reason=SeveralCandidates&foundSprintId=3` → only the matching bug |
| `List_Mine_KeepsBugsWhereIAmACandidate` | `IsMe` = dev-a; two bugs with several candidates, one involving dev-a → that one only |
| `List_Mine_IncludesUnlinkedBugWithMySiblingStory` | `IsMe` = dev-a; bug 500 has no links; its parent's stored story 101 was developed by dev-a before the bug → 500 is listed |
| `Gets_NeverCallAdoOrWrite` | after a scan, clear the fake's `Calls`; request the list, a detail, a blind detail (sampled bug), the stats and the export → `Calls` is still empty |
| `Get_ReturnsCandidatesAndUrl` | `url` ends with `/_workitems/edit/500`; candidates match `ReviewCandidates.For` |
| `PostSiblings_FetchesThemOnDemand` | rule-attributed bug whose siblings exist in the fake but are not stored → the POST returns them with source `SiblingStory`; they are now stored |
| `Lookup_FetchesAndDescribes` | id present only in the fake → `CandidateDto` with source `Lookup` |
| `Lookup_UnknownId_404` | 404 |
| `Put_Attribute_StoresDecisionAndSnapshot_AndReRuns` | choose story 101 with `shownItemIds: [100, 101]` → row `Status == "Attributed"`, `Method == "Review"`; export has one entry whose `candidates` are exactly items 100 and 101 |
| `Put_SnapshotIsWhatWasShown_NotWhatIsCurrent` | GET shows candidates 100 and 101; a link to story 103 is then added and scanned; PUT with `shownItemIds: [100, 101]` → the export entry's candidates are 100 and 101, without 103 |
| `Put_RejectsUntickedDeveloperOverride` | choice `(100, "qa-a")`, qa-a not a developer → 400 |
| `Put_RejectsGoneItem` | choice of an item stored with `IsGone` → 400 |
| `Put_RejectsDuplicateItems` | choices `(100, "dev-a")` and `(100, "dev-b")` → 400 |
| `ReReview_AppendsToTheLog` | review bug 500 twice with different choices → the row follows the second; the export has two entries for bug 500 |
| `Put_Attribute_NeedsDeveloperWhenItemHasNone` | choose an item with no developer and no `developerKey` → 400; with `developerKey: "dev-b"` → 200 and a dev-b share |
| `Put_Attribute_WithNoChoices_400` | 400 |
| `Put_NoDeveloperCause_And_Defer` | statuses `NoDeveloperCause`; and `NeedsReview` with `deferred == true` |
| `Put_CanChangeAnAutomaticAttribution` | a rule-attributed bug, review picks another story → shares follow the review |
| `SpotCheck_SamplesOnlyUnreviewedRuleAttributions` | three rule-attributed bugs (one already reviewed), two needing review → the sample contains only the two unreviewed rule-attributed ones |
| `SpotCheck_RowsAreBlind` | every sample row has `status == "SpotCheck"`, null `rule` and `method`, empty `shares`; the JSON does not contain the rule name |
| `SpotCheck_BlindGet_HidesSourcesAndOrdersByDevFinish` | bug with one related story (finished 30 days before) and a sibling (finished 5 days before) → candidate ids `[sibling, related]`; every `source == "Candidate"`; `decision == null` |
| `SpotCheck_Put_RecordsRuleAndPick` | spot-check a bug the `single-related-story` rule gave to story 100, choosing 100 → export entry has `spotCheckRule == "single-related-story"`, `spotCheckPickItemId == 100`; stats `[{ rule: "single-related-story", checked: 1, agreed: 1 }]` |
| `SpotCheck_Disagreement_CountsAsNotAgreed` | same, choosing sibling 101 → `checked: 1, agreed: 0`; the bug's shares now point at 101 |
| `SpotCheck_Put_OnUnsampledBug_409` | `spotCheck: true` on a bug that was never sampled → 409 |
| `SpotCheck_Put_AfterAttributionChanged_409` | sample bug 500 (rule picked 100); a scan then makes the rule pick 103; PUT with `spotCheck: true` → 409, nothing appended to the log, the sample is gone |
| `SpotCheck_Defer_400` | `spotCheck: true` with outcome `Defer` → 400; the bug is still eligible for the next sample |
| `SpotCheck_BlindGet_UnsampledBug_404` | `?blind=true` for a bug with no sample → 404 |
| `ReReview_KeepsSpotCheckStats` | spot-check bug 500 in agreement, then review it again normally choosing another story → stats still `checked: 1, agreed: 1` |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement `ReviewCandidates` and the endpoints.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat: review candidates, decisions and export`.

---

### Task 12: Metrics, sprints and notes API

**Goal:** Expose the metrics calculation and timeline notes (§8.1, §8.3).

**Files:**
- Create: `src/BugTracker.App/Api/MetricsEndpoints.cs`, `src/BugTracker.App/Api/NotesEndpoints.cs`; modify `AppHost.cs`
- Test: `tests/BugTracker.App.Tests/MetricsEndpointsTests.cs`, `NotesEndpointsTests.cs`

**Acceptance Criteria:**
- [ ] `GET /api/metrics` returns `MetricsResult` for the query parameters, using today's date from the host's `TimeProvider`
- [ ] Notes can be listed, added and deleted
- [ ] An app with no data returns empty lists, not an error

**Verify:** `dotnet test tests/BugTracker.App.Tests --filter "FullyQualifiedName~MetricsEndpoints|FullyQualifiedName~NotesEndpoints"` → all pass.

**Interfaces:**

| Endpoint | Body / result |
|---|---|
| `GET /api/metrics?fromSprintId=&toSprintId=&developers=a,b&filter=All\|AutomaticOnly\|ReviewedOnly&includeInactive=&followUpDays=` | `MetricsResult` (Task 5); `filter` defaults to `All`; 400 when `followUpDays` is negative |
| `GET /api/sprints` | `Sprint[]` from the calendar, in order |
| `GET /api/notes` | `Note[]`, by date |
| `POST /api/notes` | body `{ date: "yyyy-MM-dd", text }`; 201 with the `Note`; 400 when `text` is blank or over 200 characters |
| `DELETE /api/notes/{id}` | 204; 404 for an unknown id |

**Steps:**

- [ ] **Step 1: Write the failing tests.**

| Test | Expect |
|---|---|
| `Metrics_EmptyApp_ReturnsEmptyLists` | 200; `sprints`, `series`, `comparison`, `coverage` all empty |
| `Metrics_ReflectsScannedData` | scan the Task 8 single-story fixture → `series` has dev-a with `bugs == 1` in the story's sprint; `coverage` has one row with `attributed == 1` |
| `Metrics_ParsesDeveloperList` | `developers=dev-a` with two developers → one series |
| `Metrics_FilterReviewedOnly` | rule-attributed bug only, `filter=ReviewedOnly` → dev-a's bugs are 0 |
| `Metrics_FollowUpDays_IsPassedThrough` | `followUpDays=0` with a share whose `LagDays` is 10 → dev-a's bugs are 0; `followUpDays=-1` → 400 |
| `Sprints_ReturnsCalendarInOrder` | names ascending by start |
| `Notes_AddListDelete` | add `2026-03-01 "switched model"` → listed; delete → gone |
| `Notes_RejectsBlankText` | 400 |

- [ ] **Step 2:** Run the Verify command → fails.
- [ ] **Step 3:** Implement the endpoints.
- [ ] **Step 4:** Run the Verify command → pass.
- [ ] **Step 5:** Commit: `feat(app): metrics, sprints and notes endpoints`.

---

### Task 13: Web shell, setup and settings pages

**Goal:** The React app's frame, API client, forced first-run setup and the settings page (§9.1, §9.4, §9.5).

**Files:**
- Create: `web/src/api/client.ts`, `web/src/api/types.ts`, `web/src/App.tsx`, `web/src/main.tsx`
- Create: `web/src/pages/SetupPage.tsx`, `web/src/pages/SettingsPage.tsx`
- Create: `web/src/components/ConnectionForm.tsx`, `StateMappingEditor.tsx`, `ScopeEditor.tsx`, `DeveloperPicker.tsx`, `ScanStatus.tsx`, `NavBar.tsx`
- Test: `web/src/api/client.test.ts`, `web/src/pages/SetupPage.test.tsx`

**Acceptance Criteria:**
- [ ] `types.ts` mirrors every DTO from Tasks 9 to 12, and `client.ts` has one typed function per endpoint
- [ ] Every non-GET request sends `X-BugTracker: 1`
- [ ] While `status.configured` is false, every route shows the setup wizard
- [ ] The wizard's steps are Connection (with the scope text and a test button), Tracking start date, States, Scope, and it ends by starting a scan; Developers is offered once the first scan has finished
- [ ] The settings page edits everything in §9.4, shows backfill progress with cancel and resume, the scan log, unmapped states as a warning, and a link to the review export
- [ ] Not-a-defect reasons are picked from the reasons found on stored bugs, and states found only in history are marked as such in the state mapping
- [ ] Saving a different project URL shows a confirmation that stored data will be cleared, and only then sends `resetData: true`
- [ ] The nav bar shows scan status and a "Scan now" button on every page

**Verify:** `npm --prefix web test` → pass; `npm --prefix web run build` → succeeds. Then run the app with `--demo-fresh`, confirm the wizard appears, complete it, and confirm the dashboard loads.

**Steps:**

- [ ] **Step 1:** Load the `frontend-design:frontend-design` skill.
- [ ] **Step 2: Write the failing tests.**

| Test | Expect |
|---|---|
| `client: GET sends no custom header` | `getStatus()` calls `fetch("/api/status")` without `X-BugTracker` |
| `client: PUT sends header and JSON` | `saveSettings(...)` uses method `PUT`, header `X-BugTracker: 1`, `Content-Type: application/json` |
| `client: throws ApiError with server message` | a 400 with `{ error: "bad url" }` rejects with `ApiError` whose `message` is `bad url` and `status` is 400 |
| `SetupPage: names the PAT scope` | the text `Work Items (Read)` is visible on the connection step |
| `SetupPage: test button reports auth failure` | mocked `{ ok: false, kind: "Auth" }` → a message containing "PAT" is shown; Next stays disabled |
| `SetupPage: states step lists states from the API` | mocked `/api/ado/states` → one row per state with a category select |
| `App: unconfigured status shows the wizard on every route` | `configured: false` at `/metrics` → wizard rendered |
| `SettingsPage: project change asks before resetting` | a save answered 409 with `needsReset` shows a confirmation naming what is cleared; confirming re-sends with `resetData: true`; cancelling sends nothing more |
| `SettingsPage: historical states are marked` | a state with `historicalOnly: true` renders with the label "no longer in use" |
| `SettingsPage: type change offers a backfill` | a save answered with `backfillSuggested: true` shows an offer to rescan history; accepting POSTs `/api/backfill/start` |
| `SetupPage: disallowed URL is explained` | a connection test answered `kind: "BadUrl"` shows a message naming `dev.azure.com` |

- [ ] **Step 3:** Run `npm --prefix web test` → fails.
- [ ] **Step 4:** Implement the client, types, router, pages and components. The PAT field is `type="password"` and is cleared after a successful save. The connection step's scope text reads: "Create a personal access token in Azure DevOps with only the Work Items (Read) scope."
- [ ] **Step 5:** Run the Verify commands.
- [ ] **Step 6:** Commit: `feat(web): shell, setup wizard and settings`.

---

### Task 14: Review page

**Goal:** The page where the owner settles bugs, with a blind spot-check mode for automatic attributions (§9.3, §6.8).

**Files:**
- Create: `web/src/pages/ReviewPage.tsx`, `web/src/components/ReviewFilters.tsx`, `ReviewQueue.tsx`, `BugReviewPanel.tsx`, `CandidateList.tsx`
- Test: `web/src/pages/ReviewPage.test.tsx`

**Acceptance Criteria:**
- [ ] Filters for reason, status, found sprint and "only where I am a candidate" drive the list request
- [ ] Selecting a bug shows its details, an "open in Azure DevOps" link, and its candidates grouped by source with their facts
- [ ] Sibling stories appear in their own collapsed group; when a bug has none stored, a "Load more candidates" button fetches them with `POST /api/review/{id}/siblings`
- [ ] Every decision sends the ids of the candidates that were on screen as `shownItemIds`
- [ ] Spot-check mode offers Attribute, No developer cause and Skip; Skip sends nothing and moves on
- [ ] A work item id can be entered and looked up, and is then selectable
- [ ] Attribute, No developer cause and Defer save the decision and move to the next bug in the queue
- [ ] A chosen candidate with no developer requires picking one from the developer list before Attribute is enabled; any chosen candidate's developer can be changed
- [ ] A "Spot-check" switch replaces the queue with the blind sample; in that mode nothing on the page shows the rule, the rule's pick, the current attribution, or which candidates are Related links, and filters are hidden
- [ ] Spot-check decisions are sent with `spotCheck: true`, and the per-rule agreement figures are shown above the list
- [ ] The page opens on the normal queue; spot-check is never on by default

**Verify:** `npm --prefix web test` → pass. Then in `--demo` mode, review one bug of each reason and confirm it leaves the queue and appears under status Attributed. Switch to spot-check, settle two bugs, and confirm the agreement figures change.

**Steps:**

- [ ] **Step 1:** Load the `frontend-design:frontend-design` skill.
- [ ] **Step 2: Write the failing tests** (mocked API).

| Test | Expect |
|---|---|
| `filters build the query` | choosing reason "Several candidates" and ticking "only mine" requests `/api/review?status=NeedsReview&reason=SeveralCandidates&mine=true` |
| `candidate rows show their facts` | a candidate with `sameParentAsBug`, `daysFromDevFinishToBug: 9`, developer "Developer B" renders "same Feature", "9 days before", "Developer B" |
| `siblings are collapsed by default` | sibling candidates from the GET are hidden until their group is expanded |
| `load more candidates posts for siblings` | a bug whose GET has no sibling candidates shows "Load more candidates"; clicking it POSTs `/api/review/{id}/siblings` and renders the result |
| `decisions send what was shown` | with candidates 100 and 101 on screen, Attribute sends `shownItemIds: [100, 101]` |
| `attribute is disabled with nothing selected` | button disabled; enabled after ticking a candidate |
| `candidate without developer needs one` | ticking it shows a developer select; Attribute stays disabled until one is chosen; the PUT body carries `developerKey` |
| `saving advances to the next bug` | after a successful PUT the next bug in the list is shown |
| `lookup adds a selectable candidate` | entering `4321` and submitting adds the returned candidate to the list |
| `empty queue shows a message` | `total: 0` → "Nothing to review" |
| `spot-check is off by default` | first render requests `/api/review?status=NeedsReview` and not `/api/review/spotcheck` |
| `spot-check requests the blind endpoints` | switching it on POSTs `/api/review/spotcheck`; selecting a bug requests `/api/review/{id}?blind=true` |
| `spot-check has Skip and no Defer` | in spot-check mode a "Skip" button is shown and "Defer" is not; Skip sends no request and shows the next sampled bug |
| `spot-check stale answer is explained` | a PUT answered 409 shows "this bug changed since it was sampled" and moves to the next bug |
| `spot-check shows no hints` | with blind responses rendered, the page contains none of "Related", "rule", "Attributed", and the filters are not rendered |
| `spot-check saves with the flag` | Attribute in spot-check mode sends a PUT whose body has `spotCheck: true` |
| `spot-check shows agreement per rule` | stats `[{ rule: "single-related-story", checked: 20, agreed: 18 }]` → "18 of 20" is shown |

- [ ] **Step 3:** Run `npm --prefix web test` → fails.
- [ ] **Step 4:** Implement the page and components.
- [ ] **Step 5:** Run the Verify commands.
- [ ] **Step 6:** Commit: `feat(web): review page`.

---

### Task 15: Metrics page

**Goal:** The trend, comparison, coverage and notes views (§8.1, §8.3, §8.4).

**Files:**
- Create: `web/src/pages/MetricsPage.tsx`, `web/src/components/MetricsFilters.tsx`, `TrendChart.tsx`, `ComparisonTable.tsx`, `CoverageTable.tsx`, `NotesPanel.tsx`
- Test: `web/src/pages/MetricsPage.test.tsx`

**Acceptance Criteria:**
- [ ] Filters: sprint range, developers, attribution method (all, automatic only, reviewed only), "include inactive", a rolling-average toggle, and a follow-up window in days (off by default)
- [ ] The page states how long bugs take to appear (median and 80th percentile days) next to the follow-up control, and says how many recent sprints the window is hiding
- [ ] Counts are labelled as minimums, and the number of bugs still awaiting review that could land on the sprints shown is displayed next to the trend
- [ ] The "no sprint" total is shown whenever it is not zero, and the comparison shows how many of each developer's bugs came from review
- [ ] The trend shows one line per developer and a team median line, with the user's own line visually distinct
- [ ] Provisional sprints are shaded and labelled "bugs still arriving"
- [ ] Notes appear as markers on the trend and can be added and deleted from a panel
- [ ] The comparison table shows bugs, "caused before tracking began", and a team median row
- [ ] The coverage table has a caption stating it is counted by the sprint a bug was found in, while the trend uses the sprint that caused it
- [ ] With no data, each view shows an empty state instead of an empty chart

**Verify:** `npm --prefix web test` → pass. Then in `--demo` mode confirm the trend, shading, a note marker, the comparison and coverage render, that switching the method filter changes the numbers, and that setting a follow-up window hides the youngest sprints.

**Steps:**

- [ ] **Step 1:** Load the `dataviz` skill, then the `frontend-design:frontend-design` skill.
- [ ] **Step 2: Write the failing tests** (mocked API; chart internals are not asserted, the data passed to them is).

| Test | Expect |
|---|---|
| `filters build the query` | choosing "Automatic only", two developers and a 60-day window requests `/api/metrics?...developers=dev-a,dev-b&filter=AutomaticOnly&followUpDays=60` |
| `follow-up control shows lag guidance` | `lag: { bugs: 40, medianDays: 12, p80Days: 45 }` → text containing "12 days" and "45 days"; with `lag.bugs == 0` the guidance is replaced by "not enough data yet" |
| `hidden sprints are reported` | `sprintsHiddenAsTooYoung: 3` → "3 recent sprints hidden" |
| `awaiting review count is shown` | `awaitingReview: 38` → text containing "38" and "awaiting review" beside the trend |
| `counts are labelled as minimums` | the trend heading contains "at least" |
| `no-sprint total appears only when non-zero` | `noSprintBugs: 0` → absent; `1.5` → "1.5" with the label "no sprint" |
| `comparison shows reviewed counts` | a row with `bugs: 6, reviewedBugs: 2` renders "2 from review" |
| `rolling toggle switches the series values` | with the toggle on, the trend receives `rolling3` values; off, `bugs` |
| `comparison shows the median row` | a row labelled "Team median" with `medianBugs` |
| `comparison shows before-tracking only when non-zero` | the column is hidden when every value is 0 |
| `coverage caption explains the anchor` | caption contains "found" and "caused" |
| `provisional sprints are labelled` | the text "bugs still arriving" is present when any sprint is provisional |
| `notes can be added` | submitting date and text POSTs `/api/notes` and the note appears |
| `empty result shows empty states` | empty `MetricsResult` → "No sprints to show yet" |

- [ ] **Step 3:** Run `npm --prefix web test` → fails.
- [ ] **Step 4:** Implement the page and components with Recharts.
- [ ] **Step 5:** Run the Verify commands.
- [ ] **Step 6:** Commit: `feat(web): metrics page`.

---

### Task 16: README, first-real-run checklist and full demo pass

**Goal:** Documentation for building and running, the checklist for the first run against real Azure DevOps, and one pass through the whole app in demo mode.

**Files:**
- Create: `README.md`, `docs/first-real-run.md`
- Modify: `src/BugTracker.App/BugTracker.App.csproj` (publish builds `web/` first)

**Acceptance Criteria:**
- [ ] `README.md` covers what the app does, prerequisites (.NET 10 SDK, Node), build, run, demo mode, where data and the PAT are stored, and that it is read-only against Azure DevOps
- [ ] `docs/first-real-run.md` lists each §13 item with how to check it in the running app and what to change if it fails
- [ ] `dotnet publish src/BugTracker.App -c Release` from a clean checkout (no `wwwroot`, `bin` or `obj`) produces an executable that serves the built web app when run from a folder outside the repository
- [ ] Neither document contains a real organisation, project, person or state name
- [ ] In demo mode every page works end to end with no console or server errors
- [ ] Started without `--demo` and with `BUGTRACKER_DATA_DIR` pointing at an empty folder, the app starts, shows the tray icon, reports `configured: false`, and shows the setup wizard

**Verify:** `dotnet build && dotnet test && npm --prefix web test && dotnet publish src/BugTracker.App -c Release` → all succeed. Run the published exe with `--demo`; walk Metrics, Review (settle one bug), Settings (change a setting, see attribution change), and "Scan now". Then run it without `--demo` against an empty `BUGTRACKER_DATA_DIR` and confirm the wizard appears (do not enter a real PAT).

**Steps:**

- [ ] **Step 1:** Add an MSBuild target to the App project that runs `npm ci` and `npm run build` in `web/` with `BeforeTargets="BeforeBuild"` and `Condition="'$(Configuration)' == 'Release'"`. It must run before the build, not before `Publish`: the SDK collects `wwwroot` files while building, so a target hooked to `Publish` runs too late and a clean publish would ship without the UI. Prove it from a clean state: delete `src/BugTracker.App/wwwroot`, `bin` and `obj`, run the publish, copy the publish folder somewhere outside the repository, start the exe there with `--demo`, and load the dashboard.
- [ ] **Step 2:** Write `README.md`.
- [ ] **Step 3:** Write `docs/first-real-run.md`, one section per §13 item: whether the first history backfill at the default request rate reports any rate-limit waits in the scan log, and which rate-limit headers Azure DevOps sends; whether adding, removing or editing a link from either end changes the bug's changed date (the daily reconcile covers it either way; record which is true); day-precision queries with a one-day overlap; sprint dates at any depth; states per type; revision history over 200 entries; assignee has a stable key; moved or retyped items; sprints under the root form one sequence; revisions carry an iteration id that survives a sprint being moved.
- [ ] **Step 4:** Run the Verify commands and the demo walk. Fix anything found, with a test where the fix is in tested code.
- [ ] **Step 5:** Commit: `docs: README and first-real-run checklist`.

---

## After this plan

- The owner clones the repository on the work laptop, builds, and works through `docs/first-real-run.md` against the real project.
- Milestone 2 (points and per-10-points views, §8.2) is planned separately.
