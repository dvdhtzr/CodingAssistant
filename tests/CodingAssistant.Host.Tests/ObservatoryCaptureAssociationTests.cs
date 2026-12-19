using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryCaptureAssociationTests(TestHost host) : IClassFixture<TestHost>
{
    [Fact]
    public async Task Capture_association_requires_exact_project_round_lease_and_consultation()
    {
        var token = TestContext.Current.CancellationToken;
        var project = await host.SeedProjectAsync();
        var other = await host.SeedProjectAsync();
        var invocation = HexId.New();
        var lease = HexId.New();
        var source = Sha256Hex.Of("fixture").Value;
        var writer = host.Services.GetRequiredService<IActivityWriter>();
        var association = new CaptureAssociation(host.Services.GetRequiredService<IObservatoryHistoryReader>());
        var now = DateTimeOffset.UtcNow;
        async Task<ActivityEvent> AddAsync(string stage, string? linked = null, object? provider = null, object? decision = null)
        {
            var row = ActivityEvent.Create(project.Id, "ObservatoryInvocationObserved", now,
                new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "ObservatoryInvocation",
                    ReferenceId: invocation, SourceSha256: source, Model: "qwen2.5-coder:14b",
                    PayloadJson: JsonSerializer.Serialize(new
                    {
                        schemaVersion = 1,
                        stage,
                        round = 1,
                        attempt = 1,
                        leaseId = linked,
                        provider,
                        decision,
                    })));
            await writer.AppendAsync(row, token);
            return row;
        }

        var identity = new CaptureIdentity(project.Id, HexId.New(), invocation, 1, null, 1,
            RecordingLevel.Detailed, CaptureClassification.Response, now, now.AddDays(7), false, false, 16);
        var started = await AddAsync("RoundStarted");
        var admitted = await AddAsync("LeaseLinked", lease);
        Assert.Null(await association.ResolveAsync(identity, lease, token));
        var provider = new { outcome = "AnswerReturned", httpStatus = 200 };
        var observed = await AddAsync("ProviderObserved", lease, provider);
        var exact = await association.ResolveAsync(identity, lease, token);
        Assert.Equal(new CaptureRoundEvidence(lease, started.Sequence, admitted.Sequence, observed.Sequence, null), exact);
        Assert.Null(await association.ResolveAsync(identity with { ProjectId = other.Id }, lease, token));
        Assert.Null(await association.ResolveAsync(identity with { Round = 2 }, lease, token));
        Assert.Null(await association.ResolveAsync(identity with { InvocationId = HexId.New() }, lease, token));
        Assert.Null(await association.ResolveAsync(identity, HexId.New(), token));
        var atlas = identity with { Classification = CaptureClassification.AtlasResult, ConsultationOrdinal = 1 };
        Assert.Null(await association.ResolveAsync(atlas, lease, token));
        var consultation = await AddAsync("ConsultationAppended", decision: new
        {
            phase = "Atlas",
            outcome = "Completed",
            tool = "atlas.find_symbols",
            sourceRevision = source,
            consultationOrdinal = 1,
        });
        Assert.Equal(consultation.Sequence, (await association.ResolveAsync(atlas, lease, token))?.ConsultationSequence);
        Assert.Null(await association.ResolveAsync(atlas with { ConsultationOrdinal = 2 }, lease, token));
        await AddAsync("ProviderObserved", lease, provider);
        Assert.Null(await association.ResolveAsync(identity, lease, token));
        Assert.Null(await association.ResolveAsync(atlas, lease, token));
    }
}
