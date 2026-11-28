using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Read-only view of the topic forest: paths, depth-first order, descendants.</summary>
public sealed class TopicTree
{
    public const string PathSeparator = " / ";

    private readonly Dictionary<long, Topic> _byId;
    private readonly Dictionary<long, List<Topic>> _children = [];
    private readonly List<Topic> _roots = [];

    public TopicTree(IEnumerable<Topic> topics)
    {
        _byId = topics.ToDictionary(t => t.Id);
        foreach (var topic in _byId.Values.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Id))
        {
            if (topic.ParentId is { } parent && _byId.ContainsKey(parent) && parent != topic.Id)
            {
                if (!_children.TryGetValue(parent, out var list))
                {
                    _children[parent] = list = [];
                }

                list.Add(topic);
            }
            else
            {
                _roots.Add(topic);
            }
        }
    }

    public IReadOnlyCollection<Topic> All => _byId.Values;

    public Topic? Find(long? id) => id is { } v && _byId.TryGetValue(v, out var t) ? t : null;

    public IReadOnlyList<Topic> ChildrenOf(long id) => _children.TryGetValue(id, out var list) ? list : [];

    public bool HasChildren(long id) => _children.ContainsKey(id);

    /// <summary>"acme / Modernizacja sieci / Konfiguracja VPN"; "?" for an unknown id.</summary>
    public string PathOf(long? id)
    {
        if (Find(id) is not { } topic)
        {
            return "?";
        }

        var parts = new List<string>();
        var seen = new HashSet<long>();
        for (var t = topic; t is not null && seen.Add(t.Id); t = Find(t.ParentId))
        {
            parts.Add(t.Name);
        }

        parts.Reverse();
        return string.Join(PathSeparator, parts);
    }

    public int DepthOf(long id)
    {
        var depth = 0;
        var seen = new HashSet<long>();
        for (var t = Find(id); t?.ParentId is { } parent && seen.Add(t.Id) && Find(parent) is { } p; t = p)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>Depth-first, alphabetical within one parent.</summary>
    public IReadOnlyList<(Topic Topic, int Depth)> Flatten(Func<Topic, bool>? include = null)
    {
        var result = new List<(Topic, int)>();
        var seen = new HashSet<long>();
        void Visit(Topic t, int depth)
        {
            if (!seen.Add(t.Id) || (include is not null && !include(t)))
            {
                return;
            }

            result.Add((t, depth));
            foreach (var child in ChildrenOf(t.Id))
            {
                Visit(child, depth + 1);
            }
        }

        foreach (var root in _roots)
        {
            Visit(root, 0);
        }

        return result;
    }

    /// <summary>The topic and every topic below it.</summary>
    public IReadOnlySet<long> SubtreeOf(long id)
    {
        var result = new HashSet<long>();
        var stack = new Stack<long>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!result.Add(current))
            {
                continue;
            }

            foreach (var child in ChildrenOf(current))
            {
                stack.Push(child.Id);
            }
        }

        return result;
    }

    /// <summary>The topic and its ancestors, nearest first.</summary>
    public IEnumerable<long> SelfAndAncestors(long id)
    {
        var seen = new HashSet<long>();
        for (var t = Find(id); t is not null && seen.Add(t.Id); t = Find(t.ParentId))
        {
            yield return t.Id;
        }
    }
}
