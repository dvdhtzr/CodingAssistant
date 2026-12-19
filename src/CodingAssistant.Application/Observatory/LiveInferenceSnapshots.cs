using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Only host-generated identifiers, counts and closed states. No free-form content.</summary>
public enum LiveRoundState
{
    Receiving,
    TransportReceived,
    Rejected,
    Cancelled,
}

public sealed record LiveRoundIdentity(ProjectId ProjectId, string InvocationId, string LeaseId, string RunId,
    string WorkItemId, int Round, bool Streaming);

public sealed record LiveRoundSnapshot(string ProjectId, string InvocationId, string LeaseId, string RunId,
    string WorkItemId, int Round, bool Streaming, long Offset, long Coalesced, int WireBytes, int Frames,
    int ContentCharacters, long ElapsedMilliseconds, string State);

/// <summary>Fixed four slots for active and recent terminal rounds together. Never queues per reader.
/// A full set of active slots suppresses optional observation instead of delaying inference.</summary>
public sealed class LiveInferenceSnapshots(TimeProvider clock)
{
    private const int Capacity = 4;
    private readonly object _sync = new();
    private readonly Slot?[] _slots = new Slot?[Capacity];

    public Round? Begin(LiveRoundIdentity identity)
    {
        try
        {
            return BeginCore(identity);
        }
        catch (Exception)
        {
            // Optional live observation is never a condition of engineering authority.
            return null;
        }
    }

    private Round? BeginCore(LiveRoundIdentity identity)
    {
        if (!HexId.IsValid(identity.ProjectId.Value) || !HexId.IsValid(identity.InvocationId) ||
            !HexId.IsValid(identity.LeaseId) || !HexId.IsValid(identity.RunId) ||
            !ImplementationOutline.IsTaskId(identity.WorkItemId) || identity.Round is < 1 or > 5)
        {
            return null;
        }

        lock (_sync)
        {
            var now = clock.GetTimestamp();
            Prune(now);
            if (_slots.Any(s => s is not null && (s.Identity.LeaseId == identity.LeaseId ||
                s.Identity.InvocationId == identity.InvocationId && s.State == LiveRoundState.Receiving)))
            {
                return null;
            }

            var index = Array.FindIndex(_slots, slot => slot is null);
            if (index < 0)
            {
                index = Enumerable.Range(0, Capacity)
                    .Where(i => _slots[i]!.State != LiveRoundState.Receiving)
                    .OrderBy(i => _slots[i]!.LastPublished).DefaultIfEmpty(-1).First();
            }

            if (index < 0)
            {
                return null;
            }

            var slot = new Slot(identity, now);
            _slots[index] = slot;
            return new Round(this, slot);
        }
    }

    public IReadOnlyList<LiveRoundSnapshot> Read(ProjectId project)
    {
        lock (_sync)
        {
            var now = clock.GetTimestamp();
            Prune(now);
            var selected = _slots.OfType<Slot>().Where(s => s.Identity.ProjectId == project).ToArray();
            foreach (var slot in selected)
            {
                // Flush a pending latest value even if the provider pauses after one frame.
                if (slot.State == LiveRoundState.Receiving && slot.Offset > slot.Published.Offset &&
                    clock.GetElapsedTime(slot.LastPublished, now) >= TimeSpan.FromMilliseconds(100))
                {
                    Publish(slot, now);
                }
            }

            return [.. selected.Select(s => s.Published)];
        }
    }

    private void Prune(long now)
    {
        for (var i = 0; i < Capacity; i++)
        {
            if (_slots[i] is { State: not LiveRoundState.Receiving } slot &&
                clock.GetElapsedTime(slot.LastPublished, now) >= TimeSpan.FromSeconds(30))
            {
                _slots[i] = null;
            }
        }
    }

    private void Update(Slot slot, int bytes, int frames, int characters, LiveRoundState state)
    {
        lock (_sync)
        {
            if (!Array.Exists(_slots, s => ReferenceEquals(s, slot)) || slot.State != LiveRoundState.Receiving ||
                bytes < slot.Bytes || bytes > 2 * 1024 * 1024 || frames < slot.Frames || frames > 8192 ||
                characters < slot.Characters || characters > 130_000 || !Enum.IsDefined(state))
            {
                return;
            }

            slot.Offset++;
            slot.Bytes = bytes;
            slot.Frames = frames;
            slot.Characters = characters;
            var now = clock.GetTimestamp();
            slot.State = state;
            slot.LastUpdate = now;
            // A terminal replacement is not an active publication and must not be hidden by throttling.
            if (state == LiveRoundState.Receiving && clock.GetElapsedTime(slot.LastPublished, now) < TimeSpan.FromMilliseconds(100))
            {
                return;
            }

            Publish(slot, now);
        }
    }

    private void Publish(Slot slot, long now)
    {
        slot.Coalesced += Math.Max(0, slot.Offset - slot.Published.Offset - 1);
        slot.LastPublished = now;
        slot.Published = slot.Snapshot((long)clock.GetElapsedTime(slot.Start, slot.LastUpdate).TotalMilliseconds);
    }

    internal sealed class Slot(LiveRoundIdentity identity, long start)
    {
        internal LiveRoundIdentity Identity { get; } = identity;
        internal long Start { get; } = start;
        internal long LastPublished { get; set; } = start;
        internal long LastUpdate { get; set; } = start;
        internal long Offset { get; set; }
        internal long Coalesced { get; set; }
        internal int Bytes { get; set; }
        internal int Frames { get; set; }
        internal int Characters { get; set; }
        internal LiveRoundState State { get; set; }
        internal LiveRoundSnapshot Published { get; set; } = new(identity.ProjectId.Value, identity.InvocationId,
            identity.LeaseId, identity.RunId, identity.WorkItemId, identity.Round, identity.Streaming,
            0, 0, 0, 0, 0, 0, LiveRoundState.Receiving.ToString());

        internal LiveRoundSnapshot Snapshot(long elapsed) => new(Identity.ProjectId.Value, Identity.InvocationId,
            Identity.LeaseId, Identity.RunId, Identity.WorkItemId, Identity.Round, Identity.Streaming, Offset,
            Coalesced, Bytes, Frames, Characters, elapsed, State.ToString());
    }

    public sealed class Round : IDisposable
    {
        private readonly LiveInferenceSnapshots _owner;
        private readonly Slot _slot;

        internal Round(LiveInferenceSnapshots owner, Slot slot)
        {
            _owner = owner;
            _slot = slot;
        }

        public void Progress(int bytes, int frames, int characters)
        {
            try
            {
                _owner.Update(_slot, bytes, frames, characters, LiveRoundState.Receiving);
            }
            catch (Exception)
            {
                RemoveFailedSlot();
            }
        }

        public void Finish(LiveRoundState state)
        {
            if (state == LiveRoundState.Receiving)
            {
                return;
            }

            try
            {
                lock (_owner._sync)
                {
                    _owner.Update(_slot, _slot.Bytes, _slot.Frames, _slot.Characters, state);
                }
            }
            catch (Exception)
            {
                RemoveFailedSlot();
            }
        }

        private void RemoveFailedSlot()
        {
            lock (_owner._sync)
            {
                for (var i = 0; i < Capacity; i++)
                {
                    if (ReferenceEquals(_owner._slots[i], _slot))
                    {
                        _owner._slots[i] = null;
                    }
                }
            }
        }

        public void Dispose() => Finish(LiveRoundState.Rejected);
    }
}
