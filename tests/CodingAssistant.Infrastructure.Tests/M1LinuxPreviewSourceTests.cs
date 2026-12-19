using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class M1LinuxPreviewSourceTests
{
    private static readonly ProjectId Project = new(new string('a', 32));

    private static M1LinuxAdapterOptions FullOptions() => new()
    {
        ImageId = new string('1', 64),
        EvaluatorImageId = new string('2', 64),
        FixtureSha256 = new string('3', 64),
        ManifestSha256 = new string('4', 64),
        ModelDigest = new string('5', 64),
        SourceSha256 = new string('6', 64),
    };

    private static (M1RunIntent Intent, M1RunView View) CreateIntentAndView()
    {
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var plan = M1ControlPlan.Draft(Project, 0, null, "Repair fixture", now);
        plan.Approve(1, "APPROVE " + plan.PlanHash, now);
        var intent = M1RunIntent.Create(Project, plan.Version, plan.PlanHash, HexId.New(), plan, now);
        var view = new M1RunView(intent.Id, Project.Value, intent.PlanVersion, intent.PlanHash,
            intent.State.ToString(), true, false, now, now, 1);
        return (intent, view);
    }

    [Fact]
    public async Task Configured_source_builds_plan_that_passes_exact_wire_contract_validation()
    {
        var opts = FullOptions();
        var source = new M1LinuxPreviewSource(opts);
        var (intent, view) = CreateIntentAndView();

        var preview = await source.ReadAsync(view, CancellationToken.None);

        Assert.NotEqual(view.PlanHash, preview.Hash);
        M1ExecutablePlan.Validate(intent, preview.Plan, preview.Hash);
        Assert.Equal(opts.ImageId, preview.Plan.GetProperty("image_id").GetString());
        Assert.Equal(opts.EvaluatorImageId, preview.Plan.GetProperty("evaluator_image_id").GetString());
        Assert.Equal(opts.FixtureSha256, preview.Plan.GetProperty("fixture_sha256").GetString());
        Assert.Equal(opts.ManifestSha256, preview.Plan.GetProperty("manifest_sha256").GetString());
        Assert.Equal(opts.ModelDigest, preview.Plan.GetProperty("model_digest").GetString());
        Assert.Equal(opts.SourceSha256, preview.Plan.GetProperty("source_sha256").GetString());
        Assert.Equal(view.Id, preview.Plan.GetProperty("control").GetProperty("run_id").GetString());
        Assert.Equal(view.TaskId, preview.Plan.GetProperty("control").GetProperty("task_id").GetString());
    }

    [Fact]
    public void Incomplete_options_do_not_pass_IsComplete()
    {
        Assert.False(new M1LinuxAdapterOptions().IsComplete());
        Assert.False(new M1LinuxAdapterOptions { ImageId = new string('1', 64) }.IsComplete());
        Assert.False(new M1LinuxAdapterOptions
        {
            ImageId = new string('1', 64),
            EvaluatorImageId = new string('Z', 64), // uppercase — invalid hex
            FixtureSha256 = new string('3', 64),
            ManifestSha256 = new string('4', 64),
            ModelDigest = new string('5', 64),
            SourceSha256 = new string('6', 64),
        }.IsComplete());
    }

    [Fact]
    public void Complete_options_pass_IsComplete()
    {
        Assert.True(FullOptions().IsComplete());
    }
}
