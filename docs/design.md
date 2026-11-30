# WorkTrace design

Local Windows time tracker that bills parallel threads of work. It records which windows, sessions and
documents exist and which one has focus, lets the user add off-computer time by hand, learns the mapping to
billing topics from the user's labels, and reports hours per client / project / task. Nothing leaves the machine.

```
Collectors -> ISignalNormalizer (privacy gate) -> ISpanTracker -> ITrackingStore (SQLite)
                                                                        |
        labels -> rules -> ML.NET model -> context propagation   (IClassificationPipeline: signal -> topic)
                                                                        |
                         IAllocationEngine (pure function, computed at report time)
                                                                        |
                 Blazor dashboard on 127.0.0.1  +  CSV/XLSX export  +  tray icon
```

The contracts are in `src/WorkTrace.Core/Model` and `src/WorkTrace.Core/Abstractions`; their doc comments are
part of this specification. The storage contract is `src/WorkTrace.Data/Schema/001_initial.sql`.

## 1. Signals

| Source | Content | Notes |
|---|---|---|
| Window | process, title | least specific; a browser's Window signal never carries the page title |
| BrowserTab | tab title, domain, address (domain and path) | Unknown until the domain is allow-listed, a topic rule assigns the tab or the user triages it. The address belongs to the tab's identity, so "All workflows" of two repositories are two signals, and the triage page shows it under the title. The address is readable only for the active tab of the foreground window; the collector remembers it per tab, and a tab whose address was never seen is not recorded |
| TerminalTab | tab title, working folder | Windows Terminal tabs, console windows. Keyed by `user@host` for a remote shell, else by the folder, else by the title. The folder comes from the `cmd` process where the shell behind the title is certain (a classic console window, or a terminal with one tab), otherwise from a title written by the prompt (`D:\work\acme>`; opt-in for `cmd` in the settings, a profile line for PowerShell). A folder-keyed tab stores the folder, not the title, so the running command is never kept. Command history is not read |
| Rdp | target host | from the mstsc title, command line, .rdp file, TCP endpoint |
| Ssh | user@host, saved session | PuTTY windows, ssh.exe processes |
| OfficeDoc | full document path | Excel, Word, PowerPoint |
| ExplorerPath | folder path incl. UNC | Explorer windows and tabs |
| Vpn, SmbShare | adapter / share | context only: evidence for classification, never accrue time |

## 2. Privacy (hard requirements)

1. The application makes no outbound network connection of its own. The one exception is the update check, made
   only when the user presses "Sprawdź, czy jest nowsza wersja" (Ustawienia → O programie): one request to
   GitHub's public API for the number of the latest release. It carries nothing about the user or the data (no
   account, no cookie, no identifier; the user agent is the product name and version) and nothing from the
   answer is used beyond a version number and a link under the project's own release pages. It is never made
   in the background, in the demo, or in the Store build, which the Store updates. The link to the download
   page next to it is an ordinary link that the user's browser opens, without a referrer.
   The dashboard listens on 127.0.0.1 only, requires the
   token handed out by the tray icon, and validates the Host header. The token exchange redirects to the start
   page, or to one of the dashboard's own pages named in the link (a single path segment such as `/luki`); it
   never redirects anywhere else. The one way data can leave the machine is the assistant endpoint of section 7,
   which is off until the user switches it on.
2. Private browsing windows and anything matching a MarkPrivate rule are never stored: only the per-source
   `(private)` placeholder accrues duration.
3. Hybrid default when no gate rule matches: Window and BrowserTab signals are `Unknown`; all other sources are
   `Business`. Unknown signals stay local, wait for triage, are not used for training and are not exported.
   A topic rule is a triage decision too: an Unknown signal that an enabled AssignTopic rule assigns becomes
   `Business` in the same classification pass, so it leaves the triage queue at once (also when the rule is
   new and the signal was already waiting) and is not taken by retention. A gate rule always goes first: what
   a MarkPrivate rule matches is never stored and what an Ignore rule matches is never classified.
   Starter rules (`BuiltinRules`) mark common work processes as Business and common personal domains as Private
   (banking, personal mail, social, health, dating, adult, and entertainment that is never work: Netflix, Twitch,
   Spotify). Sites that are work for some and leisure for others, such as YouTube, are left to triage, because a
   private rule would make their pages impossible to assign to a topic. The list is versioned: a database receives
   only the entries added since it was seeded, and never an entry whose domain or process the user already has a
   rule for. The rules page lists the user's own rules by name and shows the builtin lists as categories with
   counts (banking, adult content, work tools, ...): the entries of a category appear only when the user unfolds
   it, and a category can be switched off or on as a whole.
4. Marking a signal private scrubs it retroactively (durations survive, content does not). Untriaged Unknown
   signals lose their content after `UnknownRetentionDays`. In both cases the content is removed from the database
   files, not only from the tables: connections run with `secure_delete` and the WAL is truncated after the purge.
5. Command lines are never stored. Collectors pass every command line through `SecretRedactor.RedactCommandLine`
   first; the normalizer keeps only parsed host / user / session and drops the rest. Window and terminal titles
   pass through the same redactor, because a console title is often the running command line.
   Of a browser tab's address the normalizer keeps the domain and the path, as `domain/segment/.../`. The query,
   the fragment, credentials and the port never survive. A path segment that is a value rather than a name is
   stored as `{id}`: a GUID, a hash, a base64 or similar token, a number of nine or more digits, coordinates, a
   parameter list, anything the redactor masked (`SignalText.IsPathName`; the test errs towards `{id}`). So
   `docs.acme.example/document/d/{id}/edit/` is kept and the document's identifier is not, and the pages such a
   value tells apart share one address. Rules match the address with the field Path, the gate included.
6. Only attribute keys in `AttrKeys.Persistable` are persisted.
7. No code logs titles, URLs, paths, hosts or command lines, at any log level. The log file holds levels,
   categories, event ids, exception type names and stack traces; never a formatted message.
8. Until the privacy rules were loaded once, the capture loop records placeholders only (fail closed).

## 3. Tracking (ISpanTracker)

- A signal is focused when `WindowHandle != 0`, `WindowHandle == Snapshot.ForegroundWindow` and `IsActiveInWindow`.
- Present spans exist for every signal in the snapshot. Focused spans exist only while the state is Active or
  Idle. In the Paused state the tracker stops all spans and starts none.
- Several signals with the same identity in one snapshot share one span per kind; focused if any of them is.
- A span starts at the AtUtc of the snapshot that first shows it and stops at the AtUtc of the first snapshot
  that no longer does, so consecutive spans tile without holes.
- Discontinuity: when the time since the previous snapshot exceeds `MaxSnapshotGapSeconds`, or time went
  backwards, all open spans stop at the previous snapshot's time, `Discontinuity` is set, and the current
  snapshot starts new spans at its own time.
- A tracked signal whose display name, privacy or attributes changed is reported in `AttributeUpdates`.
- Sleep: when the process did not tick for longer than `MaxSnapshotGapSeconds`, the capture loop closes all spans
  at the last tick and records the missing time as session state Suspended, so it becomes a gap. Time missing while
  tracking was paused, or while the application was not running, has no session state and is not a gap.

## 4. Allocation (IAllocationEngine)

Definitions, evaluated per elementary interval (a maximal interval in which nothing changes):

- **Thread**: Topic(id), Unassigned, Private or Ignored.
- **Resolution** of a signal at time t: the scoped assignment covering t, else the unscoped one, else Unassigned.
- **Computer foreground** `C`: exists only in state Active. Among signals with a Focused span covering t, ordered
  by `SignalSpecificity` descending, the first whose resolution is not Unassigned decides the thread; if all are
  Unassigned the thread is Unassigned; without any focused signal there is no `C`. Context-only sources are skipped.
- **Focus winner**: the thread chosen by the same specificity rule among the signals with a Focused span
  covering t, regardless of session state. In state Active the focus winner is `C`.
- **Touch** of a topic: a maximal period of at least `MinTouchSeconds` during which the topic is the focus winner.
  The topic becomes touched at period start + `MinTouchSeconds`. A focused signal that is not the winner (for
  example the generic Window signal under an Rdp signal) never produces a touch, so it cannot influence billing.
- **Background** `B` (state Active only): every Topic thread other than the foreground that has a Present span
  covering t and whose latest touch ended at most its decay (`Topic.DecayMinutes ?? Settings.DecayMinutes`) before t.
  Only Topic threads can be background.
- **Pins**: a pinned topic counts as background in states Active and Idle. An open pin ends at
  `min(Now, Start + PinMaxMinutes)` (no cap when `PinMaxMinutes` is 0).
- **Manual** `M`: topics of manual entries with a topic covering t. An open entry ends at
  `min(Now, Start + ManualTimerMaxHours)`. Manual entries apply in every state, also when the tracker was not running.

Who is active:

| Situation | Foreground set F | Background set B' |
|---|---|---|
| M not empty | M (IsManual, IsForeground) | `C` if it exists and is not in M (state Active), plus B (Active), plus pins (Active, Idle), minus M |
| M empty, Active | `C` if it exists | B plus pins, minus F |
| M empty, Idle | none | pins |
| M empty, Locked or Suspended | none | none (gap candidate) |
| Paused, or no session-state row | none | none (not a gap) |

Shares, with f = |F| and b = |B'|:

| Mode | F threads | B' threads |
|---|---|---|
| Weighted | `1/f` when b = 0, else `w/f` | `(1-w)/b` |
| Equal | `1/(f+b)` | `1/(f+b)` |
| Full | 1 | 1 |
| ForegroundOnly | `1/f` | 0 |

- With F empty and b > 0: Weighted and Equal give `1/b`, Full gives 1, ForegroundOnly gives 0.
- `w` is `Settings.ForegroundWeight`.
- Private foreground: by default a Private or Ignored foreground keeps its weighted share (unbilled). When
  `PrivateForegroundReleasesShare` is set, every F thread is Private or Ignored and b > 0, F gets 0 and each B'
  thread gets `1/b` in the Weighted and Equal modes (Full and ForegroundOnly are unaffected). An Unassigned
  foreground always keeps its share (it is pending triage).
- Invariants: in every interval with at least one active thread the Weighted shares sum to 1 and the Equal shares
  sum to 1; ForegroundOnly shares sum to 1 when F is not empty, else 0. Nothing accrues in Locked, Suspended or
  Paused time without a manual entry.
- Output is clipped to [FromUtc, ToUtc). Adjacent slices of one thread with identical flags and shares are merged.

Gaps: maximal periods in state Idle, Locked or Suspended in which nothing accrued and no manual entry (including
break entries, `TopicId == null`) applies, at least `MinGapMinutes` long. Adjacent periods merge; the reason is
the state covering most of the gap.

Overlaps: for each manual entry (break entries included), every period of at least 60 s in state Active where a
computer foreground exists that is not one of the manual topics.

Summary (IAllocationSummarizer): totals per thread per local day; slices are split at local midnight.
`Duration` is the sum of `DurationFor(mode)`, `ForegroundDuration` the sum of `Length * ForegroundOnlyShare`,
`ManualDuration` the manual part of `Duration`. Rounding applies to `Duration` per thread per day (round up to the
step, or to the nearest step with midpoints away from zero; zero stays zero).

## 5. Classification and learning

Resolution order per signal (IClassificationPipeline):

1. Privacy Private or Ignored -> the same disposition.
2. Unscoped label -> topic (method Label). Scoped labels add scoped assignments.
3. First matching enabled AssignTopic rule -> topic (method Rule). The pipeline changes no signal; the refresh
   that runs it then marks the Unknown signals resolved this way as Business (section 2.3). A label on an
   Unknown signal does not.
4. Model, only for signals with Privacy Business: confidence >= `ModelAutoThreshold` assigns (method Model);
   between `ModelSuggestThreshold` and auto creates an AssignSignal suggestion.
5. Otherwise Unassigned.

Background learning, after labels change and once a day:

- **Training**: examples are signals with a label, an accepted suggestion or a rule hit; Business signals only.
  Text features are word and character n-grams of the tokens plus context tokens. Skipped below two topics or
  below `ModelMinExamplesPerTopic` per topic.
- **Rule mining**: a key (host, domain, path prefix, share, session, token) that matches at least
  `RuleMiningMinSupport` confirmed signals with purity >= `RuleMiningMinPurity` becomes a NewRule suggestion.
- **Grouping**: unassigned signals sharing a strong key, most focused time first.
- **Propagation**: an unassigned signal that consistently co-occurs with one topic gets a suggestion, never an
  automatic assignment.
- Context tokens: per signal, the context signals (VPN, share) most often present with it, e.g. `vpn:acme-vpn`.

Suggestion dedup keys: `assign:{signalId}:{topicId}`, `rule:{action}:{source}:{field}:{match}:{pattern}:{topicId}`,
`group:{field}:{value}`.

## 6. Manual track

- Manual timer: start/stop from the tray or the global hotkey with a quick-pick of recent topics, an optional
  activity kind and a note. At most one timer runs.
- Retro entry: topic, date, from-to or duration, activity, note; editable.
- Gaps: on return the tray asks what the idle/locked time was; one click assigns it to a recent manual topic,
  continues the last topic, or marks a break. Absences longer than 8 hours are not prompted (they would come up
  every morning) but stay on the gaps page.
- The gap prompt is a card in the corner of the primary screen, in the system's light or dark app mode: the
  length and the time range of the absence, up to four recent topics (name, the topics above it, its colour),
  "Przerwa", a link that opens the gaps page for any other topic, and "Później". It never takes focus, ignores
  clicks in the first 0.4 s after it appears (a click meant for the window underneath), and closes itself after
  two minutes, counted only while the pointer is elsewhere.
- Forgotten timer: reminder after `ManualTimerReminderMinutes` of continuous computer activity; hard stop after
  `ManualTimerMaxHours`.

## 7. Assistant access (MCP)

The running application can serve a Model Context Protocol endpoint at `/mcp` on the dashboard's loopback port,
so that an AI assistant (for example Claude Code) can answer questions about the user's time. The application
still connects to nothing; the assistant calls in. Whatever a tool returns becomes part of the assistant's
conversation and is sent to the model provider, so access is the user's explicit choice, in three switches
(`TrackerSettings.McpEnabled`, `McpDetails`, `McpActions`), all off by default and applied at once:

| Level | Switch | Tools | What they give |
|---|---|---|---|
| Reading | MCP on | `get_status`, `list_topics`, `get_time_report`, `get_day_timeline`, `list_gaps`, `list_manual_entries` | topics, hours, periods, gaps; manual entries without activity and note |
| Details | Details | `get_topic_activity`; activity and note in `list_manual_entries` and `get_status` | names of business signals assigned to a topic, with focused and open minutes |
| Actions | Actions | `start_timer`, `stop_timer`, `add_manual_entry`, `assign_gap`, `pin_topic`, `unpin_topic` | additive changes through the same services as the dashboard; nothing is edited or deleted |

Rules that hold at every level:

- Private and ignored time is not reported, not even as a duration. Unassigned time is one number.
- A signal is named only when it is a business signal with its content intact; private, ignored, expired and
  untriaged signals never are, even when an assignment points at a topic. Only the name is given: attributes
  such as a tab's address, a path or a host are never returned.
- Rules and the builtin lists are not exposed.
- A tool whose switch is off stays listed and answers with an error that says where the switch is, so the
  assistant can tell the user instead of guessing.

Access control: the endpoint is opened by its own key, sent as a bearer token. The key is random, kept in the
database so the assistant's configuration survives restarts, shown on the settings page (hidden until asked
for) and replaceable there. The dashboard cookie and token do not open the endpoint and the key does not open
the dashboard. Host and Origin are checked as for every request, so a page in a browser cannot reach it. A
caller without the key gets 401 whether or not the endpoint is on; with the key and the endpoint off, 403.

The transport is stateless Streamable HTTP: every request stands alone and the server never calls the client.
Every tool call, refusals included, is recorded in memory with what was asked (never what was returned) and
shown on the settings page; it is not written to the log file.

## 8. Conventions

- Target framework net10.0 (net10.0-windows where Windows APIs are needed). Warnings are errors.
- All stored and exchanged timestamps are UTC; local time only at the UI and in the summarizer.
- UI text is Polish; code, comments and identifiers are English.
- Each project registers its services with a public static `IServiceCollection` extension; collectors use the
  `AddWorkTraceCapture*` naming so the Diag tool finds them.
- Tests use xUnit. Tests that touch the live desktop carry `[Trait("Category", "Live")]`.

## 9. Dashboard port at start

The dashboard listens on one loopback port, saved in the settings so that the address (and with it an assistant's
MCP address) stays the same from start to start. A blocked port must never keep the tracker from starting.

- A new port is a random free one from 20000-44999. Windows hands out and reserves ports from 49152 up: Hyper-V
  and WinNAT reserve blocks of a hundred there at every boot, different ones each time.
- At start the saved port is tried first. When it cannot be listened on, the reason is found out:
  - **A range Windows reserved** (bind fails with access denied, nothing holds the port): there is no program to
    name or close. A new port is picked and saved.
  - **A program holds it** (found in the system's TCP table): when the program can be closed, a tray card names
    it (process name and id, nothing else is read) and asks: close it and keep the port, or use another port.
    No answer within 30 seconds, the cross, or a program that cannot be closed (the system's, another user's,
    an elevated one) all mean another port.
- Closing is as gentle as the program allows: one with a window is asked to close and given 15 seconds, and is
  never ended by force; one without a window cannot be asked and is ended. Only the program that was named is
  closed. When the port is not free afterwards, a new one is picked.
- A replaced port is announced by a tray balloon and on the settings page for the rest of that run, with the
  reason and the new port. The log gets the event and the kind of reason, never the program's name.
- The demo mode asks nothing and closes nothing.
