using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Application.Tests;

public sealed class InferenceSchedulerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Second_request_waits_until_the_slot_is_released()
    {
        var scheduler = new InferenceScheduler(new InferenceSchedulerOptions { Capacity = 1 });
        var queued = 0;
        var first = await scheduler.AcquireAsync(Token);

        var second = scheduler.AcquireAsync(Token, () =>
        {
            queued++;
            return Task.CompletedTask;
        });
        await Task.Delay(50, Token);
        Assert.False(second.IsCompleted);
        Assert.Equal(new InferenceCapacity(1, 1, 1, 32), scheduler.Snapshot());

        first.Dispose();
        (await second.WaitAsync(TestLimits.Stuck, Token)).Dispose();

        Assert.Equal(1, queued);
        Assert.Equal(new InferenceCapacity(1, 0, 0, 32), scheduler.Snapshot());
    }

    [Fact]
    public async Task Full_queue_is_rejected()
    {
        var scheduler = new InferenceScheduler(new InferenceSchedulerOptions { Capacity = 1, MaxWaiting = 1 });
        using var held = await scheduler.AcquireAsync(Token);
        var waiting = scheduler.AcquireAsync(Token);

        var error = await Assert.ThrowsAsync<DomainException>(() => scheduler.AcquireAsync(Token));

        Assert.Equal(ErrorCode.InferenceQueueFull, error.Error);
        held.Dispose();
        (await waiting).Dispose();
    }

    [Fact]
    public async Task Waiting_too_long_times_out_and_leaves_the_queue()
    {
        var scheduler = new InferenceScheduler(new InferenceSchedulerOptions
        {
            Capacity = 1,
            WaitTimeout = TimeSpan.FromMilliseconds(50),
        });
        using var held = await scheduler.AcquireAsync(Token);

        var error = await Assert.ThrowsAsync<DomainException>(() => scheduler.AcquireAsync(Token));

        Assert.Equal(ErrorCode.InferenceQueueTimeout, error.Error);
        Assert.Equal(0, scheduler.Snapshot().Waiting);
    }

    [Fact]
    public async Task Cancelled_waiter_leaves_the_queue()
    {
        var scheduler = new InferenceScheduler(new InferenceSchedulerOptions { Capacity = 1 });
        using var held = await scheduler.AcquireAsync(Token);
        using var cancel = new CancellationTokenSource();

        var waiting = scheduler.AcquireAsync(cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(0, scheduler.Snapshot().Waiting);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Capacity_outside_one_to_four_is_refused(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new InferenceScheduler(new InferenceSchedulerOptions { Capacity = capacity }));
}

public sealed class InferenceGateTests
{
    private const string Model = "qwen2.5-coder:14b";

    private readonly InferenceScheduler _scheduler = new(new InferenceSchedulerOptions { Capacity = 1 });
    private readonly FakeLeaseStore _leases = new();
    private readonly FakeActivityWriter _writer = new();
    private readonly RecordingNotifier _notifier = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private InferenceGate Gate() =>
        new(_scheduler, _leases, _writer, _notifier, TimeProvider.System, NullLogger<InferenceGate>.Instance);

    private static InferenceRequest Request(string model = Model) =>
        new(ProjectId.New(), AgentRole.SoftwareEngineer, "run-1", null, model);

    [Fact]
    public async Task Completed_request_records_started_then_accepted()
    {
        await using (var session = await Gate().BeginAsync(Request(), Token))
        {
            await session.CompleteAsync();
            Assert.Equal(InferenceLeaseState.ResponseAccepted, _leases.States[session.Lease.Id]);
        }

        Assert.Equal(["OllamaRequestStarted", "OllamaResponseAccepted"], _leases.Activity.Select(a => a.Kind));
        Assert.All(_leases.Activity, a => Assert.Equal(Domain.Activity.ActivityActor.SoftwareEngineer, a.Actor));
        Assert.Equal(0, _scheduler.Snapshot().Active);
    }

    [Fact]
    public async Task Knowledge_receipt_preserves_the_original_source_and_reference()
    {
        var source = Sha256Hex.Of("original source").Value;
        var context = Sha256Hex.Of("auxiliary knowledge context").Value;
        var model = Sha256Hex.Of("model").Value;
        var response = Sha256Hex.Of("response").Value;
        var request = Request() with { SourceSha256 = source };
        await using var session = await Gate().BeginAsync(request, Token);
        var receipt = new KnowledgeInferenceReceipt(request.Role, request.ReferenceId, source, context, model);
        var observation = new ResponseObservation(model, model, response);
        await session.CompleteKnowledgeAsync(receipt, observation);
        Assert.Equal(source, session.Lease.SourceSha256);
        Assert.Equal(request.ReferenceId, session.Lease.ReferenceId);
        Assert.Equal(response, session.Lease.ResponseSha256);
        Assert.Equal(model, session.Lease.ModelDigest);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, _leases.States[session.Lease.Id]);
        var accepted = Assert.Single(_leases.Activity, a => a.Kind == "OllamaResponseAccepted");
        Assert.Equal(source, accepted.SourceSha256);
        Assert.Equal(receipt.Payload(), accepted.PayloadJson);
        Assert.DoesNotContain("auxiliary knowledge context", accepted.PayloadJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("reference")]
    [InlineData("role")]
    [InlineData("model")]
    [InlineData("response")]
    [InlineData("context")]
    public async Task Knowledge_receipt_mismatch_does_not_accept_the_lease(string mismatch)
    {
        var source = Sha256Hex.Of("source").Value;
        var digest = Sha256Hex.Of("model").Value;
        var other = Sha256Hex.Of("other").Value;
        var request = Request() with { SourceSha256 = source };
        var receipt = new KnowledgeInferenceReceipt(request.Role, request.ReferenceId, source, other, digest);
        var observation = new ResponseObservation(digest, digest, Sha256Hex.Of("response").Value);
        receipt = mismatch switch
        {
            "source" => receipt with { SourceSha256 = other },
            "reference" => receipt with { ReferenceId = "other" },
            "role" => receipt with { Role = AgentRole.QaEngineer },
            "model" => receipt with { ModelDigest = other },
            "context" => receipt with { ContextSha256 = "invalid" },
            _ => receipt,
        };
        if (mismatch == "response")
        {
            observation = observation with { ResponseSha256 = "invalid" };
        }

        await using (var session = await Gate().BeginAsync(request, Token))
        {
            await Assert.ThrowsAsync<DomainException>(() => session.CompleteKnowledgeAsync(receipt, observation));
            Assert.Equal(InferenceLeaseState.Active, _leases.States[session.Lease.Id]);
        }

        Assert.DoesNotContain(_leases.Activity, a => a.Kind == "OllamaResponseAccepted");
        Assert.Equal("OllamaRequestStopped", _leases.Activity.Last().Kind);
    }

    [Fact]
    public async Task Disposing_without_completing_records_stopped()
    {
        string leaseId;
        await using (var session = await Gate().BeginAsync(Request(), Token))
        {
            leaseId = session.Lease.Id;
        }

        Assert.Equal(InferenceLeaseState.Stopped, _leases.States[leaseId]);
        Assert.Equal("OllamaRequestStopped", _leases.Activity.Last().Kind);
    }

    [Fact]
    public async Task Cancelled_request_records_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        string leaseId;
        await using (var session = await Gate().BeginAsync(Request(), cancel.Token))
        {
            leaseId = session.Lease.Id;
            await cancel.CancelAsync();
        }

        Assert.Equal(InferenceLeaseState.Cancelled, _leases.States[leaseId]);
    }

    [Fact]
    public async Task Waiting_for_capacity_records_a_queued_event()
    {
        var gate = Gate();
        var first = await gate.BeginAsync(Request(), Token);

        var second = gate.BeginAsync(Request(), Token);
        await Task.Delay(50, Token);
        await first.DisposeAsync();
        await (await second.WaitAsync(TestLimits.Stuck, Token)).DisposeAsync();

        Assert.Equal("OllamaRequestQueued", Assert.Single(_writer.Activity).Kind);
    }

    [Fact]
    public async Task Completing_an_interrupted_lease_fails_instead_of_pretending()
    {
        await using var session = await Gate().BeginAsync(Request(), Token);
        _leases.Interrupt(session.Lease.Id);

        var error = await Assert.ThrowsAsync<DomainException>(() => session.CompleteAsync());

        Assert.Equal(ErrorCode.InferenceLeaseInterrupted, error.Error);
    }

    [Fact]
    public async Task Invalid_model_is_rejected_before_taking_capacity()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => Gate().BeginAsync(Request("qwen3:cloud"), Token));

        Assert.Equal(ErrorCode.InvalidModel, error.Error);
        Assert.Equal(0, _scheduler.Snapshot().Active);
    }
}
