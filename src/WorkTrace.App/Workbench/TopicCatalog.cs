using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <summary>One entry of the topic picker.</summary>
public sealed record TopicOption(long Id, string Path, int Depth);

/// <summary>Topics for the picker: search over full paths and quick creation under a chosen parent.</summary>
public interface ITopicCatalog
{
    Task<TopicTree> GetTreeAsync(CancellationToken ct = default);

    /// <summary>Creates a topic (validated like the Tematy page) and raises <see cref="AppChange.Data"/>.</summary>
    /// <exception cref="InvalidOperationException">Polish message when the name or parent is invalid.</exception>
    Task<Topic> CreateAsync(string name, long? parentId, CancellationToken ct = default);
}

public sealed class TopicCatalog(ITopicStore topics, IAppControl control) : ITopicCatalog
{
    public async Task<TopicTree> GetTreeAsync(CancellationToken ct = default) => new(await topics.GetAllAsync(ct));

    public async Task<Topic> CreateAsync(string name, long? parentId, CancellationToken ct = default)
    {
        var tree = await GetTreeAsync(ct);
        if (parentId is { } p && tree.Find(p) is { Archived: true })
        {
            throw new InvalidOperationException("Nie można dodać tematu pod zarchiwizowanym tematem.");
        }

        var form = new TopicForm { Name = name ?? "", ParentId = parentId };
        if (form.Validate(tree) is { } error)
        {
            throw new InvalidOperationException(error);
        }

        var created = await topics.CreateAsync(form.ToTopic(null), ct);
        await control.NotifyChangedAsync(AppChange.Data, ct);
        return created;
    }

    /// <summary>
    /// Non-archived topics whose full path contains every word of <paramref name="query"/> (case-insensitive),
    /// depth-first; everything when the query is empty. <paramref name="keep"/> is included even when archived.
    /// </summary>
    public static IReadOnlyList<TopicOption> Search(TopicTree tree, string? query, long? keep = null, int max = int.MaxValue)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<TopicOption>();
        foreach (var (topic, depth) in tree.Flatten())
        {
            if (topic.Archived && topic.Id != keep)
            {
                continue;
            }

            // An archived ancestor hides its subtree too.
            if (tree.SelfAndAncestors(topic.Id).Skip(1).Any(a => tree.Find(a)!.Archived) && topic.Id != keep)
            {
                continue;
            }

            var path = tree.PathOf(topic.Id);
            if (words.All(w => path.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                || (topic.Code?.Contains(w, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            {
                result.Add(new TopicOption(topic.Id, path, depth));
                if (result.Count >= max)
                {
                    break;
                }
            }
        }

        return result;
    }
}
