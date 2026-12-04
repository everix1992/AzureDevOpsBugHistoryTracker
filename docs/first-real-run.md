# First real run: what to check

The app was built and tested on a machine with no access to Azure DevOps. Fixtures shaped like real responses
stood in for the service. The items below could not be checked that way. Work through them the first time the app
runs against the real project, on a machine that can reach it.

Each item says what to check, where to see it, what you should find, and what to change if you find something else.
Record what you find in the table at the end. Some answers decide how quickly the app notices changes. Others decide
whether the numbers are right at all.

All examples use the made-up organisation `contoso-demo` and project `Demo`. Use your own.

## Before you start

### Build and start

```powershell
git clone <this repository>
cd AzureDevOpsBugHistoryTracker
dotnet build
dotnet test
dotnet publish src/BugTracker.App -c Release
```

Run `src\BugTracker.App\bin\Release\net10.0-windows\publish\BugTracker.App.exe`, or copy that folder somewhere else
first. The tray icon appears and the dashboard is at http://127.0.0.1:5088/ (double-click the icon).

For a trial you may want a throwaway database. Set `BUGTRACKER_DATA_DIR` in a terminal and start the exe from that
same terminal:

```powershell
$env:BUGTRACKER_DATA_DIR = "$env:TEMP\bugtracker-trial"
.\BugTracker.App.exe
```

The PAT is not per folder: every data folder shares the Credential Manager entry `AzureDevOpsBugHistoryTracker:PAT`.

To see the server's own output while checking, start it with its output captured instead:

```powershell
Start-Process .\BugTracker.App.exe -RedirectStandardOutput "$env:TEMP\bugtracker-out.log" -RedirectStandardError "$env:TEMP\bugtracker-err.log"
```

### The PAT

Create a PAT with only the **Work Items (Read)** scope and a short expiry. Enter it in the setup wizard. Several
checks below also call the Azure DevOps REST API directly with the same PAT. Keep it in an environment variable for
the session, never in a script or a file. These snippets need PowerShell 7:

```powershell
$env:ADO_ORG     = 'https://dev.azure.com/contoso-demo'   # your organisation
$env:ADO_PROJECT = 'Demo'                                  # your project, URL-escaped if it has spaces (My%20Project)
$env:ADO_PAT     = Read-Host 'PAT' -MaskInput
$h   = @{ Authorization = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes(":$env:ADO_PAT")) }
$app = 'http://127.0.0.1:5088'
```

When you are done, clear them: `Remove-Item Env:ADO_PAT; Remove-Variable h`.

The app's own GET endpoints (`$app/api/...`) need no header. They only read the local database and never call Azure
DevOps. The state list on the settings page does call Azure DevOps, so it is `POST $app/api/ado/states`: it needs the
`X-BugTracker: 1` header and waits for any running scan to finish.

### Choosing a tracking start date

Bugs created before the tracking start date are never counted. Sprints that began before it are not charted. Shares
that land in those sprints are totalled per developer as "caused before tracking began".

- **Today** (the wizard's default) means no history is read. Numbers build up from now on.
- **An earlier date** starts a history scan once the first regular scan is done. The history scan reads one calendar
  month of bugs, by created date, at a time, starting from the first day of the start date's month. Months run back
  to back until the scan interval has passed. Then the next regular scan goes first and the history scan carries on
  after it. Progress is saved after each month. Settings → Tracking and history shows the next month, and the scan
  can be paused and resumed there.

For the first run, pick a date about three months back. That gives a history scan big enough to show how the request
rate behaves (item 1) without a long wait. Once the checks pass, move the date earlier in Settings → Tracking and
history and save. Only the extra months are read.

### Request rate

The app sends requests one at a time, at most **120 a minute** by default (one every half second). It waits when
Azure DevOps sends `Retry-After`, and backs off and retries on HTTP 429. It also slows down early: when a response's
`X-RateLimit-Remaining` falls below a fifth of `X-RateLimit-Limit`, it pauses until `X-RateLimit-Reset` (at most
five minutes, or 30 seconds if no reset time is given). Every such wait is counted. The scan log in Settings shows
the count in the **Detail** column as "throttled N times". The normal half-second spacing is not counted.

Azure DevOps limits each user, so a heavy scan on your PAT also slows your own use of Azure DevOps. Lower the limit
in Settings → Scanning → **Request limit** (10 to 600) when any of these happens:

- any scan log row shows "throttled N times";
- Azure DevOps feels slow to you while a history scan runs;
- your account also runs other heavy tools or integrations at the same time.

Halve it (60, then 30) until the waits stop.

## 1. The request rate is low enough, and which rate-limit headers Azure DevOps sends

**Why it matters.** The app must not get you rate limited. Its early slow-down only works if Azure DevOps sends the
headers it reads.

**Check A: waits during the first history scan.** Let the first history scan run to the end at the default limit.
Settings → Tracking and history then says "No history scan is waiting". Then open Settings → **Scan log**.

- **Expected:** every row has the Result **Succeeded**, and no row has "throttled N times" in its Detail column.
- **If rows show "throttled N times":** lower the request limit as above. The count is per scan, so a single wait
  in a long history scan matters less than waits in every row.
- **If a row failed with "Azure DevOps kept answering 429 Too Many Requests; giving up.":** lower the limit to 30.
  The failed month is retried at the next cycle, not immediately.

Also watch for Azure DevOps' own signal. When a user's requests are delayed, Azure DevOps sends them an email and
shows a warning banner on the web, both linking to the usage page. An organisation administrator can also look at
Organization settings → **Usage**. Filter it to your user, the time of the history scan, and the status **Delayed**
or **Blocked**. Note whether any requests were delayed.

**Check B: which headers are sent.** Make one ordinary call and list the rate-limit headers:

```powershell
$r = Invoke-WebRequest -Headers $h -Uri "$env:ADO_ORG/$env:ADO_PROJECT/_apis/wit/classificationnodes/iterations?`$depth=1&api-version=7.1"
$r.Headers.GetEnumerator() | Where-Object Key -match 'RateLimit|Retry-After' | Format-Table Key, Value
```

Microsoft's rate-limit documentation lists these headers:

- `Retry-After`, which can come with an ordinary HTTP 200;
- `X-RateLimit-Resource`, `X-RateLimit-Delay`, `X-RateLimit-Limit`, `X-RateLimit-Remaining` and
  `X-RateLimit-Reset`, where the limit and remaining values are in TSTUs and the reset is in Unix epoch seconds;
- `X-RateLimit-Cost`.

It says that all of them except `X-RateLimit-Delay` are sent before requests start being delayed, as usage nears the
threshold. A light, ordinary call may therefore show none of them. That is fine. Record what you see. If you were
delayed during the history scan, record what the usage page or the email says too.

- **Expected:** either no rate-limit headers on ordinary calls, or the four the app reads: `Retry-After`,
  `X-RateLimit-Limit`, `X-RateLimit-Remaining` and `X-RateLimit-Reset`. The app expects the reset as Unix seconds.
- **If Azure DevOps reported delayed requests but the scan log shows no waits:** the app is not seeing the signal.
  Keep the request limit low for now. Then change `RememberThrottleHints` in `src/BugTracker.Ado/AdoHttpClient.cs`
  to read the headers that are actually sent, with a test in `tests/BugTracker.Ado.Tests/AdoHttpClientTests.cs`.
- **If the limit headers come with different names or units:** make the same change.

## 2. Does adding, removing or editing a link change the bug's changed date?

**Why it matters.** Regular scans ask Azure DevOps for items whose changed date is on or after the last scan. If a
link change moves the bug's changed date, a link added late in a bug's life is seen within the hour. If it does not,
the daily reconcile still catches it. The reconcile is the first regular scan of each UTC day, and it re-reads every
stored bug by id. The delay is then up to a day. The app works either way. Record which is true so you know the
delay.

**Check (read-only).** Find a bug whose Related link was added after the bug was created. Its History tab in Azure
DevOps shows when. Then list the bug's updates that changed links:

```powershell
$bug = 1234   # the bug's id
(Invoke-RestMethod -Headers $h "$env:ADO_ORG/_apis/wit/workItems/$bug/updates?api-version=7.1").value |
  Where-Object { $_.relations } |
  ForEach-Object { [pscustomobject]@{
      Rev     = $_.rev
      Changed = $_.fields.'System.ChangedDate'.newValue
      Added   = $_.relations.added.url -join ' '
      Removed = $_.relations.removed.url -join ' '
      Edited  = $_.relations.updated.url -join ' ' } } | Format-List
```

An update with a `Changed` value moved the bug's changed date. Do the same for a link that was added from the other
end, on the story. Find it in the story's updates (`$bug` = the story's id) and check whether the bug has a matching
update at the same moment. If you can, check a removed link too.

You can also see this in the app. When a bug in the Review queue gets a new Related link in Azure DevOps, note when
the new candidate appears on the Review page. Next to the next regular scan means the changed date moved. Only after
the first scan of the next UTC day means only the reconcile caught it.

- **Expected:** one of these is true, and recorded:
  - (a) link changes made from either end move the bug's changed date;
  - (b) some changes do not, and the daily reconcile picks them up.
- **If (b) and a day's delay is too long:** reconcile more often. Change the `reconcile` condition in
  `Scanner.RunRegularAsync` (`src/BugTracker.App/Scanning/Scanner.cs`), which now runs once per UTC day.
- **If a link change is not picked up even after a reconcile:** that is a bug in the scanner. The reconcile requests
  every stored bug by id with its links.

## 3. Day-precision change queries with a one-day overlap find everything

**Why it matters.** The regular scan asks for items whose changed date is on or after the day before the last
successful scan (`[System.ChangedDate] >= 'yyyy-MM-dd'`, dates only). Azure DevOps may read a date-only value in
your profile's time zone, not UTC. The one-day overlap is meant to cover that.

**Check.** After the app has run regular scans for a day or two, compare the bugs Azure DevOps says changed recently
with what the app stored:

```powershell
$since = (Get-Date).ToUniversalTime().AddDays(-2).ToString('yyyy-MM-dd')
$wiql  = @{ query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] IN ('Bug') AND [System.ChangedDate] >= '$since'" } | ConvertTo-Json
$ids   = (Invoke-RestMethod -Method Post -Headers $h -ContentType 'application/json' -Body $wiql `
            -Uri "$env:ADO_ORG/$env:ADO_PROJECT/_apis/wit/wiql?api-version=7.1").workItems.id
foreach ($id in $ids) {
  $ado = (Invoke-RestMethod -Headers $h "$env:ADO_ORG/_apis/wit/workItems/$($id)?fields=System.State,System.ChangedDate&api-version=7.1").fields
  $stored = try { (Invoke-RestMethod "$app/api/review/$id").bug.state } catch { '(not stored)' }
  [pscustomobject]@{ Id = $id; AdoChanged = $ado.'System.ChangedDate'; AdoState = $ado.'System.State'; AppState = $stored }
}
```

Use your bug type names in `IN (...)` if they differ from `Bug`. Compare against the start time of the last
successful regular scan in Settings → Scan log.

- **Expected:** every bug changed before that scan started is stored, and its `AppState` equals its `AdoState`.
  Bugs created before the tracking start date are stored too; they are listed as out of scope. Only bugs changed
  after the last scan started may differ.
- **If a bug changed before the last scan is missing or stale:** note its changed date and your profile's time zone.
  Then widen the overlap in `Scanner.RunRegularAsync` (`state.Watermark?.AddDays(-1)`), or move the query to full
  time precision in `AdoHttpClient.FindChangedSinceAsync` (the WIQL endpoint's `timePrecision` option). Add a test
  either way.

## 4. Sprint dates are returned for every sprint, at whatever depth the tree has

**Why it matters.** A sprint is any iteration under the iteration root that has a start and finish date and no
dated iterations beneath it. The app asks for the iteration tree to a fixed depth of 14 levels. If any iteration at
that depth still has children, the scan fails rather than mistaking a container for a sprint.

**Check.** Open Metrics and the **From sprint** list. It holds every sprint the app found, in start-date order. For
the dates, list them from the app:

```powershell
Invoke-RestMethod "$app/api/sprints" | Format-Table name, start, finish, path, iterationId
```

Compare with the sprints your team uses: Project settings → Team configuration → Iterations, or Boards → Sprints.
Include the old ones that have been moved under an archive iteration. To see exactly what Azure DevOps returns:

```powershell
Invoke-RestMethod -Headers $h "$env:ADO_ORG/$env:ADO_PROJECT/_apis/wit/classificationnodes/iterations?`$depth=14&api-version=7.1" |
  ConvertTo-Json -Depth 30 | Set-Content "$env:TEMP\iterations.json"
```

- **Expected:** every sprint is listed once, with the same start and finish dates as in Azure DevOps, wherever it
  sits in the tree.
- **If a scan fails with "Azure DevOps iteration tree deeper than expected; the tree was cut short.":** raise
  `IterationDepth` in `src/BugTracker.Ado/AdoHttpClient.cs`.
- **If a sprint is missing:**
  - It may have no dates in Azure DevOps. Give it dates there.
  - It may lie outside the iteration root. Settings → Scope → **Iteration root** uses paths like `Demo\Team A`,
    without the `Iteration` segment.
  - A dated iteration below it may make it count as a container.
- **If dates are a day out:** the app takes the UTC date of `startDate` and `finishDate`. Note the raw values in
  `iterations.json` and fix `UtcDate` in `AdoHttpClient.cs`.

## 5. The sprints under the iteration root form one sequence

**Why it matters.** Developers are compared sprint by sprint, so they must share one sequence of sprints. Sometimes
an item's development sprint has to be found from a date. When two sprints' ranges contain that date, the one that
started later wins, so overlapping sprints from different teams would mix their items.

**Check.**

```powershell
$s = Invoke-RestMethod "$app/api/sprints"
for ($i = 1; $i -lt $s.Count; $i++) {
  if ($s[$i].start -le $s[$i - 1].finish) { "Overlap: $($s[$i - 1].path) and $($s[$i].path)" }
}
```

- **Expected:** no output. Each sprint starts after the previous one finishes.
- **If sprints overlap:** the root probably holds several teams' trees. Point Settings → Scope → **Iteration root**
  at your own team's tree and save. If one team's own sprints overlap, record it: dates that fall in the overlap
  go to the later sprint.

## 6. Revisions carry an iteration id that survives a sprint being moved

**Why it matters.** Finished sprints get moved under an archive iteration, and iterations get renamed. The app
therefore matches each revision to a sprint by the revision's **iteration id**, never by its path text. If revisions
carry no id, or a move changes it, the app falls back to the sprint whose dates contain the moment the story left
development. That fallback is usually close, but not always right.

**Check.** Pick a story that was developed in a sprint that has since been moved under another iteration, and list
its history:

```powershell
$story = 1234
(Invoke-RestMethod -Headers $h "$env:ADO_ORG/_apis/wit/workItems/$story/revisions?`$top=200&api-version=7.1").value |
  ForEach-Object { [pscustomobject]@{
      Rev         = $_.rev
      State       = $_.fields.'System.State'
      IterationId = $_.fields.'System.IterationId'
      Path        = $_.fields.'System.IterationPath' } } | Format-Table
```

Find that sprint's `iterationId` in `$app/api/sprints`, which shows its current path. Then find the story as a
candidate on the Review page, under any bug that links to it, and read the sprint shown on the right.

- **Expected:**
  - every revision has an `IterationId`;
  - the old revisions still show the old path text but the same id as the sprint's current `iterationId`;
  - the Review page shows the sprint the story was developed in.
- **If revisions have no `IterationId`:** record it. The date fallback is in use, so check a few stories' sprints on
  the Review page against what you know.
- **If moving a sprint changed its id:** record it. Matching by id is then not enough, and
  `DevelopmentSprintResolver` (`src/BugTracker.Core/Engine/DevelopmentSprintResolver.cs`) needs another way to match.

## 7. The states call returns the states of each configured type

**Why it matters.** The setup wizard and the settings page read the real states of each bug and story type, so you
can sort them into categories. Which states count as "In development" decides who developed an item.

**Check.** Open Settings → **State mapping**. There is one table per bug and story type. States tagged "no longer in
use" were found only in stored history. Compare with Azure DevOps:

```powershell
Invoke-RestMethod -Headers $h "$env:ADO_ORG/$env:ADO_PROJECT/_apis/wit/workitemtypes/Bug/states?api-version=7.1" |
  Select-Object -ExpandProperty value | Format-Table name, category
```

Repeat with your story type, for example `User%20Story`.

- **Expected:** each table lists the same states as the REST call. The page shows no error.
- **If the page says "The request to Azure DevOps failed. Showing the saved mapping and the states found in stored
  items.":** a type name in Settings → **Work item types** probably
  does not match the process. A Scrum project uses "Product Backlog Item", not "User Story". Fix the name, save, and
  accept the offered history rescan.
- **If a warning lists states "on stored items but have no category":** map them. Unmapped states never hide an
  item, but its developer and sprint cannot be worked out properly until they are sorted.

## 8. Revision histories longer than 200 entries page correctly

**Why it matters.** The app reads a history 200 revisions at a time (`$top=200&$skip=...`). It stops at the first
page that has fewer than 200. If Azure DevOps ignored `$skip`, every page would come back full. The app guards
against that: a page that starts at or before a revision already read, or a history past 10,000 revisions, fails the
scan with an error instead of reading forever.

**Check.** Find an item with more than 200 revisions:

```powershell
$wiql = @{ query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.Rev] > 200" } | ConvertTo-Json
(Invoke-RestMethod -Method Post -Headers $h -ContentType 'application/json' -Body $wiql `
   -Uri "$env:ADO_ORG/$env:ADO_PROJECT/_apis/wit/wiql?api-version=7.1").workItems.id
```

If there is none, record that and move on. Otherwise take one id and read its second page:

```powershell
$id = 1234
$p2 = Invoke-RestMethod -Headers $h "$env:ADO_ORG/_apis/wit/workItems/$id/revisions?`$top=200&`$skip=200&api-version=7.1"
"first rev on page 2: $($p2.value[0].rev); revisions on page 2: $($p2.count)"
```

- **Expected:** the first revision on page 2 is 201. The page holds the item's revision count minus 200, or 200 if
  there are more pages.
- **In the app:** if that item is a story linked from a bug, the scans finish normally. The Review page shows the
  story's developer and when its development finished.
- **If page 2 starts again at revision 1:** scans fail, and the scan log shows "paging of work item ...'s history
  did not move on". Fix `GetRevisionsAsync` in `src/BugTracker.Ado/AdoHttpClient.cs`, for example by following the
  continuation token. Add a test.

## 9. The assignee is an identity with a stable key

**Why it matters.** People are keyed by their Azure DevOps identity, not their display name, so a rename does not
split one developer into two. The app takes the assignee's `id`. If there is none it falls back to `uniqueName`, and
then to `displayName`. If the assignee is a plain string, it uses the string.

**Check.** Settings → **Developers** shows each person's display name with their key on the line below. Compare
with a story's history:

```powershell
(Invoke-RestMethod -Headers $h "$env:ADO_ORG/_apis/wit/workItems/1234/revisions?`$top=5&api-version=7.1").value |
  ForEach-Object { $_.fields.'System.AssignedTo' } | Select-Object id, uniqueName, displayName
```

- **Expected:** `System.AssignedTo` is an object with an `id`, a GUID. The Developers table shows that GUID under
  each name, and nobody is listed twice.
- **If the key is an email:** the revisions have no `id`. That is still stable unless someone's sign-in address
  changes. Record it.
- **If the key is a display name, or someone is listed twice:** record it, then fix `AdoMapper.ToPerson`
  (`src/BugTracker.Ado/AdoMapper.cs`) with a test. Until then, tick both entries of a duplicated person as
  developers.

## 10. Work items moved between projects or changed in type do not break the scan

**Why it matters.** A bug that is deleted, moved to another project or changed to another type is no longer a bug in
this project. It must drop out of scope, not fail the scan. The same applies to a story chosen as a cause. The daily
reconcile is what notices both.

**Check.** Find such items if you can, for example a bug moved to another project or retyped with "Change type".
Then, after the next first-of-the-day scan:

- Settings → Scan log: the scan is **Succeeded**.
- Review page, Status **Out of scope**, Reason **Deleted in Azure DevOps**: the moved or retyped bug is listed there.
- If a reviewed bug's chosen story was moved or retyped, that bug is back in the queue with the reason **Review
  outdated**.

You can also look up one item directly: `Invoke-RestMethod "$app/api/review/1234"` shows a stored bug's status and
reason.

- **Expected:** scans keep succeeding, and the item shows as above.
- **If a scan fails:** the scan log's Detail column has the error. Note it and the item's id. The handling is in
  `Scanner.FetchRequestedAsync` (`src/BugTracker.App/Scanning/Scanner.cs`). A deleted item whose history read
  answers 404 is marked gone in `FetchRevisionsWhenBehindAsync`.

## Results

| # | Item | Result | Change made |
|---|---|---|---|
| 1 | Waits in the first history scan at 120/min; headers Azure DevOps sends | Passed (2026-12-02). A: the first history scan finished with every scan-log row Succeeded and none throttled. B: an ordinary call sent only `X-RateLimit-Cost` (about 0.006 TSTU), which is expected well below the threshold. | None |
| 2 | Link changes move the bug's changed date (from the bug / from the story / removals) | (b), 2026-12-02. An update that only adds a Related link has no `System.ChangedDate` and leaves "Updated by" unchanged, so hourly scans miss it and the daily reconcile picks it up within a day. Not checked from the story's side or for removals, which would not change the outcome. | None: a day's delay is acceptable for per-sprint counts |
| 3 | Day-precision queries with one-day overlap miss nothing | Passed (2026-12-04), after two days of regular scans: every bug Azure DevOps reported as changed in the last two days had the same state in the app. | None |
| 4 | Every sprint listed with the right dates | Passed (2026-12-02). The list also holds sprints from before the tracking start and a dated one-off iteration that should not count; see the pre-tracking sprints and one-off iterations items in `docs/follow-ups.md`. | None yet |
| 5 | Sprints under the root form one sequence | Passed (2026-12-02). No overlapping sprints. Sprint dates leave gaps between some sprints; see the gap note in `docs/follow-ups.md`. | None |
| 6 | Revisions carry an iteration id that survives a move | Failed (2026-12-04): neither revisions nor the work item return `System.IterationId`, only `System.IterationPath`. Finished sprints are moved under an archive iteration but not renamed. | Without an id, a revision now matches the sprint with the same path, then the one sprint with the path's last segment as its name (`SprintCalendar.ForIteration`), before the date fallback. |
| 7 | States listed for each type | Passed (2026-12-04) | None |
| 8 | Histories over 200 revisions page correctly | Passed (2026-12-04) | None |
| 9 | Assignee key is a stable identity id | Passed (2026-12-04) | None |
| 10 | Moved or retyped items do not break the scan | Partly confirmed (2026-12-04). Items are not moved between projects here, but bugs are sometimes converted to stories. Every one found was converted before the app stored it, and scans kept succeeding through several daily reconciles. No conversion of a stored bug has been seen yet. | None |

When you are done: `Remove-Item Env:ADO_PAT; Remove-Variable h`.
