using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

public sealed class InMemoryTopicStore(InMemoryDatabase db, IClock clock) : ITopicStore
{
    public Task<IReadOnlyList<Topic>> GetAllAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Topic>>([.. db.Topics]);
        }
    }

    public Task<Topic?> FindAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult(db.Topics.Find(t => t.Id == id));
        }
    }

    public Task<Topic> CreateAsync(Topic topic, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (topic.ParentId is { } parent && !db.Topics.Exists(t => t.Id == parent))
            {
                throw new InvalidOperationException("Nadrzędny temat nie istnieje.");
            }

            var created = topic with { Id = db.NextId(), CreatedUtc = topic.CreatedUtc == default ? clock.UtcNow : topic.CreatedUtc };
            db.Topics.Add(created);
            return Task.FromResult(created);
        }
    }

    public Task UpdateAsync(Topic topic, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var index = db.Topics.FindIndex(t => t.Id == topic.Id);
            if (index < 0)
            {
                throw new InvalidOperationException("Temat nie istnieje.");
            }

            for (var p = topic.ParentId; p is { } pid; p = db.Topics.Find(t => t.Id == pid)?.ParentId)
            {
                if (pid == topic.Id)
                {
                    throw new InvalidOperationException("Temat nie może być swoim własnym przodkiem.");
                }
            }

            db.Topics[index] = topic with { CreatedUtc = db.Topics[index].CreatedUtc };
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (IsReferenced(db, id))
            {
                throw new InvalidOperationException("Temat jest używany; można go tylko zarchiwizować.");
            }

            db.Topics.RemoveAll(t => t.Id == id);
            db.Assignments.RemoveAll(a => a.TopicId == id);
            return Task.CompletedTask;
        }
    }

    /// <summary>The references that block deletion (caller holds the lock).</summary>
    internal static bool IsReferenced(InMemoryDatabase db, long id) =>
        db.Topics.Exists(t => t.ParentId == id)
        || db.Labels.Exists(l => l.TopicId == id)
        || db.Rules.Exists(r => r.TopicId == id)
        || db.Pins.Exists(p => p.TopicId == id)
        || db.ManualEntries.Exists(m => m.TopicId == id)
        || db.Suggestions.Exists(s => s.TopicId == id);
}

public sealed class InMemoryRuleStore(InMemoryDatabase db, IClock clock) : IRuleStore
{
    public Task<IReadOnlyList<Rule>> GetAllAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Rule>>([.. db.Rules.OrderBy(r => r.Priority).ThenBy(r => r.Id)]);
        }
    }

    public Task<Rule> CreateAsync(Rule rule, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var created = rule with { Id = db.NextId(), CreatedUtc = rule.CreatedUtc == default ? clock.UtcNow : rule.CreatedUtc };
            db.Rules.Add(created);
            return Task.FromResult(created);
        }
    }

    public Task UpdateAsync(Rule rule, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var index = db.Rules.FindIndex(r => r.Id == rule.Id);
            if (index < 0)
            {
                throw new InvalidOperationException("Reguła nie istnieje.");
            }

            db.Rules[index] = rule with { CreatedUtc = db.Rules[index].CreatedUtc };
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            db.Rules.RemoveAll(r => r.Id == id);
            return Task.CompletedTask;
        }
    }
}

public sealed class InMemoryLabelStore(InMemoryDatabase db, IClock clock) : ILabelStore
{
    public Task<IReadOnlyList<Label>> GetAllAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Label>>([.. db.Labels]);
        }
    }

    public Task<IReadOnlyList<Label>> GetForSignalAsync(long signalId, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Label>>([.. db.Labels.Where(l => l.SignalId == signalId)]);
        }
    }

    public Task<Label> CreateAsync(Label label, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (!label.IsScoped)
            {
                db.Labels.RemoveAll(l => l.SignalId == label.SignalId && !l.IsScoped);
            }

            var created = label with { Id = db.NextId(), CreatedUtc = label.CreatedUtc == default ? clock.UtcNow : label.CreatedUtc };
            db.Labels.Add(created);
            return Task.FromResult(created);
        }
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            db.Labels.RemoveAll(l => l.Id == id);
            return Task.CompletedTask;
        }
    }
}

public sealed class InMemoryAssignmentStore(InMemoryDatabase db) : IAssignmentStore
{
    public Task<IReadOnlyList<Assignment>> GetAllAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Assignment>>([.. db.Assignments]);
        }
    }

    public Task ReplaceAllAsync(IReadOnlyList<Assignment> assignments, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            db.Assignments.Clear();
            db.Assignments.AddRange(assignments);
            return Task.CompletedTask;
        }
    }
}

public sealed class InMemorySuggestionStore(InMemoryDatabase db, IClock clock) : ISuggestionStore
{
    public Task<IReadOnlyList<Suggestion>> GetAsync(SuggestionStatus status, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Suggestion>>([.. db.Suggestions.Where(s => s.Status == status)]);
        }
    }

    public Task<Suggestion?> FindAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult(db.Suggestions.Find(s => s.Id == id));
        }
    }

    public Task<bool> AddIfNewAsync(Suggestion suggestion, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (db.Suggestions.Exists(s => s.DedupKey == suggestion.DedupKey))
            {
                return Task.FromResult(false);
            }

            db.Suggestions.Add(suggestion with
            {
                Id = db.NextId(),
                CreatedUtc = suggestion.CreatedUtc == default ? clock.UtcNow : suggestion.CreatedUtc,
            });
            return Task.FromResult(true);
        }
    }

    public Task SetStatusAsync(long id, SuggestionStatus status, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var index = db.Suggestions.FindIndex(s => s.Id == id);
            if (index >= 0)
            {
                db.Suggestions[index] = db.Suggestions[index] with { Status = status };
            }

            return Task.CompletedTask;
        }
    }
}

public sealed class InMemoryPinStore(InMemoryDatabase db) : IPinStore
{
    public Task<IReadOnlyList<Pin>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Pin>>(
                [.. db.Pins.Where(p => p.StartUtc < toUtc && (p.EndUtc is null || p.EndUtc > fromUtc)).OrderBy(p => p.StartUtc)]);
        }
    }

    public Task<IReadOnlyList<Pin>> GetActiveAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Pin>>([.. db.Pins.Where(p => p.EndUtc is null).OrderBy(p => p.StartUtc)]);
        }
    }

    public Task<Pin> StartAsync(long topicId, string? note, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (db.Pins.Find(p => p.TopicId == topicId && p.EndUtc is null) is { } active)
            {
                return Task.FromResult(active);
            }

            var pin = new Pin { Id = db.NextId(), TopicId = topicId, StartUtc = atUtc, Note = note };
            db.Pins.Add(pin);
            return Task.FromResult(pin);
        }
    }

    public Task StopAsync(long id, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var index = db.Pins.FindIndex(p => p.Id == id);
            if (index >= 0 && db.Pins[index].EndUtc is null)
            {
                var pin = db.Pins[index];
                db.Pins[index] = pin with { EndUtc = atUtc < pin.StartUtc ? pin.StartUtc : atUtc };
            }

            return Task.CompletedTask;
        }
    }
}

public sealed class InMemoryManualEntryStore(InMemoryDatabase db) : IManualEntryStore
{
    public Task<IReadOnlyList<ManualEntry>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<ManualEntry>>(
                [.. db.ManualEntries.Where(m => m.StartUtc < toUtc && (m.EndUtc is null || m.EndUtc > fromUtc)).OrderBy(m => m.StartUtc)]);
        }
    }

    public Task<ManualEntry?> GetRunningAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult(db.ManualEntries.Find(m => m.EndUtc is null));
        }
    }

    public Task<ManualEntry> CreateAsync(ManualEntry entry, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            Validate(entry);
            if (entry.EndUtc is null && db.ManualEntries.Exists(m => m.EndUtc is null))
            {
                throw new InvalidOperationException("Stoper już działa.");
            }

            var created = entry with { Id = db.NextId() };
            db.ManualEntries.Add(created);
            return Task.FromResult(created);
        }
    }

    public Task UpdateAsync(ManualEntry entry, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            Validate(entry);
            var index = db.ManualEntries.FindIndex(m => m.Id == entry.Id);
            if (index < 0)
            {
                throw new InvalidOperationException("Wpis nie istnieje.");
            }

            if (entry.EndUtc is null && db.ManualEntries.Exists(m => m.EndUtc is null && m.Id != entry.Id))
            {
                throw new InvalidOperationException("Stoper już działa.");
            }

            db.ManualEntries[index] = entry;
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            db.ManualEntries.RemoveAll(m => m.Id == id);
            return Task.CompletedTask;
        }
    }

    private static void Validate(ManualEntry entry)
    {
        if (entry.EndUtc is { } end && end < entry.StartUtc)
        {
            throw new ArgumentException("Koniec wpisu jest przed jego początkiem.");
        }
    }
}

public sealed class InMemorySettingsStore(InMemoryDatabase db) : ISettingsStore
{
    public Task<TrackerSettings> GetAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult(db.Settings);
        }
    }

    public Task SaveAsync(TrackerSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (db.Sync)
        {
            db.Settings = settings;
            return Task.CompletedTask;
        }
    }
}
