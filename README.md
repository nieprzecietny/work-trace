# WorkTrace

**A local Windows time tracker that bills parallel threads of work.**

[![CI](https://github.com/nieprzecietny/work-trace/actions/workflows/ci.yml/badge.svg)](https://github.com/nieprzecietny/work-trace/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/nieprzecietny/work-trace)](https://github.com/nieprzecietny/work-trace/releases/latest)
[![License: AGPL-3.0](https://img.shields.io/badge/license-AGPL--3.0-blue.svg)](LICENSE)
[![Sponsor](https://img.shields.io/badge/sponsor-GitHub%20Sponsors-ea4aaa.svg)](https://github.com/sponsors/nieprzecietny)

Polska wersja: [README.pl.md](README.pl.md)

![A working day in the dashboard: hours per topic and a timeline with foreground and background threads](docs/images/dashboard-day.png)

A remote session to one client is running a migration, you answer another client's ticket in the browser, and a
build for a third one scrolls in a terminal. A classic tracker bills the window in front and forgets the rest.
WorkTrace records what is open and what has focus, splits every minute between the thread you are working on and
the threads waiting for you in the background, and learns from your labels which window belongs to which client,
project and task. Nothing leaves your computer.

> The interface is in Polish for now. Code, comments and technical documentation are in English.

## What it does

- **Bills parallel work.** The foreground thread gets most of the time (70 % by default), threads that are open
  and were touched recently share the rest, and a thread you are waiting on can be pinned. Reports can also show
  an equal split, full time for every thread, or the foreground only: allocation is computed from the raw
  recording, so changing a label or the mode recalculates the past.
- **Recognises what you work on**, not just which program: the host of a Remote Desktop session, `user@host`
  of PuTTY and SSH sessions, the working folder of a console or terminal tab, the full path of an Excel, Word or
  PowerPoint document, Explorer folders including network shares, browser tabs, and as supporting evidence the
  active VPN and mapped shares.
- **Learns locally.** Your labels become rules; an ML.NET classifier trained on your own data suggests the rest
  and assigns only what it is sure about. No language model, no cloud.
- **Covers time away from the keyboard.** A manual timer from the tray or a global hotkey for soldering,
  assembly or a phone call; entries added after the fact; and when you come back from a break, one click says
  what the break was.
- **Reports per client, project and task**, per day, with rounding, and exports to CSV and XLSX.
- **Optionally answers an AI assistant** through a local [MCP endpoint](#ai-assistants-mcp), with separate
  switches for what the assistant may see and do.

| | |
|---|---|
| ![Weekly report per client, project and task](docs/images/dashboard-reports.png) | ![The card that asks what an away period was](docs/images/gap-prompt.png) |

## Privacy

WorkTrace watches window titles, which is exactly the kind of data that must not wander off, so privacy is a set
of hard rules rather than a setting:

- **No outbound connections of its own.** The dashboard listens on `127.0.0.1` only, behind a per-run token. The
  one request the application can make is the update check you start yourself (Settings → About): it asks GitHub
  for the number of the latest release and sends nothing about you or your data. The Store build does not have it.
- **Private things are never stored.** Private browser windows and anything matching a privacy rule leave only
  a duration under "(private)". Builtin lists cover banking, personal mail, social media, health, dating, adult
  content and entertainment; you see them as categories and can switch each off.
- **Unknown stays local and expires.** A browser tab or window nobody has classified waits for your decision,
  is not used for learning, is not exported, and loses its content after 14 days.
- **No command lines, no secrets.** Command lines are parsed for host, user and session and then dropped;
  passwords in titles and command lines are redacted before anything is stored.
- **Marking something private erases it retroactively**, from the database files too, not just from the tables.
- **The log file holds no titles, URLs, paths or hosts.**

The full rules are in [docs/design.md](docs/design.md).

![Privacy rules: your own rules by name, builtin lists as categories](docs/images/privacy-rules.png)

## Install

Requirements: Windows 10 (version 2004) or Windows 11, 64-bit. The packages bring their own .NET runtime.

- **Installer** – `WorkTrace-Setup-<version>-x64.exe` from the
  [Releases](https://github.com/nieprzecietny/work-trace/releases) page. It installs for the current user and
  needs no administrator rights. The installer is not code-signed yet, so Windows SmartScreen will ask before
  running it.
- **Portable** – unpack `WorkTrace-<version>-win-x64-portable.zip` anywhere and run `WorkTrace.App.exe`.
- **Microsoft Store** – the MSIX package is built by this repository; the Store listing is not published yet.

Run WorkTrace without administrator rights: an elevated process gets only document titles from Office, not
their paths.

## First steps

1. Start WorkTrace. It lives in the notification area; double-click the icon to open the dashboard in your
   browser.
2. In **Tematy** create your clients, projects and tasks.
3. Work as usual. In **Do oznaczenia** label what was recorded: assign it to a topic, mark it private or ignore
   it. After a few labels per topic, check **Sugestie**: proposed rules and assignments wait for one click.
4. **Dziś** shows the day's timeline, **Luki** the away periods nobody accounted for, **Raporty** the hours.

To look around without recording anything, start it with synthetic data: `WorkTrace.App.exe --demo`.

## AI assistants (MCP)

WorkTrace can serve a [Model Context Protocol](https://modelcontextprotocol.io/) endpoint so an assistant such
as Claude Code can answer "how many hours did I spend on acme last week?" or start the timer for you. It is
**off by default**: whatever a tool returns becomes part of the assistant's conversation and is sent to the
model provider. You choose the level in **Ustawienia → Asystent AI (MCP)**:

| Switch | Tools | What the assistant gets |
|---|---|---|
| MCP on | `get_status`, `list_topics`, `get_time_report`, `get_day_timeline`, `list_gaps`, `list_manual_entries` | topics, hours, periods, unassigned away periods |
| Details | `get_topic_activity` | names of the work windows, hosts, documents and folders assigned to a topic; notes of manual entries |
| Actions | `start_timer`, `stop_timer`, `add_manual_entry`, `assign_gap`, `pin_topic`, `unpin_topic` | the manual timer, new entries, booking away periods; nothing is edited or deleted |

Whatever the switches say, private and ignored time is not reported at all, unclassified windows are never
named, and your rules are not exposed. Every call the assistant makes is listed on the settings page.

The settings page shows the command to connect Claude Code, with your key filled in:

```
claude mcp add --transport http --scope user worktrace http://127.0.0.1:<port>/mcp --header "Authorization: Bearer <key>"
```

The endpoint answers only while WorkTrace is running.

![The MCP card in the settings: three switches, the connect command and the list of calls](docs/images/settings-mcp.png)

## Build from source

Needs the .NET SDK 10 on Windows.

```
dotnet build WorkTrace.sln -v q --nologo
dotnet test WorkTrace.sln --nologo --filter "Category!=Live"
dotnet run --project src/WorkTrace.App -- --demo
```

Packages:

```
powershell -ExecutionPolicy Bypass -File packaging/build-installer.ps1
powershell -ExecutionPolicy Bypass -File packaging/build-msix.ps1
```

[docs/packaging.md](docs/packaging.md) covers the installer, the Store package and the release workflow;
[docs/design.md](docs/design.md) is the specification; [CONTRIBUTING.md](CONTRIBUTING.md) has the rules for
working on the code.

| Project | What is in it |
|---|---|
| `WorkTrace.Core` | model, contracts, signal normalisation, rules, privacy gate, span tracking, allocation |
| `WorkTrace.Data` | SQLite storage |
| `WorkTrace.Capture.Windows` | collectors: windows, browsers, terminals, RDP, SSH, Office, Explorer, network |
| `WorkTrace.Learning` | ML.NET classifier, rule mining, grouping |
| `WorkTrace.App` | tray icon, dashboard (Blazor Server on loopback), reports, MCP endpoint |
| `WorkTrace.Diag` | prints what the collectors see, as counts only |

## Status

Version 0.1.0, an early release built for and tested on one Windows 11 workstation.

- Chrome and Edge are the tested browsers; Firefox, Brave, Vivaldi and Opera use the same code path but were not
  verified.
- Remote Desktop and Office titles are parsed for English and Polish Windows; the Polish wording was not
  verified on a real system yet.
- The Store package and the installer are built and validated here but have not been through Store
  certification.
- The address of a browser tab is readable only while the tab is active; a tab that was never in front is not
  recorded.
- PowerShell does not change its process folder on `cd`; the settings page shows the one-line profile entry
  that puts the folder into the tab title.

## License

WorkTrace is free software under the [GNU Affero General Public License, version 3](LICENSE) (AGPL-3.0).

In short: anyone, companies included, may use, study, change and share it free of charge. If you pass a
changed version on to others, or let others use it over a network, you have to give them its source code under
the same license.

If you use WorkTrace to bill commercial work, there is a commercial license for USD 10 per seat per year, free
when the work you bill is open source, paid through
[GitHub Sponsors](https://github.com/sponsors/nieprzecietny). The AGPL does not oblige you to buy it; it is the
fair way to pay for the tool, and what an organisation that cannot use AGPL software needs. Closed products
built on WorkTrace need a separate agreement. Details: [COMMERCIAL.md](COMMERCIAL.md).

This summary is not legal advice; the license text is what counts. Third-party components and their licenses
are listed in [NOTICE](NOTICE).
