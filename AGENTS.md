# AGENTS.md

A Windows tray app (.NET 10, ASP.NET Core minimal APIs, EF Core SQLite, React 19 + TypeScript) that works out
which developer and sprint caused each Azure DevOps (ADO) bug and charts the counts over time. `README.md` covers
what it does, how it is built and where it stores things. This file covers what the code and README don't say.

## Done means green

Work is done when all four commands pass. Chain them with `&&` so nothing after a red step runs, a commit included:

```powershell
dotnet build && dotnet test && npm --prefix web test && npm --prefix web run build
```

- `dotnet build` treats warnings as errors.
- Write the test first and watch it go red before the fix turns it green.
- `npm --prefix web run lint` (oxlint) has one known warning, in `web/src/App.tsx`.
- To see the app with invented data that never calls ADO, run `npm --prefix web run build`, then
  `dotnet run --project src/BugTracker.App -- --demo`. It serves http://127.0.0.1:5088/.
- Schema changes: run `dotnet tool restore` once, then `dotnet ef migrations add <Name> --project src/BugTracker.Data`.
  The design-time factory in that project means no startup project is needed.

## Guardrails

These hold in every change.

- **Invented data only.** The repository is public. Names in demo data, fixtures, tests, docs and commit messages
  are invented:
  - developers: Developer A–D, `dev-a@example.test`;
  - states: `Coding`, `Awaiting Test`, `Retired Coding`;
  - projects: `o/p` or `Demo`.

  Real organisation, project, person and state names, and real counts from the owner's project, stay on the owner's
  machine. So does the SQLite database, which holds real work item data.
- **Read-only, paced ADO access.** The app only reads from ADO: GET requests, plus POSTs to the read-only `wiql`
  and `workitemsbatch` query endpoints. Every ADO call:
  - goes through an `AdoHttpClient` from `IAdoClientFactory`, which paces requests, caps 429 retries and refuses
    redirects;
  - runs inside `ScanCoordinator.RunExclusiveAsync`, so at most one sequence of calls runs at a time.

  The owner's ADO rate limit is the reason.
- **The PAT lives only in Windows Credential Manager**, through `ICredentialStore`. Error text that could contain it
  is redacted before it reaches a log, a scan run or a response.
- **The HTTP surface is local and guarded.** The server listens on loopback only and checks the Host header
  (`LocalRequestGuard`):
  - GET endpoints read the local database only.
  - Any endpoint that writes or calls ADO is a non-GET route, which the guard requires to carry `X-BugTracker: 1`.
  - Web code calls the API through `web/src/api/client.ts`, which adds that header.
- **The review log is append-only.** It is the one data set a rescan cannot rebuild. Only a genuine project change
  may delete it, through the reset path.
- **Spot-check mode is blind.** Its responses use `BlindCandidateDto`, which carries no field that hints at which
  candidate the rules picked.

## Code conventions

- `BugTracker.Core` is pure: it does no I/O.
- Code anywhere in the app reads time from an injected `TimeProvider` and randomness from an injected `Random`, so
  tests drive both with fakes such as `FakeTimeProvider`.
- API errors are `{ error: "..." }` with 400, 404 or 409. An endpoint whose ADO call fails answers 502, except the
  connection test, which reports the failure in its body.
- Tests never reach ADO:
  - App tests build on `TestApp` and `ScannerFixture`, over `FakeAdoClient` (in `BugTracker.Ado`).
  - Web tests mock the API with `web/src/test/fakeApi.ts`.
- This machine may have no network path to ADO. Behaviour that only real ADO can confirm goes into
  `docs/first-real-run.md` as a check for the owner.

## Git

- `develop` is the only branch. Commit there; push when the owner asks.
- Stage files by explicit path.
- Subjects use a type plus a scope: `feat(web): ...`, `fix(app): ...`, `test(core): ...`, `docs: ...`. The scopes
  are `core`, `data`, `ado`, `app` and `web`.

## Where to look

- **Behaviour question, or a rule that looks wrong:** the binding spec,
  `docs/superpowers/specs/2026-12-01-bug-attribution-tracker-design.md`:
  - §5 architecture and security;
  - §6 attribution and review;
  - §7 scanning and pacing;
  - §8 metrics;
  - §10 data.
- **Choosing next work:** `docs/follow-ups.md`, the open review findings ordered by value. Remove an item when you
  fix it.
- **Changing how scans read ADO:** `docs/first-real-run.md`, which lists what is still unverified against a real
  project.
