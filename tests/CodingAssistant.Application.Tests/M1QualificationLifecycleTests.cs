using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class M1QualificationLifecycleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static M1QualificationBinding Binding() => new(
        HexId.New(), HexId.New(), new string('a', 64), new string('b', 64), new string('c', 64));

    [Fact]
    public async Task Start_is_checkpointed_once_and_recovery_never_replays()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);

        await Assert.ThrowsAsync<M1QualificationFaultException>(() =>
            lifecycle.StartAsync(binding, M1QualificationFaultPoint.AfterStartCheckpoint, Token));

        var blocked = await lifecycle.RecoverAsync(binding, Token);
        Assert.Equal(M1QualificationState.RecoveryBlocked, blocked.State);
        Assert.Equal(1, blocked.DispatchCount);
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.StartAsync(binding, cancellation: Token));
        Assert.Equal(blocked, await lifecycle.RecoverAsync(binding, Token));
    }

    [Fact]
    public async Task Evidence_is_hashed_and_terminal_commit_is_idempotent_after_crash_window()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);
        await lifecycle.StartAsync(binding, cancellation: Token);
        var evidence = "terminal evidence"u8.ToArray();

        await Assert.ThrowsAsync<M1QualificationFaultException>(() => lifecycle.CompleteAsync(binding, evidence,
            M1QualificationFaultPoint.AfterEvidenceWriteBeforeTerminalCommit, Token));

        var pending = await lifecycle.ReadAsync(binding, Token);
        Assert.Equal(M1QualificationState.Running, pending.State);
        Assert.Equal(Sha256Hex.Of(evidence).Value, pending.EvidenceSha256);
        Assert.False(pending.TerminalCommitted);

        var completed = await lifecycle.CompleteAsync(binding, evidence, cancellation: Token);
        Assert.Equal(M1QualificationState.Succeeded, completed.State);
        Assert.True(completed.TerminalCommitted);
        Assert.Equal(completed, await lifecycle.CompleteAsync(binding, evidence, cancellation: Token));
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.CompleteAsync(binding, "different"u8.ToArray(), cancellation: Token));
    }

    [Fact]
    public async Task Cancellation_fails_closed_when_cleanup_is_uncertain()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);
        await lifecycle.StartAsync(binding, cancellation: Token);

        await Assert.ThrowsAsync<M1QualificationFaultException>(() => lifecycle.CancelAsync(binding,
            M1QualificationFaultPoint.CleanupUncertain, Token));

        var blocked = await lifecycle.RecoverAsync(binding, Token);
        Assert.Equal(M1QualificationState.RecoveryBlocked, blocked.State);
        Assert.Equal(1, blocked.DispatchCount);
    }

    [Fact]
    public async Task Every_operation_rechecks_exact_binding()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);
        var stale = binding with { SourceHash = new string('d', 64) };

        await Assert.ThrowsAsync<DomainException>(() => lifecycle.ReadAsync(stale, Token));
        await Assert.ThrowsAsync<DomainException>(() => lifecycle.StartAsync(stale, cancellation: Token));
    }

    [Fact]
    public async Task Worker_adapter_dispatches_once_and_persists_evidence_before_success()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var calls = 0;
        var adapter = new M1QualificationWorkerAdapter(lifecycle, new FakeBoundary(() => calls++));
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);

        var result = await adapter.DispatchAsync(binding, new string('d', 64), new string('e', 64),
            new string('f', 64), new string('1', 64), "fixed qualification payload"u8.ToArray(), Token);

        Assert.Equal(1, calls);
        Assert.Equal(M1QualificationState.Succeeded, result.State);
        Assert.True(result.TerminalCommitted);
        Assert.NotNull(result.EvidenceSha256);
        Assert.Equal(result, await adapter.DispatchAsync(binding, new string('d', 64), new string('e', 64),
            new string('f', 64), new string('1', 64), "fixed qualification payload"u8.ToArray(), Token));
    }

    [Fact]
    public async Task Worker_adapter_rejects_cleanup_uncertainty()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var adapter = new M1QualificationWorkerAdapter(lifecycle, new FakeBoundary(() => { }, false));
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);

        await Assert.ThrowsAsync<DomainException>(() => adapter.DispatchAsync(binding, new string('d', 64),
            new string('e', 64), new string('f', 64), new string('1', 64), "payload"u8.ToArray(), Token));
        Assert.Equal(M1QualificationState.RecoveryBlocked, (await lifecycle.ReadAsync(binding, Token)).State);
    }

    [Fact]
    public async Task Worker_adapter_rechecks_exact_binding_before_admission()
    {
        var journal = new InMemoryM1QualificationJournal();
        var lifecycle = new M1QualificationLifecycle(journal);
        var calls = 0;
        var adapter = new M1QualificationWorkerAdapter(lifecycle, new FakeBoundary(() => calls++));
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);

        await Assert.ThrowsAsync<DomainException>(() => adapter.DispatchAsync(binding with
        {
            PlanHash = new string('9', 64)
        }, new string('d', 64), new string('e', 64), new string('f', 64), new string('1', 64),
            "payload"u8.ToArray(), Token));
        Assert.Equal(0, calls);
    }

    public static TheoryData<Exception> BoundaryFailures => new()
    {
        new DomainException(ErrorCode.EvaluationBinderResponseInvalid),
        new OperationCanceledException(),
        new IOException("worker pipe closed"),
    };

    [Theory]
    [MemberData(nameof(BoundaryFailures), DisableDiscoveryEnumeration = true)]
    public async Task Worker_adapter_blocks_the_run_for_recovery_when_the_boundary_fails(Exception failure)
    {
        var lifecycle = new M1QualificationLifecycle(new InMemoryM1QualificationJournal());
        var adapter = new M1QualificationWorkerAdapter(lifecycle, new FakeBoundary(() => throw failure));
        var binding = Binding();
        await lifecycle.InitializeAsync(binding, Token);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => adapter.DispatchAsync(binding, new string('d', 64),
            new string('e', 64), new string('f', 64), new string('1', 64), "payload"u8.ToArray(), Token));

        Assert.Same(failure, thrown);
        Assert.Equal(M1QualificationState.RecoveryBlocked, (await lifecycle.ReadAsync(binding, Token)).State);
    }

    private sealed class FakeBoundary(Action onDispatch, bool cleanupConfirmed = true) : IM1QualificationWorkerBoundary
    {
        public Task<M1QualificationWorkerResult> DispatchAsync(M1QualificationWorkerRequest request,
            CancellationToken cancellation)
        {
            onDispatch();
            return Task.FromResult(new M1QualificationWorkerResult("evidence"u8.ToArray(), cleanupConfirmed));
        }
    }
}
