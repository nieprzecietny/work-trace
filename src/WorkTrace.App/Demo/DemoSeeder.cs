using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Tracking;

namespace WorkTrace.App.Demo;

/// <summary>Counts of what the demo seeder wrote.</summary>
public sealed record DemoSeedResult(int Topics, int Signals, int Snapshots, int ManualEntries, TimeSpan Elapsed);

/// <summary>
/// Fills the demo database with about two weeks of synthetic, deterministic activity through the real store
/// interfaces: invented clients (acme, globex, initech), a Client → Project → Task tree, RDP / SSH / browser / Excel
/// signals, idle and locked periods, labels, rules, unassigned, unknown and private signals, pins, manual entries
/// (including a manual entry overlapping computer work and uncovered gaps) and a few pending suggestions.
/// Activity is fed as synthetic snapshots through a <see cref="SpanTracker"/> into
/// <see cref="ITrackingStore.ApplyAsync"/>; assignments come from the real refresher, never written directly.
/// Everything is invented; nothing comes from the real desktop.
/// </summary>
public static class DemoSeeder
{
    public const int Days = 14;

    /// <summary>Snapshots are only taken at change points, so the tracker must tolerate long steps within a day.</summary>
    private static readonly TimeSpan SeedSnapshotGap = TimeSpan.FromHours(6);

    public static async Task<DemoSeedResult> SeedAsync(IServiceProvider services, DateTimeOffset nowUtc, TimeZoneInfo zone, CancellationToken ct = default)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var builder = new Builder(services, nowUtc, zone, ct);
        await builder.RunAsync();
        watch.Stop();
        return builder.Result(watch.Elapsed);
    }

    private sealed class DemoSignal(NormalizedSignal signal)
    {
        public NormalizedSignal Signal { get; } = signal;

        public long Id { get; set; }
    }

    private sealed class Builder(IServiceProvider services, DateTimeOffset now, TimeZoneInfo zone, CancellationToken ct)
    {
        private readonly Random _rnd = new(20261127);
        private readonly ITopicStore _topics = services.GetRequiredService<ITopicStore>();
        private readonly IRuleStore _rules = services.GetRequiredService<IRuleStore>();
        private readonly ILabelStore _labels = services.GetRequiredService<ILabelStore>();
        private readonly ITrackingStore _tracking = services.GetRequiredService<ITrackingStore>();
        private readonly IPinStore _pins = services.GetRequiredService<IPinStore>();
        private readonly IManualEntryStore _manual = services.GetRequiredService<IManualEntryStore>();
        private readonly ISuggestionStore _suggestions = services.GetRequiredService<ISuggestionStore>();
        private readonly ISettingsStore _settings = services.GetRequiredService<ISettingsStore>();
        private readonly List<DemoSignal> _signals = [];
        private readonly SpanTracker _tracker = new(SeedSnapshotGap);
        private nint _nextHandle = 0x1000;
        private int _topicCount;
        private int _snapshots;
        private int _manualCount;

        public DemoSeedResult Result(TimeSpan elapsed) => new(_topicCount, _signals.Count, _snapshots, _manualCount, elapsed);

        private async Task<long> T(string name, long? parent = null, string? code = null, string? color = null,
            bool billable = true, int? decay = null, bool archived = false, string? notes = null)
        {
            _topicCount++;
            var topic = await _topics.CreateAsync(new Topic
            {
                ParentId = parent,
                Name = name,
                Code = code,
                Color = color,
                Billable = billable,
                DecayMinutes = decay,
                Archived = archived,
                Notes = notes,
            }, ct);
            return topic.Id;
        }

        private Task<Rule> R(RuleAction action, RuleField field, MatchType match, string pattern, long? topic = null,
            SignalSource? source = null, int priority = 100, RuleOrigin origin = RuleOrigin.Manual, bool enabled = true, string? note = null) =>
            _rules.CreateAsync(new Rule
            {
                Action = action,
                Field = field,
                Match = match,
                Pattern = pattern,
                TopicId = topic,
                Source = source,
                Priority = priority,
                Origin = origin,
                Enabled = enabled,
                Note = note,
            }, ct);

        private DemoSignal S(SignalSource source, string process, string key, string display, PrivacyClass privacy,
            params (string Key, string Value)[] attrs)
        {
            var contextOnly = SignalSpecificity.IsContextOnly(source);
            var signal = new DemoSignal(new NormalizedSignal
            {
                Identity = new SignalKey(source, process, key),
                DisplayName = display,
                Privacy = privacy,
                Attributes = attrs.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal),
                WindowHandle = contextOnly ? 0 : _nextHandle++,
            });
            _signals.Add(signal);
            return signal;
        }

        private DemoSignal Private()
        {
            var signal = new DemoSignal(NormalizedSignal.PrivatePlaceholder(SignalSource.BrowserTab, _nextHandle++, isActiveInWindow: true));
            _signals.Add(signal);
            return signal;
        }

        private DateTimeOffset Local(DateOnly day, int hour, int minute) =>
            Fmt.LocalToUtc(day.ToDateTime(new TimeOnly(hour, 0)).AddMinutes(minute), zone);

        public async Task RunAsync()
        {
            // ---- Topics ----
            var acme = await T("acme", code: "ACME", color: "#2b7de9", notes: "Klient: utrzymanie infrastruktury.");
            var acmeNet = await T("Modernizacja sieci", acme, code: "ACME-NET");
            var acmeVpn = await T("Konfiguracja VPN", acmeNet);
            var acmeMig = await T("Migracja serwerów", acmeNet, decay: 30, notes: "Przenosiny serwerów aplikacyjnych.");
            var acmeSup = await T("Wsparcie bieżące", acme, code: "ACME-SUP");

            var globex = await T("globex", code: "GLX", color: "#e8833a", notes: "Klient: automatyka i elektronika.");
            var glxPlc = await T("Sterownik PLC", globex, code: "GLX-PLC");
            var glxPcb = await T("Projekt PCB", glxPlc, notes: "Projekt płytki, lutowanie i montaż prototypów.");
            var glxFw = await T("Firmware", glxPlc);
            var glxRep = await T("Raporty miesięczne", globex);

            var initech = await T("initech", code: "INI", color: "#2fa36b");
            var iniErp = await T("Migracja ERP", initech, code: "INI-ERP");
            var iniData = await T("Analiza danych", iniErp);
            var iniTrain = await T("Szkolenia", initech, archived: true);

            var internalTopic = await T("Wewnętrzne", color: "#888888", billable: false);
            var admin = await T("Administracja", internalTopic);

            // ---- Rules: the real starter set first (as on a fresh install), then the demo user's own rules ----
            await services.GetRequiredService<DatabaseMaintenance>().SeedBuiltinRulesAsync(_rules, ct);

            await R(RuleAction.MarkPrivate, RuleField.Domain, MatchType.Suffix, "bank.example", priority: 10, note: "Bankowość");
            await R(RuleAction.MarkPrivate, RuleField.Text, MatchType.Contains, "prywatne", priority: 20);
            await R(RuleAction.Ignore, RuleField.Process, MatchType.Equals, "mediaplayer", priority: 30, note: "Muzyka w tle");
            await R(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "acme.example", priority: 50);
            await R(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "initech.example", priority: 50);
            await R(RuleAction.MarkBusiness, RuleField.Process, MatchType.Equals, "kicad", priority: 60);

            await R(RuleAction.AssignTopic, RuleField.Domain, MatchType.Equals, "jira.acme.example", acmeSup);
            await R(RuleAction.AssignTopic, RuleField.Host, MatchType.Equals, "fw01.acme.example", acmeVpn, SignalSource.Ssh);
            await R(RuleAction.AssignTopic, RuleField.Host, MatchType.Suffix, ".globex.example", glxFw, priority: 110, origin: RuleOrigin.Mined);
            await R(RuleAction.AssignTopic, RuleField.Path, MatchType.Prefix, @"D:\Klienci\globex\raporty\", glxRep);
            await R(RuleAction.AssignTopic, RuleField.Domain, MatchType.Equals, "portal.initech.example", iniErp);
            await R(RuleAction.AssignTopic, RuleField.Process, MatchType.Equals, "outlook", admin, priority: 200);
            await R(RuleAction.AssignTopic, RuleField.Text, MatchType.Contains, "szkolenie", iniTrain, enabled: false, note: "Wyłączona po zakończeniu szkoleń");

            // ---- Signals (what a capture loop would have produced after the privacy gate) ----
            var sRdpAcme = S(SignalSource.Rdp, "mstsc", "srv-app01.acme.example", "srv-app01.acme.example (pulpit zdalny)", PrivacyClass.Business,
                (AttrKeys.Host, "srv-app01.acme.example"));
            var sSshFw = S(SignalSource.Ssh, "putty", "admin@fw01.acme.example", "admin@fw01.acme.example", PrivacyClass.Business,
                (AttrKeys.Host, "fw01.acme.example"), (AttrKeys.User, "admin"));
            var sJira = S(SignalSource.BrowserTab, "chrome", "jira.acme.example/browse/acme-142/ | acme-142 wymiana przełączników", "ACME-142 Wymiana przełączników", PrivacyClass.Business,
                (AttrKeys.Domain, "jira.acme.example"), (AttrKeys.Path, "jira.acme.example/browse/ACME-142/"), (AttrKeys.App, "chrome"));
            var sVpn = S(SignalSource.Vpn, "", "acme-vpn", "VPN acme-vpn", PrivacyClass.Business, (AttrKeys.Adapter, "acme-vpn"));
            var sShare = S(SignalSource.SmbShare, "", @"\\fs01.acme.example\projekty", @"\\fs01.acme.example\projekty", PrivacyClass.Business,
                (AttrKeys.Share, @"\\fs01.acme.example\projekty"));
            var sRdpGlx = S(SignalSource.Rdp, "mstsc", "eng-ws02.globex.example", "eng-ws02.globex.example (pulpit zdalny)", PrivacyClass.Business,
                (AttrKeys.Host, "eng-ws02.globex.example"));
            var sSshPlc = S(SignalSource.Ssh, "ssh", "pi@plc-test.globex.example", "pi@plc-test.globex.example", PrivacyClass.Business,
                (AttrKeys.Host, "plc-test.globex.example"), (AttrKeys.User, "pi"));
            var sKicad = S(SignalSource.Window, "kicad", "kicad – sterownik-plc.kicad_pro", "KiCad – sterownik-plc.kicad_pro", PrivacyClass.Business,
                (AttrKeys.App, "kicad"));
            var sXlsGlx = S(SignalSource.OfficeDoc, "excel", @"d:\klienci\globex\raporty\raport-2026-11.xlsx", "raport-2026-11.xlsx", PrivacyClass.Business,
                (AttrKeys.Path, @"D:\Klienci\globex\raporty\raport-2026-11.xlsx"), (AttrKeys.File, "raport-2026-11.xlsx"), (AttrKeys.Ext, "xlsx"));
            var sPortal = S(SignalSource.BrowserTab, "msedge", "portal.initech.example/zamowienia/lista/ | zamówienia", "Zamówienia – portal initech", PrivacyClass.Business,
                (AttrKeys.Domain, "portal.initech.example"), (AttrKeys.Path, "portal.initech.example/zamowienia/lista/"), (AttrKeys.App, "msedge"));
            var sXlsIni = S(SignalSource.OfficeDoc, "excel", @"d:\klienci\initech\erp\migracja-dane.xlsx", "migracja-dane.xlsx", PrivacyClass.Business,
                (AttrKeys.Path, @"D:\Klienci\initech\erp\migracja-dane.xlsx"), (AttrKeys.File, "migracja-dane.xlsx"), (AttrKeys.Ext, "xlsx"));
            var sMail = S(SignalSource.Window, "outlook", "poczta – outlook", "Poczta – Outlook", PrivacyClass.Business, (AttrKeys.App, "outlook"));
            var sTerm = S(SignalSource.TerminalTab, "windowsterminal", "powershell", "PowerShell", PrivacyClass.Business);
            var sNews = S(SignalSource.BrowserTab, "chrome", "news.example/kraj/artykul/{id}/ | wiadomości", "Wiadomości – news.example", PrivacyClass.Unknown,
                (AttrKeys.Domain, "news.example"), (AttrKeys.Path, "news.example/kraj/artykul/{id}/"));
            var sNotes = S(SignalSource.Window, "notepad", "notatki.txt – notatnik", "notatki.txt – Notatnik", PrivacyClass.Unknown);
            var sPriv = Private();
            var sPlayer = S(SignalSource.Window, "mediaplayer", "odtwarzacz", "Odtwarzacz", PrivacyClass.Ignored);

            // ---- Day by day: plan the activity, then replay it as snapshots ----
            var today = Fmt.LocalDay(now, zone);
            var acmeSet = new[] { sRdpAcme, sSshFw, sJira, sTerm };
            var globexSet = new[] { sRdpGlx, sSshPlc, sKicad, sXlsGlx };
            var initechSet = new[] { sPortal, sXlsIni };
            var commonSet = new[] { sMail, sNews, sNotes, sPriv, sPlayer };
            var scopedLabels = new List<(DemoSignal Signal, long Topic, string Note, DateTimeOffset From, DateTimeOffset To)>();
            var manualEntries = new List<ManualEntry>();

            for (var offset = Days - 1; offset >= 0; offset--)
            {
                var day = today.AddDays(-offset);
                if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    continue;
                }

                var dayStart = Local(day, 8, _rnd.Next(0, 20));
                if (dayStart >= now)
                {
                    continue;
                }

                var odd = day.DayNumber % 2 == 1;
                var focusSets = (day.DayNumber % 3) switch
                {
                    0 => acmeSet.Concat(initechSet),
                    1 => globexSet.Concat(acmeSet.Take(2)),
                    _ => initechSet.Concat(globexSet.Skip(2)),
                };
                var pool = focusSets.Concat(commonSet).ToArray();

                // Session timeline (local): work, lunch idle, work, locked, work.
                var lunchStart = Local(day, 12, _rnd.Next(0, 15));
                var lunchEnd = lunchStart.AddMinutes(30 + _rnd.Next(0, 10));
                var lockStart = Local(day, 14, _rnd.Next(0, 20));
                var lockEnd = lockStart.AddMinutes(odd ? 50 : 15);
                var dayEnd = Local(day, 16, _rnd.Next(15, 45));

                // Soldering at the bench on Mon / Wed / Fri: the computer sits idle meanwhile.
                var bench = day.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Wednesday or DayOfWeek.Friday;
                var benchStart = Local(day, 10, 0);
                var benchEnd = Local(day, 11, 30);

                var timeline = new List<(DateTimeOffset Start, DateTimeOffset End, SessionState State)>();
                if (bench)
                {
                    timeline.Add((dayStart, benchStart, SessionState.Active));
                    timeline.Add((benchStart, benchEnd, SessionState.Idle));
                    timeline.Add((benchEnd, lunchStart, SessionState.Active));
                }
                else
                {
                    timeline.Add((dayStart, lunchStart, SessionState.Active));
                }

                timeline.Add((lunchStart, lunchEnd, SessionState.Idle));
                timeline.Add((lunchEnd, lockStart, SessionState.Active));
                timeline.Add((lockStart, lockEnd, SessionState.Locked));
                timeline.Add((lockEnd, dayEnd, SessionState.Active));

                var workEnd = dayEnd < now ? dayEnd : now;
                var focus = new List<(DateTimeOffset Start, DateTimeOffset End, DemoSignal Signal)>();
                foreach (var (start, rawEnd, state) in timeline)
                {
                    var end = rawEnd < now ? rawEnd : now;
                    if (end <= start || state != SessionState.Active)
                    {
                        continue;
                    }

                    for (var t = start; t < end;)
                    {
                        var length = TimeSpan.FromMinutes(_rnd.Next(4, 40));
                        var blockEnd = t + length < end ? t + length : end;
                        focus.Add((t, blockEnd, pool[_rnd.Next(pool.Length)]));
                        t = blockEnd;
                    }
                }

                // Present: every focused signal from its first to its last focus; RDP sessions and the acme VPN /
                // share for the whole working day when acme work happened.
                var present = new List<(DateTimeOffset Start, DateTimeOffset End, DemoSignal Signal)>();
                foreach (var group in focus.GroupBy(f => f.Signal))
                {
                    var rdp = group.Key.Signal.Identity.Source == SignalSource.Rdp;
                    present.Add((rdp ? dayStart : group.Min(f => f.Start), rdp ? workEnd : group.Max(f => f.End), group.Key));
                }

                if (focus.Any(f => acmeSet.Contains(f.Signal)) && workEnd > dayStart)
                {
                    present.Add((dayStart, workEnd, sVpn));
                    present.Add((dayStart, workEnd, sShare));
                }

                await ReplayDayAsync(timeline, focus, present, dayStart, workEnd);

                // Manual entries (stored later, once).
                void M(long? topic, DateTimeOffset start, DateTimeOffset end, string? activity, string? note, ManualEntryOrigin origin)
                {
                    if (end <= now)
                    {
                        manualEntries.Add(new ManualEntry { TopicId = topic, StartUtc = start, EndUtc = end, Activity = activity, Note = note, Origin = origin });
                    }
                }

                if (bench)
                {
                    M(glxPcb, benchStart, benchEnd, "lutowanie", "Prototyp płytki sterownika, rev. B", ManualEntryOrigin.Timer);
                }

                if (odd)
                {
                    M(glxFw, lockStart, lockEnd, "pomiary", "Pomiary na stanowisku testowym", ManualEntryOrigin.Gap);
                }

                if (day.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Thursday)
                {
                    // Phone calls while the computer shows other work: overlap warnings in the report.
                    M(iniErp, Local(day, 9, 30), Local(day, 9, 50), "telefon", "Uzgodnienia harmonogramu migracji", ManualEntryOrigin.Retro);
                    M(glxPcb, Local(day, 15, 0), Local(day, 15, 45), "montaż", null, ManualEntryOrigin.Retro);
                }

                if (day.DayNumber % 2 == 0)
                {
                    M(null, lunchStart, lunchEnd, null, "Przerwa obiadowa", ManualEntryOrigin.Gap);
                }

                // A scoped label: the generic terminal belonged to initech data analysis one afternoon.
                if (offset == 2)
                {
                    scopedLabels.Add((sTerm, iniData, "Skrypty importu danych", Local(day, 13, 0), Local(day, 16, 0)));
                }
            }

            // ---- Signal ids, as stored by the tracking store ----
            var stored = (await _tracking.GetAllSignalsAsync(ct)).ToDictionary(s => s.Identity);
            foreach (var signal in _signals)
            {
                signal.Id = stored.TryGetValue(signal.Signal.Identity, out var s) ? s.Id : 0;
            }

            // ---- Labels ----
            async Task L(DemoSignal signal, long topic, string? note, DateTimeOffset? from = null, DateTimeOffset? to = null)
            {
                if (signal.Id != 0)
                {
                    await _labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topic, Note = note, FromUtc = from, ToUtc = to }, ct);
                }
            }

            await L(sRdpAcme, acmeMig, "Serwer aplikacyjny przenoszony do nowej serwerowni");
            await L(sKicad, glxPcb, "Projekt płytki sterownika");
            await L(sXlsIni, iniData, null);
            foreach (var (signal, topic, note, from, to) in scopedLabels)
            {
                await L(signal, topic, note, from, to);
            }

            // ---- Manual entries ----
            foreach (var entry in manualEntries)
            {
                await _manual.CreateAsync(entry, ct);
                _manualCount++;
            }

            // ---- Pins ----
            await _pins.StartAsync(acmeMig, "Czekam na kopię zapasową", now.AddMinutes(-40), ct);
            var yesterday = today.AddDays(-1);
            var pastPin = await _pins.StartAsync(iniData, "Import danych w toku", Local(yesterday, 13, 0), ct);
            await _pins.StopAsync(pastPin.Id, Local(yesterday, 14, 30), ct);

            // ---- Pending suggestions ----
            if (sTerm.Id != 0)
            {
                await _suggestions.AddIfNewAsync(new Suggestion
                {
                    Kind = SuggestionKind.AssignSignal,
                    SignalId = sTerm.Id,
                    TopicId = glxFw,
                    Confidence = 0.62,
                    Evidence = "Często otwarty razem z plc-test.globex.example",
                    DedupKey = $"assign:{sTerm.Id}:{glxFw}",
                    CreatedUtc = now.AddHours(-3),
                }, ct);
            }

            var minedRule = new Rule
            {
                Action = RuleAction.AssignTopic,
                TopicId = acmeMig,
                Source = SignalSource.Rdp,
                Field = RuleField.Host,
                Match = MatchType.Suffix,
                Pattern = ".acme.example",
                Priority = 200,
                Origin = RuleOrigin.Mined,
            };
            await _suggestions.AddIfNewAsync(new Suggestion
            {
                Kind = SuggestionKind.NewRule,
                TopicId = acmeMig,
                PayloadJson = SuggestionPayload.Serialize(new NewRulePayload(minedRule, 3, 1.0)),
                Confidence = 1.0,
                Evidence = "3 z 3 potwierdzonych sesji RDP na hostach *.acme.example należy do tego tematu.",
                DedupKey = $"rule:{minedRule.Action}:{minedRule.Source}:{minedRule.Field}:{minedRule.Match}:{minedRule.Pattern}:{acmeMig}",
                CreatedUtc = now.AddHours(-5),
            }, ct);

            var settings = await _settings.GetAsync(ct);
            await _settings.SaveAsync(settings with { RoundingMinutes = 15 }, ct);

            // ---- Assignments: the real classification pass ----
            await services.GetRequiredService<IClassificationRefresher>().RefreshAsync(ct);
        }

        /// <summary>Replays one planned day as snapshots at every change point, then stops all spans at its end.</summary>
        private async Task ReplayDayAsync(
            List<(DateTimeOffset Start, DateTimeOffset End, SessionState State)> timeline,
            List<(DateTimeOffset Start, DateTimeOffset End, DemoSignal Signal)> focus,
            List<(DateTimeOffset Start, DateTimeOffset End, DemoSignal Signal)> present,
            DateTimeOffset dayStart,
            DateTimeOffset workEnd)
        {
            if (workEnd <= dayStart)
            {
                return;
            }

            var points = new SortedSet<DateTimeOffset>();
            foreach (var (start, end, _) in timeline)
            {
                points.Add(start);
                points.Add(end);
            }

            foreach (var (start, end, _) in focus.Concat(present))
            {
                points.Add(start);
                points.Add(end);
            }

            foreach (var at in points.Where(p => p >= dayStart && p < workEnd))
            {
                var state = timeline.FirstOrDefault(s => s.Start <= at && at < s.End).State;
                if (state == default)
                {
                    state = SessionState.Active;
                }

                var focused = state == SessionState.Active ? focus.FirstOrDefault(f => f.Start <= at && at < f.End).Signal : null;
                var signals = present.Where(p => p.Start <= at && at < p.End).Select(p => p.Signal).ToList();
                if (focused is not null && !signals.Contains(focused))
                {
                    signals.Add(focused);
                }

                var snapshot = new Snapshot(at, focused?.Signal.WindowHandle ?? 0, state, [.. signals.Select(s => s.Signal)]);
                await _tracking.ApplyAsync(_tracker.Apply(snapshot), ct);
                _snapshots++;
            }

            await _tracking.ApplyAsync(_tracker.Stop(workEnd), ct);
        }
    }
}
