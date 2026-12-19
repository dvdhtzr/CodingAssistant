namespace CodingAssistant.Domain.Primitives;

/// <summary>
/// An explicit, closed set of allowed state transitions for one aggregate.
/// Anything not declared is illegal and reported as <see cref="ErrorCode.InvalidState"/>.
/// </summary>
public sealed class StateMachine<TState>
    where TState : struct, Enum
{
    private readonly HashSet<(TState From, TState To)> _allowed;

    public StateMachine(IEnumerable<(TState From, TState To)> transitions)
    {
        _allowed = [.. transitions];
        Terminal = Enum.GetValues<TState>()
            .Where(state => !_allowed.Any(t => t.From.Equals(state)))
            .ToHashSet();
    }

    /// <summary>States with no outgoing transition.</summary>
    public IReadOnlySet<TState> Terminal { get; }

    public bool CanMove(TState from, TState to) => _allowed.Contains((from, to));

    /// <summary>Returns <paramref name="to"/> if the transition is allowed; otherwise throws.</summary>
    public TState Move(TState from, TState to) =>
        CanMove(from, to) ? to : throw new DomainException(ErrorCode.InvalidState);
}
