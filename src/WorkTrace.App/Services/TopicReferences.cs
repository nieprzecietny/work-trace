using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>
/// Which topics are referenced by a child topic, label, rule, pin, manual entry or suggestion
/// (the same conditions under which <see cref="ITopicStore.DeleteAsync"/> refuses). Used to disable "Usuń".
/// </summary>
public sealed class TopicReferences(
    ITopicStore topics,
    ILabelStore labels,
    IRuleStore rules,
    IPinStore pins,
    IManualEntryStore manual,
    ISuggestionStore suggestions)
{
    public async Task<IReadOnlySet<long>> GetReferencedAsync(CancellationToken ct = default)
    {
        var result = new HashSet<long>();
        void Add(long? id)
        {
            if (id is { } v)
            {
                result.Add(v);
            }
        }

        foreach (var t in await topics.GetAllAsync(ct))
        {
            Add(t.ParentId);
        }

        foreach (var l in await labels.GetAllAsync(ct))
        {
            Add(l.TopicId);
        }

        foreach (var r in await rules.GetAllAsync(ct))
        {
            Add(r.TopicId);
        }

        foreach (var p in await pins.GetAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, ct))
        {
            Add(p.TopicId);
        }

        foreach (var m in await manual.GetAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, ct))
        {
            Add(m.TopicId);
        }

        foreach (var status in Enum.GetValues<SuggestionStatus>())
        {
            foreach (var s in await suggestions.GetAsync(status, ct))
            {
                Add(s.TopicId);
            }
        }

        return result;
    }
}
