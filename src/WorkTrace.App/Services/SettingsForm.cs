using WorkTrace.App.Tray;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Mutable edit model of <see cref="TrackerSettings"/> for the Ustawienia page.</summary>
public sealed class SettingsForm
{
    /// <summary>Collector names known to the UI (contract: <c>ICollector.Name</c>).</summary>
    public static readonly IReadOnlyList<(string Name, string Label)> KnownCollectors =
    [
        ("windows", "Okna"),
        ("browser", "Karty przeglądarki"),
        ("terminal", "Karty terminala"),
        ("office", "Dokumenty Office"),
        ("explorer", "Foldery Eksploratora"),
        ("process", "Procesy (RDP, SSH)"),
        ("network", "Sieć (VPN, udziały)"),
    ];

    private TrackerSettings _original = new();

    // Allocation
    public int ForegroundWeightPercent { get; set; }
    public int DecayMinutes { get; set; }
    public int MinTouchSeconds { get; set; }
    public int IdleThresholdSeconds { get; set; }
    public int MinGapMinutes { get; set; }
    public bool PrivateForegroundReleasesShare { get; set; }
    public AllocationMode DefaultMode { get; set; }
    public int RoundingMinutes { get; set; }

    // Manual timer and pins
    public int ManualTimerMaxHours { get; set; }
    public int ManualTimerReminderMinutes { get; set; }
    public int PinMaxMinutes { get; set; }
    public string ManualTimerHotkey { get; set; } = "";
    public string Activities { get; set; } = "";

    // Classification and learning
    public int ModelAutoThresholdPercent { get; set; }
    public int ModelSuggestThresholdPercent { get; set; }
    public int ModelMinExamplesPerTopic { get; set; }
    public int RuleMiningMinSupport { get; set; }
    public int RuleMiningMinPurityPercent { get; set; }

    // Privacy and retention
    public int UnknownRetentionDays { get; set; }
    public bool PrivateMode { get; set; }

    // Capture
    public int TickSeconds { get; set; }
    public int MaxSnapshotGapSeconds { get; set; }
    public HashSet<string> DisabledCollectors { get; set; } = [];

    // System
    public bool Autostart { get; set; }
    public int DashboardPort { get; set; }

    public static SettingsForm From(TrackerSettings s) => new()
    {
        _original = s,
        ForegroundWeightPercent = (int)Math.Round(s.ForegroundWeight * 100),
        DecayMinutes = s.DecayMinutes,
        MinTouchSeconds = s.MinTouchSeconds,
        IdleThresholdSeconds = s.IdleThresholdSeconds,
        MinGapMinutes = s.MinGapMinutes,
        PrivateForegroundReleasesShare = s.PrivateForegroundReleasesShare,
        DefaultMode = s.DefaultMode,
        RoundingMinutes = s.RoundingMinutes,
        ManualTimerMaxHours = s.ManualTimerMaxHours,
        ManualTimerReminderMinutes = s.ManualTimerReminderMinutes,
        PinMaxMinutes = s.PinMaxMinutes,
        ManualTimerHotkey = s.ManualTimerHotkey,
        Activities = string.Join(", ", s.Activities),
        ModelAutoThresholdPercent = (int)Math.Round(s.ModelAutoThreshold * 100),
        ModelSuggestThresholdPercent = (int)Math.Round(s.ModelSuggestThreshold * 100),
        ModelMinExamplesPerTopic = s.ModelMinExamplesPerTopic,
        RuleMiningMinSupport = s.RuleMiningMinSupport,
        RuleMiningMinPurityPercent = (int)Math.Round(s.RuleMiningMinPurity * 100),
        UnknownRetentionDays = s.UnknownRetentionDays,
        PrivateMode = s.PrivateMode,
        TickSeconds = s.TickSeconds,
        MaxSnapshotGapSeconds = s.MaxSnapshotGapSeconds,
        DisabledCollectors = [.. s.DisabledCollectors],
        Autostart = s.Autostart,
        DashboardPort = s.DashboardPort,
    };

    public bool IsCollectorEnabled(string name) => !DisabledCollectors.Contains(name);

    public void SetCollectorEnabled(string name, bool enabled)
    {
        if (enabled)
        {
            DisabledCollectors.Remove(name);
        }
        else
        {
            DisabledCollectors.Add(name);
        }
    }

    /// <summary>Polish error messages; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        void Range(int value, int min, int max, string label)
        {
            if (value < min || value > max)
            {
                errors.Add($"{label}: dozwolony zakres {min}–{max}.");
            }
        }

        Range(ForegroundWeightPercent, 0, 100, "Waga pierwszego planu");
        Range(DecayMinutes, 1, 1440, "Zanik wątku w tle");
        Range(MinTouchSeconds, 0, 600, "Minimalne dotknięcie");
        Range(IdleThresholdSeconds, 30, 3600, "Próg bezczynności");
        Range(MinGapMinutes, 1, 240, "Minimalna luka");
        Range(RoundingMinutes, 0, 240, "Zaokrąglenie");
        Range(ManualTimerMaxHours, 1, 24, "Maksymalny czas stopera");
        Range(ManualTimerReminderMinutes, 0, 240, "Przypomnienie o stoperze");
        Range(PinMaxMinutes, 0, 24 * 60, "Wygaśnięcie przypięcia");
        Range(ModelAutoThresholdPercent, 1, 100, "Próg automatycznego przypisania");
        Range(ModelSuggestThresholdPercent, 1, 100, "Próg sugestii");
        Range(ModelMinExamplesPerTopic, 1, 1000, "Minimum przykładów na temat");
        Range(RuleMiningMinSupport, 1, 1000, "Minimalne wsparcie reguły");
        Range(RuleMiningMinPurityPercent, 50, 100, "Minimalna czystość reguły");
        Range(UnknownRetentionDays, 1, 365, "Przechowywanie nieznanych");
        Range(TickSeconds, 1, 60, "Takt rejestrowania");
        Range(MaxSnapshotGapSeconds, 5, 3600, "Maksymalna przerwa między odczytami");
        Range(DashboardPort, 0, 65535, "Port panelu");

        if (ModelSuggestThresholdPercent > ModelAutoThresholdPercent)
        {
            errors.Add("Próg sugestii nie może być wyższy niż próg automatycznego przypisania.");
        }

        if (MaxSnapshotGapSeconds <= TickSeconds)
        {
            errors.Add("Maksymalna przerwa między odczytami musi być dłuższa niż takt rejestrowania.");
        }

        if (!Hotkey.TryParse(ManualTimerHotkey, out _))
        {
            errors.Add("Skrót stopera: podaj np. Ctrl+Alt+T (co najmniej jeden modyfikator i jeden klawisz).");
        }

        if (DashboardPort is > 0 and < 1024)
        {
            errors.Add("Port panelu: użyj 0 (wybór automatyczny) albo wartości od 1024.");
        }

        return errors;
    }

    public IReadOnlyList<string> ActivityList() =>
        [.. Activities.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)];

    public TrackerSettings ToSettings()
    {
        Hotkey.TryParse(ManualTimerHotkey, out var hotkey);
        return _original with
        {
            ForegroundWeight = ForegroundWeightPercent / 100.0,
            DecayMinutes = DecayMinutes,
            MinTouchSeconds = MinTouchSeconds,
            IdleThresholdSeconds = IdleThresholdSeconds,
            MinGapMinutes = MinGapMinutes,
            PrivateForegroundReleasesShare = PrivateForegroundReleasesShare,
            DefaultMode = DefaultMode,
            RoundingMinutes = RoundingMinutes,
            ManualTimerMaxHours = ManualTimerMaxHours,
            ManualTimerReminderMinutes = ManualTimerReminderMinutes,
            PinMaxMinutes = PinMaxMinutes,
            ManualTimerHotkey = hotkey?.ToString() ?? ManualTimerHotkey.Trim(),
            Activities = ActivityList(),
            ModelAutoThreshold = ModelAutoThresholdPercent / 100.0,
            ModelSuggestThreshold = ModelSuggestThresholdPercent / 100.0,
            ModelMinExamplesPerTopic = ModelMinExamplesPerTopic,
            RuleMiningMinSupport = RuleMiningMinSupport,
            RuleMiningMinPurity = RuleMiningMinPurityPercent / 100.0,
            UnknownRetentionDays = UnknownRetentionDays,
            PrivateMode = PrivateMode,
            TickSeconds = TickSeconds,
            MaxSnapshotGapSeconds = MaxSnapshotGapSeconds,
            DisabledCollectors = [.. DisabledCollectors.Order(StringComparer.Ordinal)],
            Autostart = Autostart,
            DashboardPort = DashboardPort,
        };
    }
}
