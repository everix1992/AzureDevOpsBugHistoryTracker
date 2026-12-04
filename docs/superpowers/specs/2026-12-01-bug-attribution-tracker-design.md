# Azure DevOps Bug History Tracker: design

Date: 2026-12-01
Status: approved 2026-12-01; revised the same day after an adversarial review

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
  content may reach the public repository, test fixtures or screenshots. The
  PAT never appears in logs. The local database and local logs do hold real
  work item content; they live outside the repository.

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
- **Where the PAT may be sent:** only to `https://dev.azure.com/…` or
  `https://{name}.visualstudio.com/…`. Any other project URL is rejected at
  setup. The client never follows a redirect with the PAT attached, and builds
  every request URL from the configured project URL, never from a URL returned
  in a response.
- **Changing the project:** once data has been stored, changing the project
  URL requires an explicit reset that clears stored items, reviews and scan
  state. Work item ids mean nothing across projects.
- **Network:** the web server binds to `127.0.0.1` only, on a configurable
  port. It rejects requests whose `Host` header is not the local address, and
  state-changing requests that lack the app's own custom header, which a page
  from another site cannot send, so a web page in the user's browser cannot
  drive it. Read requests never write anything and never call Azure DevOps. It also forbids being embedded in
  another page (`Content-Security-Policy: frame-ancestors 'none'`).
- **Accepted risk:** **(decided)** the UI has no sign-in. Another Windows
  account on the same machine could reach it. The app is for a single-user
  laptop, where any program running as the owner can already read the
  database and the stored PAT.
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
  in settings to one of: New, In development, Resolved, Closed, On hold,
  Ignored. Several states may share a category (a project may have both a
  current and a legacy "in development" state). "Resolved" means past
  development: waiting for or in QA, UAT or deployment. "Ignored" means removed
  or otherwise not to be counted. "On hold" is for a pause that can happen at
  any stage, such as waiting on someone outside the team. **(decided)**
  Wherever these rules read a category from revision history (6.3, 6.4), a
  revision in an On hold state
  takes the category of the last revision before it that was not on hold, or
  none if there is no such revision. So a pause during development still
  counts as development, and a pause during QA as past it. An item currently on
  hold is not Ignored (6.2).
- **Developer list.** The people who count as developers (section 9.5).
- **Bug types and story types.** Lists of work item type names in settings.
  Defaults: `Bug`, and `User Story`.
- **Not-a-defect reasons.** A list in settings of closing reasons (the ADO
  `Reason` field) that mean a bug was not a real defect: a duplicate, working
  as designed, could not be reproduced. The settings page offers the reasons
  found on stored bugs. The list starts empty.

### 6.2 Which bugs are in scope

A bug is in scope when all of these hold:

- It was created on or after the tracking start date. **(decided)** Nothing
  else about its history matters, so the same start date always gives the
  same set of bugs. To include older bugs, choose an earlier start date.
- Its current state is not in the Ignored category.
- Its closing reason is not a not-a-defect reason (6.1). Otherwise a duplicate
  report would count twice and a rejected report would count at all.
- It still exists as a bug in the project. A bug that has been deleted, moved
  to another project or changed to another type is kept but marked gone (7.1).
- Its area path passes the area filter: a list of included paths (default:
  the whole project) and a list of excluded paths. **(designer's call)**
- Neither it nor any ancestor (parent, grandparent and so on) is on the
  exclusion list of work item ids. **(decided)** This is how a "production
  support" Feature or Epic is left out.

Out-of-scope bugs are still stored, with the reason. Related items and
histories are fetched only for in-scope bugs, so a settings change that brings
a bug into scope takes full effect at the next scan, which saving the settings
starts. Changing the bug types, story types or estimate field needs a history
backfill to pick up items never stored; the settings page says so and offers
to run it.

### 6.3 Who developed an item

For a story (or a bug chosen as a cause, section 6.7), up to a cut-off moment:

1. Read its revision history, ignoring revisions after the cut-off.
2. Collect everyone it was assigned to in any revision whose state is in the
   In development category.
3. Keep only people on the developer list.

The result is the item's developers. It may be empty.

The cut-off stops a later developer inheriting an earlier one's bug. When
attributing a bug, the cut-off is the moment the bug was created: someone who
picked the story up after the bug was raised cannot have caused it. When
crediting points (8.2), the cut-off is the moment development first finished
(6.4).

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
  are. A revision is matched to a sprint by **iteration id** when it carries
  one. The first real run found an organisation that returns no iteration id
  at all, but moves finished sprints without renaming them. So without an id,
  a revision matches the sprint with the same path, and failing that the one
  sprint whose name is the path's last segment. A name two sprints share
  matches neither, and the date fallback below applies.
- Many iterations under the root have no dates (they are named after projects,
  not time periods). Items sitting in one of those get their sprint from the
  date fallback below.

When a date has to be placed in a sprint and more than one sprint's range
contains it, the one with the latest start date wins.

An item's **development sprint** is the sprint it was in during the last
revision before it first moved from an In development state to a Resolved or
Closed state. **(designer's call)** Stories often change sprint while waiting
for QA, so the closing sprint would be wrong. The revision that makes the move
is not used either, because one save can change both the state and the sprint. The first exit is used because a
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
  takes it). The reviewer may name the developer for any chosen item, from the
  developer list, and must when the item has none.
- Mark it **no developer cause** (a requirements gap, an environment problem).
  It is then left out of the metrics.
- **Defer** it. It stays in the queue.

Any attribution, including an automatic one, can be reviewed and changed.

Each review also stores a snapshot of the candidates it was shown and facts
about each (was it a related link, same parent as the bug, created before the
bug, days between its development finishing and the bug being raised, its
type and state), along with which were chosen. The snapshot covers exactly the
candidates the page showed, which the page sends back with the decision. The
reviews form a log: reviewing a bug again adds an entry that becomes the
effective decision, and earlier entries are never erased. This log can be
exported as JSON. It exists so that patterns for new automatic rules can be found later.
**(decided)** in purpose; **(designer's call)** in content.

### 6.8 Spot-checking the rules

**(decided)** A single related story is not proof of cause, so the rules are
measured instead of trusted. The review page has a separate spot-check mode:

- It serves a small random sample of bugs the rules settled automatically.
  It is opt-in. The normal queue stays the bugs that need review.
- It is blind. The page does not show which item the rule picked, the bug's
  current attribution, or which candidates are Related links. Related stories
  and the other stories under the bug's parent are shown as one list, ordered
  by when development finished. **(designer's call)** Azure DevOps itself
  still shows the links if the reviewer opens the bug there.
- The reviewer decides as in a normal review. The decision is stored as a
  review and replaces the automatic attribution.
- Each spot-check also records the rule and the item it had picked. Both are
  fixed when the sample is drawn, not when the decision is saved. If the
  automatic attribution has changed in between, the decision is refused and
  the bug is dropped from the sample.
- The reviewer can skip a sampled bug. A skip records nothing, and the bug
  stays eligible for later samples. There is no "defer" in spot-check mode.
- The page reports, per rule, how many spot-checks were completed and in how
  many the reviewer chose exactly the rule's pick. A later re-review of the
  same bug does not change these figures.

### 6.9 Unreviewed bugs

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
5. For every item whose history is needed (candidate and reviewed causes in
   milestone 1, all stories in milestone 2), fetches its revisions if the
   stored revision number is behind. For every in-scope bug that needs review,
   it also stores the other stories under the bug's parent, with their
   histories, so the review page and its "only where I am a candidate" filter
   know who built them.
6. Re-runs attribution (and, in milestone 2, points credit).
7. Records the scan and moves the watermark to the moment the scan started,
   only on success.

Because step 2 goes by change date, a link added to an old bug is picked up.
This matters: links are often added late in a bug's life.

**Daily reconcile.** Change dates cannot be trusted to catch everything, so
once a day a scan also re-fetches, by id, every stored bug, every stored
ancestor of a bug, and every stored item that is a candidate or reviewed cause
of an in-scope bug. This catches:

- a link added, removed or replaced without the bug's change date moving, on
  settled bugs as well as ones awaiting review;
- a Feature moved under (or out from under) an excluded item;
- a bug that was deleted, moved to another project or changed to another
  type. ADO no longer returns it as a bug, so it is marked gone and drops out
  of scope (6.2);
- a cause that was deleted, moved or changed to a type that is neither a
  story nor a bug. It is marked gone, stops being a candidate, and a review
  that chose it sends its bug back to the queue.

At the motivating project's size this is a few dozen requests.

**Consistency.** Scans, backfill steps and every other write (settings,
reviews, people) run one at a time. A stored item is never replaced by a
lower revision number. A query that comes back at ADO's 20,000-result cap
fails the scan, and the watermark stays where it was.

Only the fields the app uses are stored from each revision: state, assignee,
iteration id and path, estimate, change date and revision number.

### 7.2 Tracking start date and history

- The **tracking start date** defaults to the day of first setup. **(decided)**
  Bugs created before it are out of scope.
- A **history scan** is requested by choosing an earlier start date.
  **(decided)** The feature; **(designer's call)** the mechanics: the app
  backfills one calendar month of bugs (by created date) at a time, from the
  new start date forward. Progress is saved after each month. The backfill
  can be cancelled and resumes where it stopped. Regular scans continue
  alongside: a regular scan that is due runs before the next backfill month,
  and a month that fails is retried at the next cycle, not immediately.
- **Overlapping requests.** A new backfill request while one is pending widens
  the pending range to cover both. It never drops months that were still
  waiting.
- **Project reset.** Clearing data for a new project (section 5) starts over
  exactly like first setup: regular scans from today, and a backfill from the
  tracking start date if that date is in the past.
- **Before the start date.** A bug in scope can be caused by a story developed
  before the tracking start date. Sprints that began before that date would
  show partial bug counts and no points, so they are not charted. Shares that
  land there are totalled per developer as "caused before tracking began".
  **(designer's call)**

### 7.3 Pacing and failure

- Regular scans run every 60 minutes by default. The interval is a setting.
- Requests are sequential. The client waits when ADO sends `Retry-After`, and
  backs off and retries on HTTP 429.
- **Staying under the limit.** **(decided)** The app must not get its owner
  rate limited. ADO's limits are per user, so a heavy scan on the owner's PAT
  would slow the owner's own use of ADO. The client therefore:
  - sends no more than a set number of requests per minute (a setting,
    default 120);
  - slows down early: when a response's rate-limit headers show less than a
    fifth of the allowance left, it pauses until the window resets (at most
    five minutes) before sending the next request;
  - counts every such pause and every `Retry-After` or 429 wait, and the scan
    log shows the count, so the owner can see when the cap should be lowered.
  **(designer's call)** The numbers. ADO measures load by resource use, not
  request count, so the default cap is a starting point to tune (section 13).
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

The sprints call asks for the tree to a fixed depth. If any iteration at that
depth reports children, the tree was cut short and the scan fails instead of
mistaking a container for a sprint.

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
- **Filter.** All attributed bugs, automatic ones only, or reviewed ones only.
  "Automatic only" exists for comparisons: the owner is likely to review bugs
  where they are a candidate first, which raises their own count relative to
  developers whose bugs are still waiting. The comparison table shows how many
  of each developer's bugs came from review.
- **Fixed follow-up window.** **(decided)** Bugs keep arriving for months, so
  a recent sprint looks better only because it is young. With a window of N
  days switched on, a bug counts only if it was raised within N days of the
  causing item's development finishing, and a sprint is charted only once N
  days have passed since it ended. Every charted sprint has then had the same
  time to collect bugs. The page shows how long bugs typically take to appear
  (median and 80th percentile days from development finishing to the bug
  being raised) so the owner can choose N. With the window off, the
  provisional shading above applies. Each bug counts once in those figures,
  however many developers or causes it is split between. A bug whose cause
  has no known development-finish moment has an unknown delay: it is left out
  of the figures and out of any windowed count, and reported as its own total.
- **Lower bounds.** Every count is labelled as a minimum. Next to the trend,
  the page shows how many bugs found during or after the selected sprints are
  still awaiting review, since any of them could land on a sprint shown.
- **No sprint.** Attributed weight whose development sprint could not be
  determined (6.4) is shown as its own total, so it never silently drops out.

### 8.2 Milestone 2: points

- A story's points (the estimate field is a setting; default Story Points) are
  credited to its developers (6.3) in its development sprint (6.4), split
  evenly. Stories now in an Ignored state earn nothing. Stories that have not
  left development yet earn nothing yet.
- **Same population as the bugs.** A story earns points only if it passes the
  same area filter and excluded-ancestor list that bugs do (6.2). Otherwise a
  developer with excluded work would get its points but not its bugs.
- **Estimate as delivered.** The points are the estimate the story had when
  development first finished, read from its history, so a later re-estimate
  does not rewrite past rates.
- **Missing numbers.** A developer with zero points in a sprint has no rate
  for it (shown as a gap, not zero or infinity). The page reports what share
  of delivered stories had an estimate, and separately counts bugs attributed
  to work that earned no points (a bug fix, or a story with no estimate).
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
   user sorts each into a category. Later, the settings page also lists any
   state found in stored history that the type no longer has, because old
   revisions still use it. An unmapped state never hides an item; it is
   flagged for mapping.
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
  sprint found, and "only where I am a candidate". That filter counts every
  kind of candidate, including the other stories under the bug's parent, so
  it also finds bugs that have no links at all.
- The user tells the app which developer they are, in settings.
- A "Spot-check" switch turns the page into the blind sample of section 6.8,
  with the per-rule agreement figures shown above the list.

### 9.4 Settings

Connection, scan interval, request rate limit, tracking start date and backfill progress, bug and
story types, estimate field, state mapping, iteration root, area filter,
excluded work item ids, not-a-defect reasons, rule switches,
provisional sprint count, developers, start with Windows, scan log, export
of the review log, and the reset that changing the project requires.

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
  number, area path, iteration path, parent id, estimate, severity, closing
  reason, and whether it is gone from ADO.
- **Link:** source id, target id, link type.
- **Revision:** work item id, revision number, change date, state, assignee,
  iteration id, iteration path, estimate.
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

- **A link added to a bug changes the bug's changed date.** If it does, late
  links are noticed within the hour. If it does not, including links edited
  from the other item or removed, the daily reconcile (7.1) still catches them
  within a day. Check which is true so the delay is known.
- **The request rate is low enough.** Run the first history backfill at the
  default cap and read the scan log. If it reports waits, lower the cap. Also
  confirm which rate-limit headers ADO actually sends, since the early
  slow-down depends on them.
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
