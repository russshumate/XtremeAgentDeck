using System.Collections.Immutable;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;

namespace XtremeAgentDeck.Core.Board;

/// <summary>What a slot dot's menu can do with the session holding the slot.</summary>
public enum SlotActionKind
{
    /// <summary>Opens the session's details in the Deck, beside the board.</summary>
    OpenInDeck,

    /// <summary>Opens the session in the agent tool it runs in (Claude Desktop for Claude Code), the way the card's open button does.</summary>
    OpenInAgent,
}

/// <summary>One item of a slot dot's menu.</summary>
/// <param name="Kind">What it does.</param>
/// <param name="SessionId">The session it acts on.</param>
/// <param name="Label">Its words in the menu: "Open in the Deck".</param>
/// <param name="Glyph">Its icon, a Segoe Fluent Icons glyph.</param>
/// <param name="Refusal">Why it can't be done for this session now; null when it can.</param>
public sealed record SlotAction(SlotActionKind Kind, string SessionId, string Label, string Glyph, string? Refusal = null)
{
    /// <summary>False when it can't be done now: the menu shows it greyed out, with the reason.</summary>
    public bool IsEnabled => Refusal is null;

    /// <summary>What the menu shows: the label, and the reason when it can't be done.</summary>
    public string Text => IsEnabled ? Label : $"{Label}: {Refusal}";

    /// <summary>What a screen reader says for it.</summary>
    public string Name => IsEnabled ? Label : $"{Label}, unavailable: {Refusal}";

    /// <summary>Its automation id, for UI checks: "SlotActionOpenInDeck".</summary>
    public string AutomationId => "SlotAction" + Kind;
}

/// <summary>
/// The actions a slot dot offers for the session holding it. The menu is built from <see cref="All"/>, so a new action
/// is one more entry there (and one more case where the board runs it).
/// </summary>
public static class SlotActions
{
    /// <summary>One menu entry: what it does, its words and icon, and why it can't be done for a session, if it can't.</summary>
    public sealed record Definition(SlotActionKind Kind, string Label, string Glyph, Func<SessionCard, ISessionOpener, string?> Refusal);

    /// <summary>Every action, in the menu's order.</summary>
    public static readonly ImmutableList<Definition> All =
    [
        new(SlotActionKind.OpenInDeck, "Open in the Deck", "\uE8A1", (_, _) => null),
        new(SlotActionKind.OpenInAgent, "Open in its agent", "\uE8A7", (card, opener) => opener.CannotOpen(card)),
    ];

    /// <summary>The menu of a dot: every action for the session holding it; none for a free dot.</summary>
    public static ImmutableList<SlotAction> For(SlotDot dot, ISessionOpener opener) =>
        dot.Card is { } card
            ? [.. All.Select(d => new SlotAction(d.Kind, card.Id, d.Label, d.Glyph, d.Refusal(card, opener)))]
            : [];
}
