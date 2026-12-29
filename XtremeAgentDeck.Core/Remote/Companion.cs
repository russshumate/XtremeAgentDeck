using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// The companion's copy of the host's board, kept up to date from the host's updates. It knows the version it has,
/// so after a dropout it can ask for only what it missed.
/// </summary>
public sealed class BoardReplica
{
    private ImmutableDictionary<string, CardData> _cards = ImmutableDictionary.Create<string, CardData>(StringComparer.Ordinal);
    private ImmutableList<string> _order = [];

    /// <summary>The version of the board this copy holds; 0 before the first update.</summary>
    public long Version { get; private set; }

    /// <summary>True once the whole board has arrived at least once.</summary>
    public bool HasBoard { get; private set; }

    /// <summary>The sessions, in the host's order.</summary>
    public ImmutableList<SessionCard> Cards => _order.Select(id => _cards[id].ToCard()).ToImmutableList();

    /// <summary>
    /// Takes in an update. Returns false for a change that doesn't follow on from the version held (a gap): the copy
    /// is unchanged and the companion should ask for the board again.
    /// </summary>
    public bool Apply(BoardUpdate update)
    {
        switch (update)
        {
            case BoardSnapshot snapshot:
                _cards = snapshot.Cards.ToImmutableDictionary(c => c.Id, StringComparer.Ordinal);
                _order = [.. snapshot.Cards.Select(c => c.Id).Distinct(StringComparer.Ordinal)];
                Version = snapshot.Version;
                HasBoard = true;
                return true;

            case BoardDelta delta when HasBoard && delta.FromVersion == Version:
                var cards = _cards.RemoveRange(delta.Removed);
                var order = _order.RemoveAll(id => delta.Removed.Contains(id));
                foreach (var card in delta.Changed)
                {
                    if (!cards.ContainsKey(card.Id))
                    {
                        order = order.Add(card.Id);
                    }

                    cards = cards.SetItem(card.Id, card);
                }

                _cards = cards;
                _order = order;
                Version = delta.Version;
                return true;

            case BoardDelta delta when HasBoard && delta.Version <= Version:
                return true; // Already have it.

            default:
                return false;
        }
    }
}

/// <summary>
/// The sessions on the host, as a session source for the board: the companion's board reads the host through this
/// just as the host's own board would read the agent tools.
/// </summary>
public sealed class LinkedSessionSource(IHostLink link) : ISessionSource
{
    private readonly BoardReplica _replica = new();

    /// <summary>The approvals waiting on the host, as last heard.</summary>
    public ImmutableList<Approval> Approvals { get; private set; } = [];

    /// <summary>Raised when the host sends a new list of approvals.</summary>
    public event EventHandler<ImmutableList<Approval>>? ApprovalsChanged;

    /// <summary>How the host stands, as last heard.</summary>
    public HostStatus Status { get; private set; } = new(false, false);

    /// <summary>Raised when the host's status changes.</summary>
    public event EventHandler<HostStatus>? StatusChanged;

    /// <summary>The host's autopilot (triggers, limits, guardrails), as last heard; null from a host that has none.</summary>
    public Automation.AutopilotState? Autopilot { get; private set; }

    /// <summary>Raised when the host sends where its autopilot stands.</summary>
    public event EventHandler<Automation.AutopilotState>? AutopilotChanged;

    /// <summary>Raised with each new state of the board, for anything else that follows it (notifications).</summary>
    public event EventHandler<IReadOnlyList<SessionCard>>? BoardUpdated;

    /// <summary>Raised for each notice from the host.</summary>
    public event EventHandler<HostNotice>? Notice;

    public IHostLink Link => link;

    public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<SessionCard>>(_replica.Cards);

    public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var message in link.WatchAsync(_replica.Version, ct))
        {
            switch (message)
            {
                case BoardUpdate update:
                    if (_replica.Apply(update))
                    {
                        var cards = _replica.Cards;
                        BoardUpdated?.Invoke(this, cards);
                        yield return cards;
                    }

                    break;

                case ApprovalsUpdate approvals:
                    Approvals = approvals.Approvals;
                    ApprovalsChanged?.Invoke(this, approvals.Approvals);
                    break;

                case HostNotice notice:
                    Notice?.Invoke(this, notice);
                    break;

                case HostStatus status:
                    Status = status;
                    StatusChanged?.Invoke(this, status);
                    break;

                case AutopilotUpdate autopilot:
                    Autopilot = autopilot.State;
                    AutopilotChanged?.Invoke(this, autopilot.State);
                    break;
            }
        }
    }

    public async ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct) =>
        await link.GetDetailsAsync(card.Id, ct) ?? SessionDetails.FromCard(card);
}

/// <summary>Starts sessions by asking the host to, so a companion anywhere can start one on the desktop.</summary>
public sealed class LinkedSessionStarter(IHostLink link) : ISessionStarter
{
    public bool IsSupported => true;

    public async ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct)
    {
        var result = await link.SendAsync(new StartCommand(request.Repository, request.Task, request.Branch), ct);
        return new NewSessionResult(result.Succeeded, result.Message);
    }
}
