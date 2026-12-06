using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class LiveInferenceSnapshotTests
{
    [Fact]
    public void Throttled_updates_flush_latest_even_when_provider_pauses_and_expire_after_terminal()
    {
        var clock = new Clock();
        var store = new LiveInferenceSnapshots(clock);
        var identity = Identity(ProjectId.New());
        using var round = store.Begin(identity)!;
        round.Progress(20, 1, 4);
        round.Progress(40, 2, 8);
        Assert.Equal(0, Assert.Single(store.Read(identity.ProjectId)).Offset);
        clock.Advance(100);
        var first = Assert.Single(store.Read(identity.ProjectId));
        Assert.Equal((2L, 1L, 40, 2, 8), (first.Offset, first.Coalesced, first.WireBytes, first.Frames, first.ContentCharacters));
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(first, Assert.Single(store.Read(identity.ProjectId)));
        }

        round.Progress(41, 2, 8);
        round.Progress(50, 3, 9);
        round.Progress(1, 0, 0); // A regressing observation never replaces current evidence.
        Assert.Equal(first, Assert.Single(store.Read(identity.ProjectId)));
        round.Finish(LiveRoundState.TransportReceived);
        var terminal = Assert.Single(store.Read(identity.ProjectId));
        Assert.Equal("TransportReceived", terminal.State);
        Assert.Equal(50, terminal.WireBytes);
        Assert.Equal(3, terminal.Frames);
        Assert.True(terminal.Offset > first.Offset);
        round.Progress(100, 4, 10);
        Assert.Equal(terminal, Assert.Single(store.Read(identity.ProjectId)));
        Assert.Empty(store.Read(ProjectId.New()));
        clock.Advance(29_999);
        Assert.Single(store.Read(identity.ProjectId));
        clock.Advance(1);
        Assert.Empty(store.Read(identity.ProjectId));
        Assert.DoesNotContain("answer", JsonSerializer.Serialize(terminal), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fixed_slots_do_not_queue_or_evict_active_rounds_and_stale_handle_cannot_mutate_replacement()
    {
        var clock = new Clock();
        var store = new LiveInferenceSnapshots(clock);
        var project = ProjectId.New();
        var identities = Enumerable.Range(0, 5).Select(_ => Identity(project)).ToArray();
        var rounds = identities.Take(4).Select(identity => store.Begin(identity)!).ToArray();
        try
        {
            Assert.Equal(4, store.Read(project).Count);
            Assert.Null(store.Begin(identities[4]));
            Assert.Null(store.Begin(identities[0] with { LeaseId = HexId.New(), Round = 2 }));
            rounds[0].Finish(LiveRoundState.Cancelled);
            using var replacement = store.Begin(identities[4])!;
            rounds[0].Progress(10, 1, 1);
            Assert.Equal(4, store.Read(project).Count);
            Assert.DoesNotContain(store.Read(project), item => item.LeaseId == identities[0].LeaseId);
            Assert.Equal(0, Assert.Single(store.Read(project), item => item.LeaseId == identities[4].LeaseId).WireBytes);
        }
        finally
        {
            foreach (var round in rounds)
            {
                round.Dispose();
            }
        }
    }

    private static LiveRoundIdentity Identity(ProjectId project) =>
        new(project, HexId.New(), HexId.New(), HexId.New(), "notes-page", 1, true);

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _timestamp;

        internal void Advance(long milliseconds) => _timestamp += milliseconds;
    }
}
