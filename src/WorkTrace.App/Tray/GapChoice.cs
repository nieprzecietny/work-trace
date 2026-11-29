using System.Drawing;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tray;

/// <summary>
/// A topic offered in the gap prompt: its own name, the names above it as context ("acme › Modernizacja sieci"),
/// and its colour (its own, else the nearest ancestor's; null when none is set).
/// </summary>
internal sealed record GapChoice(long TopicId, string Name, string? Context, Color? Color)
{
    public const string ContextSeparator = " › ";

    public static GapChoice For(TopicTree tree, Topic topic)
    {
        // Nearest first; empty when the tree does not know the topic yet.
        var ancestors = tree.SelfAndAncestors(topic.Id).Skip(1).Select(id => tree.Find(id)).OfType<Topic>().ToList();

        Color? color = null;
        foreach (var candidate in ancestors.Prepend(topic))
        {
            if (PopupTheme.TryParseHex(candidate.Color, out var parsed))
            {
                color = parsed;
                break;
            }
        }

        var context = ancestors.Count == 0
            ? null
            : string.Join(ContextSeparator, ancestors.AsEnumerable().Reverse().Select(t => t.Name));
        return new GapChoice(topic.Id, topic.Name, context, color);
    }
}
