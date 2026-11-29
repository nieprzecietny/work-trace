# WorkTrace

Local Windows time tracker with billing of parallel work threads. Design and behaviour rules: `docs/design.md`.
Contracts: `src/WorkTrace.Core/Model`, `src/WorkTrace.Core/Abstractions`, `src/WorkTrace.Data/Schema/001_initial.sql`.

## Commands

```
dotnet build WorkTrace.sln -v q --nologo
dotnet test WorkTrace.sln --nologo --filter "Category!=Live"
dotnet run --project src/WorkTrace.Diag -- [--only <collector>] [--fixture <MARKER>]
dotnet test tests/WorkTrace.E2E.Tests --nologo        # dashboard in headless Edge against --demo; build first
powershell -ExecutionPolicy Bypass -File packaging/build-installer.ps1   # classic setup into .artifacts/installer
powershell -ExecutionPolicy Bypass -File packaging/build-msix.ps1        # Store package into .artifacts/msix
```

The packaging scripts need only the .NET SDK and NuGet (`docs/packaging.md`). Never install the packages they
produce on this machine, and never touch certificate stores.

The end-to-end tests start the app with `--demo` and a throwaway Edge profile; screenshots land in
`.artifacts/e2e/`. They are Category=Live, so the default test run skips them.

Tray windows are drawn off screen by the ordinary tests (`GapPromptFormTests`), on synthetic topics, into
`.artifacts/tray/`; look at those pictures after changing how a tray window looks. `GapPromptLiveTests`
(Category=Live) shows the card on the desktop for a second over its own backdrop window, to check what the
compositor adds (round corners, shadow) and that it takes no focus; it keeps the picture only when nothing but
the two fixture windows was inside the captured rectangle.

Warnings are errors. The build must stay at zero warnings.

## Privacy rules for anyone developing here (people and agents)

This machine is the user's real workstation. Their window titles, URLs, hosts, paths and command lines are private.

- Never print, log, dump or read back real desktop content. No `Get-Process` with window titles, no listing of
  browser tabs, no reading the application's real database.
- Tests run on synthetic data only (invented clients such as "acme", "globex"; invented hosts and paths).
- Live checks print counts, process names and attribute keys only. `WorkTrace.Diag` already does this; keep it so.
- To verify a collector end to end, open your own fixture window whose title contains the marker `WTFIXTURE`
  (for example Notepad on a temp file named `WTFIXTURE-<something>.txt`) and run Diag with
  `--fixture WTFIXTURE`: only signals containing the marker are printed in full. Close the fixture afterwards.
  Do not steal focus more than necessary and never close or alter the user's own windows.
- Dashboard checks run against the demo mode (`--demo`, synthetic data), never the real database. Use the
  end-to-end tests (headless Edge, throwaway profile) for anything interactive; do not drive the user's own
  browser, because its tab list is exactly the content this project must not read.
- Start the real mode only with `--data-dir <throwaway directory>` and inspect the result with
  `WorkTrace.Diag --db-stats` (counts only). Stop processes you started by process id, never by name.
- Do not read files outside this repository.

## Working rules

- The contracts listed above are frozen. If one is wrong or missing something, stop and report it instead of
  changing it; work around it locally only when the workaround stays inside your own files.
- Stay inside the directories you were given. Do not add projects, and do not change another project's
  package references.
- Commit locally. The repository is public at github.com/nieprzecietny/work-trace: push, tag or publish anything
  only when the owner asks for exactly that, in that request. Before a push, check what the new commits add for
  real desktop content, private paths and addresses.
- A push to `main` is a release: when it changes `src/`, `packaging/` or the build settings, the release workflow
  numbers it from the latest tag, tags the commit and publishes the installer and the zip (`docs/packaging.md`).
  Say so before a push, and never edit a version number by hand.
- UI text is Polish; code, comments and identifiers are English.
