# Azure DevOps Bug History Tracker

A Windows tray app that counts, per developer and per sprint, how many bugs each developer's work caused. Its
purpose is to show whether a developer's bug rate improves over time, for example after changing to an AI-assisted
workflow, and how it compares with the rest of the team.

Azure DevOps records who fixed a bug, not who caused it. The app works the cause out:

1. It follows a bug's **Related** links to the stories that may have introduced it.
2. It reads each story's revision history to find who held it while it was in development.
3. It counts the bug against that developer in the sprint where the development happened.

Confident cases are settled by rules. The rest wait on a review page, where you choose the cause yourself. A bug
that has not been settled is never counted against anyone, and every chart shows how much of the data is still
unsettled.

The app is **read-only against Azure DevOps**. It only reads work items, their links and history, iterations and
work item states. It never creates, edits or deletes anything there, and the personal access token (PAT) it asks
for needs only the **Work Items (Read)** scope.

## What you get

- **Metrics**: bugs caused per sprint for each developer, as a trend chart with optional dated notes ("switched
  model"). The page also has a comparison table with a team median and coverage figures for each sprint, and it
  shades the recent sprints whose bugs are still arriving. An optional follow-up window gives every sprint the same
  time to collect bugs.
- **Review**: the bugs the rules could not settle, with their candidate causes. You can attribute a bug to one or
  more items, mark it as having no developer cause, or defer it. A blind **Spot-check** mode measures how often the
  automatic rules agree with you.
- **Settings**: the connection, scan interval and request limit, tracking start date and history scan, work item
  types, state mapping, scope, rule switches, developers, the scan log and an export of the review log.
- **Tray icon**: Open dashboard, Scan now, the time and result of the last scan, and Exit. Double-clicking the icon
  opens the dashboard. The icon turns red when the last scan failed, and a rejected PAT is reported as "PAT invalid
  or expired".

## Prerequisites

- Windows 10 or 11. The app uses Windows Forms for the tray and Windows Credential Manager for the PAT.
- [.NET 10 SDK](https://dotnet.microsoft.com/download).
- [Node.js](https://nodejs.org/) with npm: 22.22.2 or later in the 22 line, 24.15.0 or later in the 24 line, or 26
  or later. The web tests' jsdom needs these versions; the build alone needs 22.12. Node is needed to build and test
  the web UI, not to run the app.
- An Azure DevOps Services project (`https://dev.azure.com/{organisation}/{project}` or
  `https://{organisation}.visualstudio.com/{project}`), and a PAT with the Work Items (Read) scope. Azure DevOps
  Server (on-premises) is not supported.

## Build

```powershell
git clone <this repository>
cd AzureDevOpsBugHistoryTracker
dotnet publish src/BugTracker.App -c Release
```

A Release build runs `npm ci` and `npm run build` in `web/` first. `npm ci` runs only when `web/package-lock.json`
has changed since the last install. The web build goes into `src/BugTracker.App/wwwroot`, and the publish output
goes to `src/BugTracker.App/bin/Release/net10.0-windows/publish/`. The folder is framework-dependent: it needs the .NET 10, ASP.NET Core 10
and Windows Desktop 10 runtimes, all of which the .NET 10 SDK installs. Copy it wherever you like and run
`BugTracker.App.exe` from there.

### Developing

A Debug build never runs npm and does not need `wwwroot`, so `dotnet build` and `dotnet test` work on a fresh clone
without Node:

```powershell
dotnet build
dotnet test
```

To work on the UI, build it once and run the app from source. The build output gets a copy of `wwwroot`, so
`dotnet run` serves the UI:

```powershell
npm --prefix web ci
npm --prefix web run build
dotnet run --project src/BugTracker.App -- --demo
```

`npm --prefix web run dev` starts the Vite dev server with hot reload and forwards `/api` to `http://127.0.0.1:5088`.
Run the app alongside it. The web tests run with `npm --prefix web test`.

One test writes a throwaway entry to the real Windows Credential Manager, so it is skipped unless you set
`BUGTRACKER_TEST_CREDMAN=1` before `dotnet test`.

## Run

Start `BugTracker.App.exe`. It puts an icon in the notification area and serves the dashboard at
**http://127.0.0.1:5088/**. It does not open a browser window by itself: double-click the tray icon, or choose
**Open dashboard**.

On first start the dashboard shows a setup wizard:

1. **Connection**: the project URL and PAT, with a **Test connection** button.
2. **Tracking start date**: bugs created before it are not counted. Today is the default. An earlier date makes the
   app read that history one calendar month at a time after the first scan.
3. **States**: sort each state of each bug and story type into New, In development, Resolved, Closed, On hold or
   Ignored. On hold suits a state for a pause that can happen at any stage: the app counts it as whatever the
   item was in just before it.
4. **Scope**: the iteration root, area paths to include or exclude, and work item ids whose descendants are
   excluded (for example a production-support Feature).
5. **First scan**, then **Developers**: tick the people whose work is measured, and mark which one is you.

After setup, the app scans every 60 minutes (a setting, 5 to 1440). The first scan of each UTC day also re-reads
every stored bug, the bugs' stored ancestors and their candidate causes, so links and moves that do not change an
item's changed date are still picked up.

Only one copy of the app runs per Windows session. Starting it again opens the dashboard of the copy that is already
running. **Exit** in the tray menu stops it.

### Demo mode

```powershell
BugTracker.App.exe --demo
```

- **Invented data**: the app runs against a built-in dataset of 40 bugs, 30 stories and eight monthly sprints for
  Developers A to D in a project called `Demo`. The data is already set up, scanned and attributed, so every page
  has something to show.
- **No Azure DevOps**: demo mode never contacts Azure DevOps.
- **Leaves nothing behind**: the database lives in a new `%TEMP%\AzureDevOpsBugHistoryTracker-demo-*` folder, which
  is deleted when you choose Exit. The demo PAT is held in memory and never reaches Credential Manager. The
  start-with-Windows setting is never applied.
- **`--demo-fresh`**: the same, but starting empty, so you can walk through the setup wizard. Any `dev.azure.com`
  project URL and any token pass the connection test.

Demo mode ignores `BUGTRACKER_DATA_DIR`. It uses the same port and the same one-copy-per-session lock as a normal
run, so stop a running copy before starting a demo.

## Where things are stored

| What | Where |
|---|---|
| Database (SQLite) | `%LOCALAPPDATA%\AzureDevOpsBugHistoryTracker\bugtracker.db`, plus its `-wal` and `-shm` files |
| Another data folder | Set the `BUGTRACKER_DATA_DIR` environment variable to a folder before starting the app. The database goes there instead. |
| PAT | Windows Credential Manager, as a generic credential with the target `AzureDevOpsBugHistoryTracker:PAT` |
| Settings, scan log, reviews, notes | In the database |
| Start with Windows | The value `AzureDevOpsBugHistoryTracker` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, written only while the setting is on |

- **Real data in the database.** It holds work item titles, states, links, history and people's names from your
  project. Keep it out of the repository.
- **No log file.** The scan log under Settings records each scan, with its result, counts and any error. To see the
  server's own output, start the exe from a terminal with its output redirected, for example
  `Start-Process .\BugTracker.App.exe -RedirectStandardOutput out.log`.
- **The PAT is not per folder.** `BUGTRACKER_DATA_DIR` moves the database but not the PAT: every data folder uses
  the same Credential Manager entry.

## Security

- **The PAT stays put.** It is never logged, never written to a file, and never returned by the app's API. The
  settings page can replace it but not show it.
- **Where the PAT is sent.** Only to `https://dev.azure.com/...` or `https://{name}.visualstudio.com/...`; any
  other project URL is refused. Every request URL is built from the configured project URL, and redirects are not
  followed.
- **Local only.** The web server listens on `127.0.0.1` only. It refuses requests whose `Host` is not `localhost`
  or `127.0.0.1`, and any request other than GET that lacks the app's `X-BugTracker: 1` header. GET requests only
  read the local database and never call Azure DevOps. Together these stop
  a web page on another site from driving it. It also forbids being framed (`frame-ancestors 'none'`).
- **No sign-in.** Another Windows account on the same machine could reach the dashboard. The app is meant for a
  single-user machine, where any program running as you can already read the database and the stored PAT.

### Port

The port is 5088 unless changed. It is stored with the settings and has no field in the UI. To change it while
the app is running and set up, save it through the API, then exit and restart the app:

```powershell
$s = (Invoke-RestMethod http://127.0.0.1:5088/api/settings).settings
$s.port = 5099
Invoke-RestMethod -Method Put http://127.0.0.1:5088/api/settings -Headers @{ 'X-BugTracker' = '1' } `
  -ContentType 'application/json' -Body (@{ settings = $s } | ConvertTo-Json -Depth 5)
```

## Removing it

1. Choose **Exit** in the tray menu.
2. If **Start Bug Tracker when I sign in to Windows** is on, turn it off in Settings first, or delete the `Run`
   value above.
3. Delete the folder you ran it from, and `%LOCALAPPDATA%\AzureDevOpsBugHistoryTracker`.
4. Delete the PAT: `cmdkey /delete:AzureDevOpsBugHistoryTracker:PAT`. Then revoke the PAT in Azure DevOps.

## Repository layout

| Path | Contents |
|---|---|
| `src/BugTracker.Core` | Model, settings, the attribution engine and metrics. Pure code with no I/O. |
| `src/BugTracker.Data` | EF Core SQLite store and migrations |
| `src/BugTracker.Ado` | The Azure DevOps REST client, mapping, and the fake client and dataset used by tests and demo mode |
| `src/BugTracker.App` | The executable: web host, API, scanner, tray, credential store |
| `web` | The React and TypeScript UI, built with Vite into `src/BugTracker.App/wwwroot` |
| `tests` | xUnit tests for each project. All of them run against fakes and temporary databases, never against Azure DevOps. |
| `docs/first-real-run.md` | What to check the first time the app runs against a real project |

## First run against a real project

Everything here was built and tested without access to Azure DevOps. Before trusting the numbers, work through
[docs/first-real-run.md](docs/first-real-run.md). It lists what could not be checked in advance, how to check each
item, and what to change if it turns out differently.
