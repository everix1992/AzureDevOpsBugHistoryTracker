# Follow-ups after milestone 1

These are smaller findings from the milestone 1 code reviews. Each was judged safe to leave for later. Items that were fixed before merge are not listed. Where a file and line are given, they refer to the code as it stood at the end of milestone 1.

## Worth doing first

- **Shared request pacing across scan steps.** Each scan and each history-scan month builds a new Azure DevOps client (AdoClientFactory.cs). The first request of each step is therefore unpaced, and a "slow down" hint from the previous step is lost. That costs at most about one extra request per step, and the next response pauses again. One long-lived pacer would close the gap.
- **The states request waits behind a running scan.** `POST /api/ado/states` now runs inside the scan gate, so the Settings page's states section can stay on "loading" for a whole history-scan month. That includes the refetch after a save, which queues behind the scan the save just asked for. Show a "waiting for the current scan step" message, or cache the last answer.
- **Settings saves wait behind a running scan step.** `PUT /api/settings` saves and recomputes inside the scan gate,
  so during a history scan a save can sit for minutes. People changes no longer do this: they save at once and
  queue a background recompute (`ScanCoordinator.RequestRecompute`). Settings could do the same, except a project
  change with a reset, which must stay exclusive.
- **The same project in two URL forms gets two keys.** `https://{org}.visualstudio.com/{project}` and `https://dev.azure.com/{org}/{project}` normalise differently, so switching between them offers the destructive reset.
- **`hadData` counts only work items.** A configured project whose scans found no bugs keeps its scan state (watermark, history-scan cursor) when the project URL changes, and a reset is refused.
- **A reset also deletes notes and people.** Decide whether those should survive a project change.
- **Choosing which iterations count.** Found on the first real run: every dated leaf iteration under the root is a
  sprint, including ones that should not count, such as a dated one-off event iteration. The sprint lists and charts
  also show sprints from before the tracking start, which hold no tracked bugs. Not yet designed. One option is a list
  of excluded iteration ids in settings. An excluded iteration would stop being a sprint, so its items would fall back
  to the sprint whose dates contain the moment (spec 6.4) instead of getting their own column. The other option is to
  hide sprints that end before the tracking start from the From/To lists and charts by default. Decide whether
  pre-tracking sprints are ever useful before building either.
- **Related bugs are visible in spot-check mode.** The blind view could reveal which candidate came from a link.

## Scanning and data

- Cause items include review choices of out-of-scope bugs (Scanner.cs ~325). Spec 7.1 says only in-scope bugs count.
- The scan-state read at the start of `RunBackfillMonthAsync` sits outside the try, so a store failure there records no ScanRun row. The coordinator still logs it.
- Step 3 maps an item twice (Scanner.cs ~188 and `ToStoredItem`).
- Ids the client never returns are requested again on every scan.
- A malformed success body throws `KeyNotFoundException`/`InvalidOperationException` instead of `AdoRequestException`. The scanner treats it as a failed scan.
- `StatesAsync` still loads the full snapshot to find historical states. `GetTypeStatesAsync` could replace it.
- In the states 502 filter, the check uses the request token, not the linked token, so a shutdown during a states request answers 502 instead of cancelling.
- `DemoSeeder` writes outside the scan gate (AppHost.cs ~142).
- Shutdown does not cancel or await an on-demand scan (ScanCoordinator.cs ~122).
- `ScanCoordinator.StopAsync` cancels `_shutdown` before `base.StopAsync`, so a shutdown can log a spurious "Scan cycle failed".
- A second launch runs migrations and, with `--demo`, creates a stray temp folder (Program.cs ~30). A second `--demo` launch may also pick the wrong port.
- The tray receives the raw `settings.Port`, while the server uses the clamped value (Program.cs ~45).
- A history-scan resume also wakes the scheduler loop.
- If the client disconnects mid-`RecomputeAsync`, a settings save can end up partly applied, because the save uses the request-linked token.
- `TryRequestScan`'s result is ignored after a save, so a save during a history scan gets no regular scan until the cycle ends.
- Iteration mapping and `SprintCalendar.Build` are duplicated in `GetCalendarAsync` and `LoadSnapshotAsync`.
- Notes delete checks first and then deletes, rather than deleting in one step.
- `Enum.TryParse` accepts numeric filters, so `filter=99` is not rejected (MetricsEndpoints.cs ~46).
- `PersonUpdateRequest` has non-nullable bools, so omitted flags are cleared (Dtos.cs ~32).
- Add a `BUGTRACKER_PORT` / `--port` option.

## Metrics

- Rolling 3 is computed over the range-narrowed sprints, so the first two sprints of a range show no rolling value even when earlier charted sprints exist (MetricsCalculator.cs ~131).
- "Awaiting review" anchors on the first shown sprint; the brief says the first charted sprint (MetricsCalculator.cs ~122).
- Hidden developers' shares are left out of "no sprint" and "before tracking", and this is not documented.
- After a failed refetch, stale numbers stay at full opacity. Values under 0.05 show as 0.
- An inactive developer can stay ticked with no line drawn.
- Series colours 4 and 5 fall below 3:1 contrast on white.
- Double-clicking a note's Delete sends two DELETEs.

## Review page

- Gone items appear as candidates with no "gone" flag, and `mine=true` counts them.
- A normal Defer on a sampled bug leaves the spot-check sample usable.
- An unknown reason is silently empty, while an unknown status gets a 400.
- Sprint-load errors are swallowed (ReviewPage.tsx).
- `loadMore(true)` returning no rows leaves the selection on a removed bug.
- Skip, read before an await, can skip one bug when a row settles mid-request.
- Filters are compared with `JSON.stringify`, which is sensitive to key order.

## Settings and setup

- After a reset, the scan log, people and reasons stay stale until the page reloads.
- The wizard can be reached on a store that has states but no PAT.
- `/api/scans` returns only 50 runs, so a long history scan can push the successful Regular run out of the wizard's window.
- The error text and the "Waiting" text can show together.
- Date and number inputs are only loosely checked. A non-JSON 2xx resolves to null.
- SettingsPage.tsx is about 630 lines with 5 components, and `splitList`/`errorText` are duplicated.
- The state map is case-insensitive on the server, but the client looks keys up exactly.
- `dotnet run` with no web build silently serves no UI.
- The Release build runs `npm run build` every time, so `dotnet test -c Release` needs Node.

## Test gaps

- Core:
  - the SprintCalendar tie on equal start dates;
  - the inclusive finish date;
  - empty revisions, a null iteration id, and an exit date in no sprint;
  - Defer when rules attribute;
  - an item's own id on the exclusion list;
  - an include-list miss;
  - area case-insensitivity;
  - the 20-hop cap;
  - lag exactly equal to N.
- Data:
  - read-back `DateTime.Kind == Utc`;
  - the reset test does not seed attributions, shares or iterations;
  - `SetPersonFlagsAsync` with an unknown key.
- Scanner:
  - un-marking a returned gone bug;
  - a failed history-scan month keeping its cursor;
  - `since = watermark - 1`;
  - client call counts for `LoadSiblingsAsync` and `EnsureLoadedAsync`.
- Coordinator:
  - the cancel-race and request-wake tests do not fail on the old code;
  - demo prefill, `BUGTRACKER_DATA_DIR`, and `LastScanText`/`IsFailure` are untested.
- Settings API:
  - the connection test does not prove the client uses the request's values, falls back to the stored PAT, and persists nothing;
  - no test covers a disallowed stored URL.
- Review API:
  - the 404 tests cannot tell a missing route from a missing item;
  - the cut-off test never adds a later developer.
- Web:
  - blind order differing from grouping;
  - a mode toggle on a bug that is in both lists;
  - a double-click sending a single PUT;
  - resume of a history scan;
  - the failed status;
  - the provisional test checks the legend, not the band.
- Flaky-test risk: the near-limit pacing test relies on the fake clock sitting on a whole second.

## Later milestones

- Milestone 2: views based on story points need their own plan.
- A dark theme. Chart colours are hard-coded for a light background.
