using WorkTrace.Core.Model;

namespace WorkTrace.Core.Privacy;

/// <summary>
/// Starter privacy-gate rules seeded into the rule store on first run (Origin = Builtin) and editable afterwards.
/// MarkBusiness for well-known work and infrastructure processes; MarkPrivate for banking, personal mail,
/// social and similar domains and title keywords.
/// The signature is a frozen contract; the list itself is owned by the signals/privacy work package.
/// </summary>
public static class BuiltinRules
{
    public static IReadOnlyList<Rule> All { get; } = [];
}
