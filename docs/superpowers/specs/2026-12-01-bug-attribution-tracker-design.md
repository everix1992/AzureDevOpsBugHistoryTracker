# Azure DevOps Bug History Tracker: design

Date: 2026-12-01
Status: approved 2026-12-01

Throughout this document, "sprint" and "iteration" mean the same thing.
Decisions are marked **(decided)** when the project owner made them in the
design conversation and **(designer's call)** when the designer filled them in.
State names, counts and people in examples are invented. The repository is
public, so no real project data belongs in it.

## 1. Intent

A developer wants to know whether their AI-assisted workflow is producing
better work over time, and how their output compares with their teammates'.
The measure is bugs: how many bugs each developer's work causes per sprint,
on its own and relative to how much work they delivered.

Azure DevOps (ADO) records who fixed a bug, not who caused it. This app works
out the cause: it follows a bug's links to the story that introduced it, reads
that story's history to find who developed it, and counts the bug against that
developer in the sprint where the development happened.

The owner runs it alone on a Windows work laptop and shares results with
teammates by hand.

## 2. Goals, non-goals, anti-goals

### Goals

- **A. Personal trend.** Show whether one developer's bug rate is improving
  across sprints, with dated notes marking changes to their tooling.
- **B. Comparison.** Show developers side by side over a chosen range of
  sprints: bugs caused, points delivered, and the rate between them.
- **C. Usable by others later.** Nothing is hard-coded to one team's process.
  States, work item types, developers and exclusions are settings.
- **Honest numbers.** Every view shows how much of the data it rests on.

### Non-goals for this version

- Writing anything to ADO. The app is read-only.
- More than one ADO project, or more than one user of the same instance.
- Azure DevOps Server (on-premises). Only Azure DevOps Services is targeted.
- Platforms other than Windows.
- Reading pull requests, commits or code.
- An installer or auto-update.
- Weighting bugs by severity (the field is stored for later).
- Attributing production-support tickets (they are stored but excluded).

### Anti-goals

- **Blaming on a guess.** A bug is counted against a developer only when a
  rule settles it confidently or the owner has reviewed it.
- **Hidden incompleteness.** A chart must never look complete when half the
  bugs behind it are unattributed.
- **Leaking data.** No PAT, real name, organisation name or real work item
  content may reach the public repository, test fixtures, logs or screenshots.

## 3. Constraints

- **Development machine has no ADO access.** The first build happens on a
  machine that cannot reach the ADO project. Everything is built and tested
  against fake data shaped like the real API responses. The first real run is
  on the work laptop. Section 13 lists what must be checked there.
- **The work laptop is also a development machine.** **(decided)** Development
  moves there after the initial build. The app gets onto it by cloning the
  repository and building from source, and fixes found on the first real run
  are made there against real data. No self-check report or release pipeline
  is needed. **(designer's call)** This assumes the laptop has git, the .NET
  10 SDK and Node.
- **Public GitHub repository.**
- **Link quality is imperfect.** A survey of the motivating project found:
  - A bug's parent link points at its Feature, not at the causing story.
  - The causing story, when recorded, is a "Related" link. Related links are
    also used for other reasons.
  - Roughly half of bugs have exactly one related story. Roughly four in ten
    have none. The rest have several.
  - A story is almost always developed by one person, occasionally two.
  - Stories usually have a point estimate. Features do not.
  - Developers do not work from child tasks. Tasks are ignored entirely.
- **Volumes are small.** Around a thousand bugs and a few thousand stories a
  year. ADO's limits (20,000 results per query, 200 items per batch fetch,
  rate limiting by resource use) are far away, so simple sequential calls are
  enough.

## 4. Approaches

### App shape

| Option | Trade-off |
|---|---|
| **One process, browser UI (chosen)** | One C# program runs the local web server, the scanner and the tray icon. The UI opens in the normal browser. Scans only while the user is logged in. |
| Desktop window with an embedded browser control | Feels more native. Adds packaging work and a dependency for no gain in the metrics. |
| Windows service plus a separate tray app | Scans when nobody is logged in. Needs an admin install and two programs that talk to each other. |

**(decided)** One process with a browser UI. Each scan catches up on whatever
changed since the last one, so scanning only while logged in loses nothing.

### Attribution

| Option | Trade-off |
|---|---|
| **Rules plus review (chosen)** | Rules settle the confident cases automatically. The owner reviews the rest. Review is ongoing work. |
| Explicit "cause" marker in ADO | Clean going forward. Needs a QA habit change and does nothing for history. |
| Trace the code from the fix back to who wrote the changed lines | Closest to the truth. A much larger build, and many bugs have no linked change. |
| Blame every related story equally | Simplest. Smears blame across developers who had nothing to do with the bug. |

**(decided)** Rules plus review. The design keeps the door open for the marker
and for a later "investigate this bug with Claude Code" button on the review
page, by recording how every attribution was made (section 6.6). Equal blame
is rejected as a default, though a reviewer may deliberately split a bug
across several stories.

## 5. Architecture

**(designer's call)** throughout this section.

- **Backend:** .NET 10, one executable targeting Windows. It hosts an ASP.NET
  Core web API and the built React files, a background scanner, and a tray
  icon (Windows Forms `NotifyIcon`).
- **Frontend:** React with TypeScript, built with Vite, served as static files
  by the backend.
- **Storage:** a SQLite file under
  `%LOCALAPPDATA%\AzureDevOpsBugHistoryTracker\`, accessed through EF Core.
- **PAT:** stored in Windows Credential Manager. The API accepts a new PAT but
  never returns one. The PAT never appears in logs.
- **Network:** the web server binds to `127.0.0.1` only, on a configurable
  port. It rejects requests whose `Host` header is not the local address, and
  state-changing requests whose `Origin` is not the app itself, so a web page
  in the user's browser cannot drive it.
- **Single instance:** a second launch opens the dashboard in the first.
- **Start with Windows:** an optional setting.

### Seams

Two boundaries matter because of the no-ADO-access constraint:

- **`IAdoClient`** is the only code that talks to ADO. It exposes the handful
  of calls in section 7.4 and returns plain data. Tests use a fake
  implementation fed from fixture files.
- **The attribution engine** is pure: given stored work items, links,
  histories, sprints and settings, it returns attributions. It does no I/O, so
  the rules can be tested exhaustively.

Project layout, class names, the chart library and the API's route shapes are
left to the builder.

### Tray

Menu: Open dashboard, Scan now, a line showing the last scan's time and
result, Exit. The icon changes when the last scan failed. A rejected PAT is
reported as "PAT invalid or expired", distinct from other failures.

## 6. Attribution

### 6.1 Terms

- **State categories.** Every state of every tracked work item type is mapped
  in settings to one of: New, In development, Resolved, Closed, Ignored.
  Several states may share a category (a project may have both a current and
  a legacy "in development" state). "Resolved" means past development: waiting
  for or in QA, UAT or deployment. "Ignored" means removed or otherwise not to
  be counted.
- **Developer list.** The people who count as developers (section 9.5).
- **Bug types and story types.** Lists of work item type names in settings.
  Defaults: `Bug`, and `User Story`.

### 6.2 Which bugs are in scope

A bug is in scope when all of these hold:

- It was created on or after the tracking start date, or it was still in a
  New, In development or Resolved state when the app first saw it.
  **(designer's call)**
- Its current state is not in the Ignored category.
- Its area path passes the area filter: a list of included paths (default:
  the whole project) and a list of excluded paths. **(designer's call)**
- Neither it nor any ancestor (parent, grandparent and so on) is on the
  exclusion list of work item ids. **(decided)** This is how a "production
  support" Feature or Epic is left out.

Out-of-scope bugs are still stored, with the reason, so a later change to
settings brings them in without a rescan.

### 6.3 Who developed an item

For a story (or a bug chosen as a cause, section 6.5):

1. Read its revision history.
2. Collect everyone it was assigned to in any revision whose state is in the
   In development category.
3. Keep only people on the developer list.

The result is the item's developers. It may be empty.

### 6.4 Which sprint an item belongs to

**What a sprint is.** **(designer's call)** Settings hold one **iteration
root** path, defaulting to the project's root. A sprint is any iteration under
that root that has start and finish dates and no dated iterations beneath it.
Sprints are ordered by start date. This assumes the developers being compared
share one sequence of sprints. If the project holds several teams with their
own iteration trees, the owner points the root at their own team's tree. An
iteration outside the root is not a sprint.

**(decided)** The motivating project has one sequence of sprints under one
root. Its tree also shows two things the definition must survive:

- Finished sprints get moved under a dated archive iteration. The archive is
  not a sprint (it has dated iterations beneath it); the sprints inside it
  are. Because iterations are moved and renamed, a revision is matched to a
  sprint by **iteration id**, never by path text.
- Many iterations under the root have no dates (they are named after projects,
  not time periods). Items sitting in one of those get their sprint from the
  date fallback below.

When a date has to be placed in a sprint and more than one sprint's range
contains it, the one with the latest start date wins.

An item's **development sprint** is the sprint of its iteration path at the
first revision where it moved from an In development state to a Resolved or
Closed state. **(designer's call)** Stories often change sprint while waiting
for QA, so the closing sprint would be wrong. The first exit is used because a
story sent back for rework was still mostly built before that exit.

Fallbacks, in order:

- If the iteration path at that moment is not a sprint with dates, use the
  sprint whose date range contains that moment.
- If the item has not left development yet, use its current iteration path.
- Otherwise the item lands in a "No sprint" bucket.

### 6.5 Automatic rules

For each in-scope bug without a review decision:

1. Start with the bug's Related links that point at story-type items.
2. Drop stories in an Ignored state.
3. Keep stories created before the bug was created.
4. If more than one remains, keep those with the same parent as the bug.
5. If exactly one remains and it has at least one developer (6.3), attribute
   the bug to it automatically.
6. Otherwise the bug needs review, with a reason: "no related story",
   "several candidates", or "no developer found".

**(decided)** Confident cases are settled automatically and the rest go to
review. **(designer's call)** The specific steps. Steps 3 and 4 can each be
switched off in settings.

The rules will grow. As the owner reviews bugs, patterns in their choices may
justify new rules. New rule kinds are added in code; there is no rule
scripting language. Rules run only over bugs that have no review decision, and
re-run whenever data or settings change. A review decision is never
overwritten by a rule.

Expect roughly half of bugs to be settled automatically in the motivating
project. This is an estimate, and step 5's developer requirement will lower it.

### 6.6 What an attribution records

- The bug, and its status: attributed, needs review (with reason),
  no developer cause, or out of scope (with reason).
- How it was decided: rule (and which rule), or review. Later methods (an
  explicit marker in ADO, a Claude Code investigation) add values here.
- One **share** per causing item and developer: the item, the developer, the
  sprint (6.4), and a weight. Weights for one bug sum to 1.
  - Several causing items: the bug is split evenly between them.
  - Several developers on one item: that item's part is split evenly between
    them. **(decided)** Pull requests are not consulted, because two-developer
    stories are rare.

### 6.7 Review decisions

A reviewer can:

- **Attribute** the bug to one or more items. The items may be stories or
  other bugs (a regression caused by a fix: the developer who fixed that bug
  takes it). If a chosen item has no developer, the reviewer must also pick
  the developer from the developer list.
- Mark it **no developer cause** (a requirements gap, an environment problem).
  It is then left out of the metrics.
- **Defer** it. It stays in the queue.

Any attribution, including an automatic one, can be reviewed and changed.

Each review also stores a snapshot of the candidates it was shown and facts
about each (was it a related link, same parent as the bug, created before the
bug, days between its development finishing and the bug being raised, its
type and state), along with which were chosen. This log can be exported as
JSON. It exists so that patterns for new automatic rules can be found later.
**(decided)** in purpose; **(designer's call)** in content.

### 6.8 Unreviewed bugs

**(decided)** A bug that needs review is never counted against anyone. It
appears only in the coverage figures (section 8.3).

## 7. Scanning

### 7.1 One pipeline

**(designer's call)** Regular scans and history scans are the same code.

Each scan:

1. Refreshes the project's sprints and their dates.
2. Asks ADO for bug-type and story-type items changed since the last
   successful scan. The query uses day precision and overlaps the previous
   scan by a day. Processing is idempotent, so re-reading an item is harmless.
3. Fetches the changed items with their links, and stores them.
4. For each in-scope bug, makes sure its related items and its chain of
   ancestors are stored, fetching any that are missing.
5. For every item whose history is needed (candidate causes in milestone 1,
   all stories in milestone 2), fetches its revisions if the stored revision
   number is behind.
6. Re-runs attribution (and, in milestone 2, points credit).
7. Records the scan and moves the watermark forward, only on success.

Because step 2 goes by change date, a link added to an old bug is picked up.
This matters: links are often added late in a bug's life.

Only the fields the app uses are stored from each revision: state, assignee,
iteration id and path, change date and revision number.

### 7.2 Tracking start date and history

- The **tracking start date** defaults to the day of first setup. **(decided)**
  Regular scans ignore bugs that were finished before scanning began.
- A **history scan** is requested by choosing an earlier start date.
  **(decided)** The feature; **(designer's call)** the mechanics: the app
  backfills one calendar month of bugs (by created date) at a time, from the
  new start date forward. Progress is saved after each month. The backfill
  can be cancelled and resumes where it stopped. Regular scans continue
  alongside.
- **Before the start date.** A bug in scope can be caused by a story developed
  before the tracking start date. Sprints that began before that date would
  show partial bug counts and no points, so they are not charted. Shares that
  land there are totalled per developer as "caused before tracking began".
  **(designer's call)**

### 7.3 Pacing and failure

- Regular scans run every 60 minutes by default. The interval is a setting.
- Requests are sequential. The client waits when ADO sends `Retry-After`, and
  backs off and retries on HTTP 429.
- A failed scan is recorded with its error and shown in the tray and the UI.
  The next scheduled scan tries again from the same watermark.
- ADO answers a bad PAT with a sign-in page and HTTP 203, not 401. The client
  must treat a non-JSON response as an authentication failure.

### 7.4 ADO calls

All need only the **Work Items (Read)** PAT scope.

| Purpose | Call |
|---|---|
| Find changed or created items | `POST {project}/_apis/wit/wiql` |
| Fetch items with links, 200 at a time | `POST {org}/_apis/wit/workitemsbatch` with `$expand=Relations` |
| One item's history | `GET {org}/_apis/wit/workItems/{id}/revisions` |
| Sprints and their dates | `GET {project}/_apis/wit/classificationnodes/iterations?$depth=…` |
| States of a work item type | `GET {project}/_apis/wit/workitemtypes/{type}/states` |

The first three were exercised against the real project by a survey script
during design. The last two were not (section 13).

## 8. Metrics

### 8.1 Milestone 1: raw counts

**(decided)** Raw counts come first; the points view is added after.

For a selected range of sprints and set of developers:

- **Trend.** Bugs caused per sprint, one line per developer, using the sum of
  share weights. A three-sprint rolling average can be switched on, because
  single sprints are noisy.
- **Comparison table.** One row per developer: bugs caused over the range.
  A team median row.
- **Notes.** The owner can add dated notes ("switched model", "rewrote
  instructions file"). They show as markers on the trend.
- **Provisional sprints.** The most recent sprints (two by default, a setting)
  are shaded. Bugs against them are still arriving, so they look better than
  they are.
- **Filter.** All attributed bugs, or reviewed ones only.

### 8.2 Milestone 2: points

- A story's points (the estimate field is a setting; default Story Points) are
  credited to its developers (6.3) in its development sprint (6.4), split
  evenly. Stories now in an Ignored state earn nothing. Stories that have not
  left development yet earn nothing yet.
- This needs every story in the project, not only those linked to bugs, so
  the scanner starts tracking all story-type items from the tracking start
  date.
- The trend and comparison gain a toggle: raw count, or bugs per 10 points.
  The comparison table gains points delivered and the rate.

### 8.3 Coverage

Shown with every metrics view. For bugs **found** in each sprint (by created
date): how many are attributed, awaiting review, marked no developer cause,
and out of scope. **(designer's call)** Coverage is anchored on when a bug was
found, because an unattributed bug has no causing sprint. The trend is
anchored on the causing sprint. The page says so.

### 8.4 Sketch

```
Metrics  [Sprints: 2026.01 - 2026.22]  [Developers: all]  [Raw count | Per 10 points]

Trend: bugs per 10 story points
  You  o--o--o--o--o        Team median  - - - -
       ^ "switched model"   ^ "rewrote instructions"
  (last 2 sprints shaded: bugs still arriving)

Comparison over the selected sprints
  Developer     Points   Bugs   Per 10 pts
  You             84      6.0      0.7
  Developer B     61      9.5      1.5
  Team median     70      8.0      1.1

Coverage, by sprint found
  2026.21: attributed 31 | awaiting review 24 | no developer cause 2 | out of scope 6
```

## 9. Pages

### 9.1 First-run setup

**(decided)** The app forces setup before anything else.

1. **Connection.** Project URL and PAT. The page names the one scope needed
   and has a test button.
2. **Tracking start date.** Today, or earlier to backfill.
3. **States.** The app reads the real states of each bug and story type. The
   user sorts each into a category.
4. **Scope.** The iteration root (6.4), included and excluded area paths, and
   work item ids whose descendants are excluded.
5. **Developers.** Offered after the first scan (9.5).

### 9.2 Metrics

Section 8.

### 9.3 Review

```
Review  [Reason: all] [Status: awaiting review] [Found in: all sprints] [Only where I am a candidate]

  Bug 4321  "Totals wrong after discount"   found 2026-10-14   Feature: Checkout     [open in ADO]
  Reason: several candidates

   [ ] Story 4102  "Apply discount codes"   related, same Feature, dev finished 9 days before
        developed by: Developer B
   [ ] Story 3988  "Rework totals panel"    related, other Feature, dev finished 40 days before
        developed by: You
   [ ] Other stories under this Feature (12)...          [ ] Enter a work item id: [      ]

  [Attribute to selected]   [No developer cause]   [Defer]
```

- Candidates, in order: related stories, related bugs, then stories under the
  bug's parent that finished development before the bug was raised (most
  recent first). The reviewer can also enter any work item id; the app fetches
  it if it is not stored.
- Filters: review reason, status (so settled bugs can be found and changed),
  sprint found, and "only where I am a candidate".
- The user tells the app which developer they are, in settings.

### 9.4 Settings

Connection, scan interval, tracking start date and backfill progress, bug and
story types, estimate field, state mapping, iteration root, area filter,
excluded work item ids, rule switches,
provisional sprint count, developers, start with Windows, scan log, and export
of the review log.

### 9.5 Developers

The app lists everyone who held a tracked item in an In development state.
The user ticks who is a developer, and may mark a developer inactive. Inactive
developers keep their place in past sprints but are hidden from comparisons by
default. **(decided)** The list is configurable because BAs and QA are also
assigned to bugs and stories. People are keyed by their ADO identity, not
their display name.

## 10. Data

Conceptual, not a schema:

- **Work item:** id, type, title, state, created and changed dates, revision
  number, area path, iteration path, parent id, estimate, severity.
- **Link:** source id, target id, link type.
- **Revision:** work item id, revision number, change date, state, assignee,
  iteration id, iteration path.
- **Person:** ADO identity, display name, is developer, is active, is me.
- **Sprint:** iteration id, path, name, start date, finish date.
- **Attribution** and **share:** section 6.6.
- **Review snapshot:** section 6.7.
- **Note:** date, text.
- **Scan run:** kind, start, end, result, counts, error.
- **Scan state:** watermark, backfill position.
- **Settings.**

Attributions without a review decision are derived data. They can be thrown
away and recomputed from the rest at any time.

## 11. Testing

- Unit tests for the attribution engine, development-sprint resolution, and
  developer resolution, covering each rule step and each fallback.
- Scanner tests against a fake `IAdoClient` with fixture files shaped like
  real ADO responses, including: a paged revision history, a link added after
  a bug was first scanned, a bad-PAT sign-in page, and a throttled response.
- API tests through the real web host with a temporary SQLite file.
- Frontend tests are the builder's call.
- Fixtures use invented people, projects and titles. Their shape follows the
  three calls the survey script exercised against the real project (7.4), and
  the public API reference for the other two.

## 12. Milestones

1. **Raw counts.** Setup, scanning with history backfill, attribution rules,
   review page, raw-count metrics with coverage and notes, tray, settings.
2. **Points.** Project-wide story scan, points credit, per-10-points views.

Later, not designed here: an explicit cause marker in ADO; an "investigate
with Claude Code" button on the review page, optionally writing corrected
links back to ADO after confirmation (this needs a wider PAT scope);
attributing production-support tickets; severity weighting; using pull
requests to split multi-developer stories.

## 13. To verify on the first real run

None of these could be checked during design. Each has a stated fallback or
needs a fix if it turns out differently.

- **A link added to a bug changes the bug's changed date.** The scan relies on
  this to notice late links. If it does not, the scanner must also re-fetch
  links for bugs that still need review.
- **Day-precision change queries with a one-day overlap** find everything.
- **The sprint-dates call** returns start and finish dates for every sprint
  the team uses, at whatever depth the tree has.
- **The sprints under the iteration root form one sequence** without
  overlapping dates. If they overlap, the root needs narrowing.
- **Revisions carry an iteration id** that still matches the sprint after the
  sprint has been moved under another iteration.
- **The states call** returns the states for each configured type.
- **Revision history longer than 200 entries** pages correctly.
- **The assignee** in a revision is an identity object with a stable unique
  key, not only a display string.
- **A work item moved between projects or changed in type** does not break
  the scan.

## 14. Left to the builder

- Project and folder layout, naming, API routes.
- Chart library and all visual design.
- Database schema and migrations.
- How rules are represented in code, as long as each attribution records which
  rule made it.
- Log format and location, as long as the PAT and work item content stay out
  of anything committed.
