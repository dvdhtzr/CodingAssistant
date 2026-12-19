using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// Builds the M1.12 rootless fixed-fixture executable plan from owner-configured pinned values.
/// All six digests come from the owner's local infrastructure; nothing is fetched from the network.
/// Registered in place of <see cref="DisabledM1PreviewSource"/> only when
/// <see cref="M1LinuxAdapterOptions.IsComplete"/> returns true.
/// </summary>
public sealed class M1LinuxPreviewSource(M1LinuxAdapterOptions config) : IM1PreviewSource
{
    public Task<M1HostPreview> ReadAsync(M1RunView run, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        // Build the plan with exact snake_case field names matching the M1ExecutablePlan wire contract.
        // The anonymous object uses the same pattern as the test FixedPreview to produce identical field names.
        var plan = JsonSerializer.SerializeToElement(new
        {
            schema_version = 1,
            stage = "M1.12",
            assignment = "repair fixed C# compiler errors in disposable api/Program.cs",
            fixture = "02-build-repair",
            fixture_sha256 = config.FixtureSha256,
            manifest_sha256 = config.ManifestSha256,
            model = TaskAgentContract.QualifiedModel,
            model_digest = config.ModelDigest,
            image_id = config.ImageId,
            evaluator_image_id = config.EvaluatorImageId,
            source_sha256 = config.SourceSha256,
            writable_files = new[] { "api/Program.cs" },
            gateway_method = "codingassistant.coding.run",
            no_cloud = true,
            no_git_remote = true,
            control = new
            {
                task_id = run.TaskId,
                run_id = run.Id,
                plan_version = run.PlanVersion,
                plan_hash = run.PlanHash,
            },
        });

        var hash = Sha256Hex.Of(CanonicalJson.Canonicalize(plan)).Value;
        return Task.FromResult(new M1HostPreview(plan, hash));
    }
}
