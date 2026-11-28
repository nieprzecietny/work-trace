using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

/// <summary>
/// Fills an <see cref="InMemoryDatabase"/> with about two weeks of synthetic, deterministic activity:
/// invented clients (acme, globex, initech), a Client → Project → Task tree, RDP / SSH / browser / Excel signals
/// with focused and present spans, idle and locked periods, labels, rules, unassigned signals, pins and manual
/// entries. Everything is invented; nothing comes from the real desktop.
/// </summary>
public static class DemoSeeder
{
    public const int Days = 14;

    public static void Seed(InMemoryDatabase db, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        lock (db.Sync)
        {
            new Builder(db, nowUtc, zone).Run();
        }
    }

    private sealed class Builder(InMemoryDatabase db, DateTimeOffset now, TimeZoneInfo zone)
    {
        private readonly Random _rnd = new(20261127);
        private readonly DateTimeOffset _created = now.AddDays(-60);

        private long T(string name, long? parent = null, string? code = null, string? color = null,
            bool billable = true, int? decay = null, bool archived = false, string? notes = null)
        {
            var topic = new Topic
            {
                Id = db.NextId(),
                ParentId = parent,
                Name = name,
                Code = code,
                Color = color,
                Billable = billable,
                DecayMinutes = decay,
                Archived = archived,
                Notes = notes,
                CreatedUtc = _created,
            };
            db.Topics.Add(topic);
            return topic.Id;
        }

        private long S(SignalSource source, string process, string key, string display, PrivacyClass privacy,
            params (string Key, string Value)[] attrs)
        {
            var signal = new Signal
            {
                Id = db.NextId(),
                Identity = new SignalKey(source, process, key),
                DisplayName = display,
                Privacy = privacy,
                Attributes = attrs.ToDictionary(a => a.Key, a => a.Value),
                FirstSeenUtc = now.AddDays(-Days),
                LastSeenUtc = now,
            };
            db.Signals.Add(signal);
            return signal.Id;
        }

        private void A(long signal, Disposition disposition, long? topic = null, AssignmentMethod method = AssignmentMethod.Rule,
            long? rule = null, DateTimeOffset? from = null, DateTimeOffset? to = null, double confidence = 1.0) =>
            db.Assignments.Add(new Assignment
            {
                SignalId = signal,
                Disposition = disposition,
                TopicId = topic,
                Method = method,
                RuleId = rule,
                FromUtc = from,
                ToUtc = to,
                Confidence = confidence,
            });

        private long R(RuleAction action, RuleField field, MatchType match, string pattern, long? topic = null,
            SignalSource? source = null, int priority = 100, RuleOrigin origin = RuleOrigin.Manual, bool enabled = true, string? note = null)
        {
            var rule = new Rule
            {
                Id = db.NextId(),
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
                CreatedUtc = _created,
            };
            db.Rules.Add(rule);
            return rule.Id;
        }

        private DateTimeOffset Local(DateOnly day, int hour, int minute) =>
            Fmt.LocalToUtc(day.ToDateTime(new TimeOnly(hour, 0)).AddMinutes(minute), zone);

        public void Run()
        {
            // ---- Topics ----
            var acme = T("acme", code: "ACME", color: "#2b7de9", notes: "Klient: utrzymanie infrastruktury.");
            var acmeNet = T("Modernizacja sieci", acme, code: "ACME-NET");
            var acmeVpn = T("Konfiguracja VPN", acmeNet);
            var acmeMig = T("Migracja serwerów", acmeNet, decay: 30, notes: "Przenosiny serwerów aplikacyjnych.");
            var acmeSup = T("Wsparcie bieżące", acme, code: "ACME-SUP");

            var globex = T("globex", code: "GLX", color: "#e8833a", notes: "Klient: automatyka i elektronika.");
            var glxPlc = T("Sterownik PLC", globex, code: "GLX-PLC");
            var glxPcb = T("Projekt PCB", glxPlc, notes: "Projekt płytki, lutowanie i montaż prototypów.");
            var glxFw = T("Firmware", glxPlc);
            var glxRep = T("Raporty miesięczne", globex);

            var initech = T("initech", code: "INI", color: "#2fa36b");
            var iniErp = T("Migracja ERP", initech, code: "INI-ERP");
            var iniData = T("Analiza danych", iniErp);
            var iniTrain = T("Szkolenia", initech, archived: true);

            var internalTopic = T("Wewnętrzne", color: "#888888", billable: false);
            var admin = T("Administracja", internalTopic);

            // ---- Rules ----
            R(RuleAction.MarkPrivate, RuleField.Domain, MatchType.Suffix, "bank.example", priority: 10, note: "Bankowość");
            R(RuleAction.MarkPrivate, RuleField.Text, MatchType.Contains, "prywatne", priority: 20);
            R(RuleAction.Ignore, RuleField.Process, MatchType.Equals, "mediaplayer", priority: 30, note: "Muzyka w tle");
            R(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "acme.example", priority: 50);
            R(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "initech.example", priority: 50);
            R(RuleAction.MarkBusiness, RuleField.Process, MatchType.Equals, "kicad", priority: 60, origin: RuleOrigin.Builtin);
            R(RuleAction.MarkBusiness, RuleField.Process, MatchType.Equals, "mstsc", priority: 60, origin: RuleOrigin.Builtin);

            var rJira = R(RuleAction.AssignTopic, RuleField.Domain, MatchType.Equals, "jira.acme.example", acmeSup);
            var rFw = R(RuleAction.AssignTopic, RuleField.Host, MatchType.Equals, "fw01.acme.example", acmeVpn, SignalSource.Ssh);
            var rGlx = R(RuleAction.AssignTopic, RuleField.Host, MatchType.Suffix, ".globex.example", glxFw, priority: 110, origin: RuleOrigin.Mined);
            var rRep = R(RuleAction.AssignTopic, RuleField.Path, MatchType.Prefix, @"D:\Klienci\globex\raporty\", glxRep);
            var rIni = R(RuleAction.AssignTopic, RuleField.Domain, MatchType.Equals, "portal.initech.example", iniErp);
            var rMail = R(RuleAction.AssignTopic, RuleField.Process, MatchType.Equals, "outlook", admin, priority: 200);
            R(RuleAction.AssignTopic, RuleField.Text, MatchType.Contains, "szkolenie", iniTrain, enabled: false, note: "Wyłączona po zakończeniu szkoleń");

            // ---- Signals ----
            var sRdpAcme = S(SignalSource.Rdp, "mstsc", "srv-app01.acme.example", "srv-app01.acme.example (pulpit zdalny)", PrivacyClass.Business,
                (AttrKeys.Host, "srv-app01.acme.example"));
            var sSshFw = S(SignalSource.Ssh, "putty", "admin@fw01.acme.example", "admin@fw01.acme.example", PrivacyClass.Business,
                (AttrKeys.Host, "fw01.acme.example"), (AttrKeys.User, "admin"));
            var sJira = S(SignalSource.BrowserTab, "chrome", "jira.acme.example|ACME-142", "ACME-142 Wymiana przełączników", PrivacyClass.Business,
                (AttrKeys.Domain, "jira.acme.example"), (AttrKeys.App, "chrome"));
            var sVpn = S(SignalSource.Vpn, "", "acme-vpn", "VPN acme-vpn", PrivacyClass.Business, (AttrKeys.Adapter, "acme-vpn"));
            var sShare = S(SignalSource.SmbShare, "", @"\\fs01.acme.example\projekty", @"\\fs01.acme.example\projekty", PrivacyClass.Business,
                (AttrKeys.Share, @"\\fs01.acme.example\projekty"));
            var sRdpGlx = S(SignalSource.Rdp, "mstsc", "eng-ws02.globex.example", "eng-ws02.globex.example (pulpit zdalny)", PrivacyClass.Business,
                (AttrKeys.Host, "eng-ws02.globex.example"));
            var sSshPlc = S(SignalSource.Ssh, "ssh", "pi@plc-test.globex.example", "pi@plc-test.globex.example", PrivacyClass.Business,
                (AttrKeys.Host, "plc-test.globex.example"), (AttrKeys.User, "pi"));
            var sKicad = S(SignalSource.Window, "kicad", "kicad|sterownik-plc", "KiCad – sterownik-plc.kicad_pro", PrivacyClass.Business,
                (AttrKeys.App, "kicad"));
            var sXlsGlx = S(SignalSource.OfficeDoc, "excel", @"D:\Klienci\globex\raporty\raport-2026-11.xlsx", "raport-2026-11.xlsx", PrivacyClass.Business,
                (AttrKeys.Path, @"D:\Klienci\globex\raporty\raport-2026-11.xlsx"), (AttrKeys.File, "raport-2026-11.xlsx"), (AttrKeys.Ext, "xlsx"));
            var sPortal = S(SignalSource.BrowserTab, "msedge", "portal.initech.example|zamowienia", "Zamówienia – portal initech", PrivacyClass.Business,
                (AttrKeys.Domain, "portal.initech.example"), (AttrKeys.App, "msedge"));
            var sXlsIni = S(SignalSource.OfficeDoc, "excel", @"D:\Klienci\initech\erp\migracja-dane.xlsx", "migracja-dane.xlsx", PrivacyClass.Business,
                (AttrKeys.Path, @"D:\Klienci\initech\erp\migracja-dane.xlsx"), (AttrKeys.File, "migracja-dane.xlsx"), (AttrKeys.Ext, "xlsx"));
            var sMail = S(SignalSource.Window, "outlook", "outlook|poczta", "Poczta – Outlook", PrivacyClass.Business, (AttrKeys.App, "outlook"));
            var sTerm = S(SignalSource.TerminalTab, "windowsterminal", "windowsterminal|PowerShell", "PowerShell", PrivacyClass.Business);
            var sNews = S(SignalSource.BrowserTab, "chrome", "news.example|", "Wiadomości – news.example", PrivacyClass.Unknown,
                (AttrKeys.Domain, "news.example"));
            var sNotes = S(SignalSource.Window, "notepad", "notepad|notatki.txt", "notatki.txt – Notatnik", PrivacyClass.Unknown);
            var sPriv = S(SignalSource.BrowserTab, "", SignalKey.PrivateKey, "(prywatne)", PrivacyClass.Private);
            var sPlayer = S(SignalSource.Window, "mediaplayer", "mediaplayer|", "Odtwarzacz", PrivacyClass.Ignored);

            // ---- Labels and the materialized assignments ----
            void L(long signal, long topic, string? note, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
                db.Labels.Add(new Label { Id = db.NextId(), SignalId = signal, TopicId = topic, Note = note, FromUtc = from, ToUtc = to, CreatedUtc = _created });

            L(sRdpAcme, acmeMig, "Serwer aplikacyjny przenoszony do nowej serwerowni");
            L(sKicad, glxPcb, "Projekt płytki sterownika");
            L(sXlsIni, iniData, null);
            A(sRdpAcme, Disposition.Topic, acmeMig, AssignmentMethod.Label);
            A(sKicad, Disposition.Topic, glxPcb, AssignmentMethod.Label);
            A(sXlsIni, Disposition.Topic, iniData, AssignmentMethod.Label);
            A(sSshFw, Disposition.Topic, acmeVpn, rule: rFw);
            A(sJira, Disposition.Topic, acmeSup, rule: rJira);
            A(sRdpGlx, Disposition.Topic, glxFw, rule: rGlx);
            A(sSshPlc, Disposition.Topic, glxFw, rule: rGlx);
            A(sXlsGlx, Disposition.Topic, glxRep, rule: rRep);
            A(sPortal, Disposition.Topic, iniErp, rule: rIni);
            A(sMail, Disposition.Topic, admin, rule: rMail);
            A(sPriv, Disposition.Private, method: AssignmentMethod.None);
            A(sPlayer, Disposition.Ignored, method: AssignmentMethod.None);
            foreach (var unassigned in new[] { sTerm, sNews, sNotes, sVpn, sShare })
            {
                A(unassigned, Disposition.Unassigned, method: AssignmentMethod.None);
            }

            // ---- Suggestions (shown by the integration pages) ----
            db.Suggestions.Add(new Suggestion
            {
                Id = db.NextId(),
                Kind = SuggestionKind.AssignSignal,
                SignalId = sTerm,
                TopicId = glxFw,
                Confidence = 0.62,
                Evidence = "Często otwarty razem z plc-test.globex.example",
                DedupKey = $"assign:{sTerm}:{glxFw}",
                CreatedUtc = now.AddHours(-3),
            });

            // ---- Day by day ----
            var today = Fmt.LocalDay(now, zone);
            var acmeSet = new[] { sRdpAcme, sSshFw, sJira, sTerm };
            var globexSet = new[] { sRdpGlx, sSshPlc, sKicad, sXlsGlx };
            var initechSet = new[] { sPortal, sXlsIni };
            var commonSet = new[] { sMail, sNews, sNotes, sPriv, sPlayer };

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

                var firstSeen = new Dictionary<long, DateTimeOffset>();
                var lastSeen = new Dictionary<long, DateTimeOffset>();
                foreach (var (start, rawEnd, state) in timeline)
                {
                    var end = rawEnd < now ? rawEnd : now;
                    if (end <= start)
                    {
                        continue;
                    }

                    db.SessionStates.Add(new SessionStateSpan(db.NextId(), state, start, end));
                    if (state != SessionState.Active)
                    {
                        continue;
                    }

                    for (var t = start; t < end;)
                    {
                        var length = TimeSpan.FromMinutes(_rnd.Next(4, 40));
                        var blockEnd = t + length < end ? t + length : end;
                        var signal = pool[_rnd.Next(pool.Length)];
                        db.Spans.Add(new Span(db.NextId(), signal, SpanKind.Focused, t, blockEnd));
                        if (!firstSeen.ContainsKey(signal))
                        {
                            firstSeen[signal] = t;
                        }

                        lastSeen[signal] = blockEnd;
                        t = blockEnd;
                    }
                }

                // Present spans: every focused signal from its first to its last focus; RDP sessions and the
                // acme VPN / share for the whole working day when acme work happened.
                var workEnd = dayEnd < now ? dayEnd : now;
                foreach (var (signal, first) in firstSeen)
                {
                    var source = db.Signals.Find(s => s.Id == signal)!.Source;
                    var presentStart = source == SignalSource.Rdp ? dayStart : first;
                    var presentEnd = source == SignalSource.Rdp ? workEnd : lastSeen[signal];
                    db.Spans.Add(new Span(db.NextId(), signal, SpanKind.Present, presentStart, presentEnd));
                }

                if (firstSeen.Keys.Any(acmeSet.Contains) && workEnd > dayStart)
                {
                    db.Spans.Add(new Span(db.NextId(), sVpn, SpanKind.Present, dayStart, workEnd));
                    db.Spans.Add(new Span(db.NextId(), sShare, SpanKind.Present, dayStart, workEnd));
                }

                // Manual entries.
                void M(long? topic, DateTimeOffset start, DateTimeOffset end, string? activity, string? note, ManualEntryOrigin origin)
                {
                    if (end <= now)
                    {
                        db.ManualEntries.Add(new ManualEntry
                        {
                            Id = db.NextId(),
                            TopicId = topic,
                            StartUtc = start,
                            EndUtc = end,
                            Activity = activity,
                            Note = note,
                            Origin = origin,
                        });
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
                    var from = Local(day, 13, 0);
                    var to = Local(day, 16, 0);
                    L(sTerm, iniData, "Skrypty importu danych", from, to);
                    A(sTerm, Disposition.Topic, iniData, AssignmentMethod.Label, from: from, to: to);
                }
            }

            // ---- Pins ----
            db.Pins.Add(new Pin { Id = db.NextId(), TopicId = acmeMig, StartUtc = now.AddMinutes(-40), Note = "Czekam na kopię zapasową" });
            var yesterday = today.AddDays(-1);
            db.Pins.Add(new Pin
            {
                Id = db.NextId(),
                TopicId = iniData,
                StartUtc = Local(yesterday, 13, 0),
                EndUtc = Local(yesterday, 14, 30),
                Note = "Import danych w toku",
            });

            db.Settings = db.Settings with { RoundingMinutes = 15 };
        }
    }
}
