using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class M1IntentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProjectId Project = new(new string('a', 32));

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    private static M1ControlPlan Approved()
    {
        var plan = M1ControlPlan.Draft(Project, 0, null, "Repair the fixed fixture", Now);
        plan.Approve(1, "APPROVE " + plan.PlanHash, Now);
        return plan;
    }

    private static M1RunIntent Intent(M1ControlPlan plan) =>
        M1RunIntent.Create(Project, plan.Version, plan.PlanHash, HexId.New(), plan, Now);

    private static JsonObject Fixture(M1RunIntent intent) => new()
    {
        ["schema_version"] = 1,
        ["stage"] = "M1.12",
        ["assignment"] = "repair fixed C# compiler errors in disposable api/Program.cs",
        ["fixture"] = "02-build-repair",
        ["fixture_sha256"] = new string('a', 64),
        ["manifest_sha256"] = new string('b', 64),
        ["model"] = "qwen3.5:4b",
        ["model_digest"] = new string('c', 64),
        ["image_id"] = new string('d', 64),
        ["evaluator_image_id"] = new string('e', 64),
        ["source_sha256"] = new string('f', 64),
        ["writable_files"] = new JsonArray(JsonValue.Create("api/Program.cs")),
        ["gateway_method"] = "codingassistant.coding.run",
        ["no_cloud"] = true,
        ["no_git_remote"] = true,
        ["control"] = new JsonObject
        {
            ["task_id"] = intent.ProjectId.Value,
            ["run_id"] = intent.Id,
            ["plan_version"] = intent.PlanVersion,
            ["plan_hash"] = intent.PlanHash,
        },
    };

    private static (JsonElement Plan, string Hash) Wire(JsonObject node)
    {
        var json = JsonSerializer.SerializeToElement(node);
        return (json, Sha256Hex.Of(CanonicalJson.Canonicalize(json)).Value);
    }

    [Fact]
    public void Planning_approval_is_exact_and_never_executable()
    {
        var plan = M1ControlPlan.Draft(Project, 0, null, "Repair the fixed fixture", Now);
        var expected = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = "codingassistant-control-plan-v1",
            TaskId = Project.Value,
            Version = 1,
            Summary = "Repair the fixed fixture",
            Model = "qwen3.5:4b",
            Scope = "planning-only-no-execution",
            ExecutionEnabled = false,
        });

        Assert.Equal(Sha256Hex.Of(expected).Value, plan.PlanHash);
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => plan.Approve(1, "APPROVE wrong", Now)));
        Assert.Equal(ErrorCode.StaleVersion, ErrorOf(() => plan.Approve(2, "APPROVE " + plan.PlanHash, Now)));
        Assert.True(plan.Approve(1, "APPROVE " + plan.PlanHash, Now));
        Assert.False(plan.Approve(1, "APPROVE " + plan.PlanHash, Now));
        Assert.False(plan.ExecutionEnabled);
    }

    [Fact]
    public void Intent_requires_current_approved_plan_with_exact_project_version_and_hash()
    {
        var pending = M1ControlPlan.Draft(Project, 0, null, "Repair", Now);
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => Intent(pending)));
        var plan = Approved();
        Assert.Equal(ErrorCode.StaleVersion, ErrorOf(() =>
            M1RunIntent.Create(Project, 2, plan.PlanHash, HexId.New(), plan, Now)));
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() =>
            M1RunIntent.Create(Project, 1, new string('0', 64), HexId.New(), plan, Now)));
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() =>
            M1RunIntent.Create(ProjectId.New(), 1, plan.PlanHash, HexId.New(), plan, Now)));
        var intent = Intent(plan);
        Assert.Equal(M1RunState.AwaitingExecutionAuthorization, intent.State);
        Assert.False(intent.ExecutionEnabled);
        Assert.Equal(ErrorCode.NotFound, ErrorOf(() => intent.Authorize(plan, "APPROVE " + plan.PlanHash, Now)));
        Assert.Equal(ErrorCode.NotFound, ErrorOf(() => intent.Start(plan, null, null)));
    }

    [Fact]
    public void Idempotent_intent_request_cannot_be_rebound_to_another_project_or_version()
    {
        var plan = Approved();
        var intent = Intent(plan);
        Assert.True(intent.Matches(Project, 1, plan.PlanHash, intent.RequestId));
        Assert.False(intent.Matches(ProjectId.New(), 1, plan.PlanHash, intent.RequestId));
        Assert.False(intent.Matches(Project, 2, plan.PlanHash, intent.RequestId));
        Assert.False(intent.Matches(Project, 1, new string('0', 64), intent.RequestId));
        Assert.False(intent.Matches(Project, 1, plan.PlanHash, HexId.New()));
    }

    [Fact]
    public void Preview_and_authorization_bind_distinct_hash_and_start_remains_closed()
    {
        var plan = Approved();
        var intent = Intent(plan);
        var wire = Wire(Fixture(intent));
        Assert.True(intent.Prepare(plan, wire.Plan, wire.Hash, Now));
        Assert.False(intent.Prepare(plan, wire.Plan, wire.Hash, Now));
        Assert.NotEqual(plan.PlanHash, wire.Hash);
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => intent.Authorize(plan, "APPROVE " + plan.PlanHash, Now)));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => intent.Start(plan, wire.Plan, wire.Hash)));
        Assert.True(intent.Authorize(plan, "APPROVE " + wire.Hash, Now));
        Assert.False(intent.Authorize(plan, "APPROVE " + wire.Hash, Now));
        Assert.Equal(ErrorCode.ExecutionUnavailable, ErrorOf(() => intent.Start(plan, wire.Plan, wire.Hash)));
        Assert.Equal(M1RunState.Authorized, intent.State);
        Assert.False(intent.ExecutionEnabled);
    }

    [Fact]
    public void Changed_host_fingerprint_invalidates_approved_preview_even_with_recomputed_hash()
    {
        var plan = Approved();
        var intent = Intent(plan);
        var fixture = Fixture(intent);
        var original = Wire(fixture);
        intent.Prepare(plan, original.Plan, original.Hash, Now);
        intent.Authorize(plan, "APPROVE " + original.Hash, Now);
        fixture["model_digest"] = new string('9', 64);
        var changed = Wire(fixture);

        Assert.Equal(ErrorCode.ExecutionPlanConflict, ErrorOf(() => intent.Prepare(plan, changed.Plan, changed.Hash, Now)));
        Assert.Equal(ErrorCode.ExecutionPlanConflict, ErrorOf(() => intent.Start(plan, changed.Plan, changed.Hash)));
        Assert.Equal(M1RunState.Authorized, intent.State);
    }

    [Fact]
    public void Supersession_revokes_existing_executable_approval()
    {
        var plan = Approved();
        var intent = Intent(plan);
        var wire = Wire(Fixture(intent));
        intent.Prepare(plan, wire.Plan, wire.Hash, Now);
        intent.Authorize(plan, "APPROVE " + wire.Hash, Now);
        var replacement = M1ControlPlan.Draft(Project, 1, plan, "Revised intent", Now);
        replacement.Approve(2, "APPROVE " + replacement.PlanHash, Now);

        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => intent.Authorize(replacement, "APPROVE " + wire.Hash, Now)));
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => intent.Start(replacement, wire.Plan, wire.Hash)));
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => intent.Start(plan, wire.Plan, wire.Hash)));
    }

    [Fact]
    public void Cancelled_authorization_cannot_be_reused()
    {
        var plan = Approved();
        var intent = Intent(plan);
        var wire = Wire(Fixture(intent));
        intent.Prepare(plan, wire.Plan, wire.Hash, Now);
        intent.Authorize(plan, "APPROVE " + wire.Hash, Now);

        Assert.True(intent.Cancel(Now));
        Assert.False(intent.Cancel(Now));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => intent.Authorize(plan, "APPROVE " + wire.Hash, Now)));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => intent.Prepare(plan, wire.Plan, wire.Hash, Now)));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => intent.Start(plan, wire.Plan, wire.Hash)));
    }

    [Theory]
    [InlineData("writable_files", "api/Other.cs")]
    [InlineData("model", "other:model")]
    [InlineData("model_digest", "latest")]
    [InlineData("image_id", "latest")]
    [InlineData("evaluator_image_id", "bad")]
    [InlineData("gateway_method", "other.method")]
    [InlineData("assignment", "Different assignment")]
    [InlineData("fixture", "other-fixture")]
    [InlineData("stage", "M1.13")]
    [InlineData("source_sha256", "bad")]
    public void Rehashed_scope_escalation_is_rejected(string field, string value)
    {
        var plan = Approved();
        var intent = Intent(plan);
        var node = Fixture(intent);
        node[field] = field == "writable_files" ? new JsonArray(JsonValue.Create(value)) : JsonValue.Create(value);
        var wire = Wire(node);

        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, wire.Plan, wire.Hash, Now)));
        Assert.Equal(M1RunState.AwaitingExecutionAuthorization, intent.State);
    }

    [Theory]
    [InlineData("task_id")]
    [InlineData("run_id")]
    [InlineData("plan_version")]
    [InlineData("plan_hash")]
    public void A_rehashed_foreign_control_binding_is_rejected(string field)
    {
        var plan = Approved();
        var intent = Intent(plan);
        var node = Fixture(intent);
        node["control"]![field] = field == "plan_version" ? JsonValue.Create(2) : JsonValue.Create(new string('0', field == "plan_hash" ? 64 : 32));
        var wire = Wire(node);

        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, wire.Plan, wire.Hash, Now)));
    }

    [Theory]
    [InlineData("no_cloud")]
    [InlineData("no_git_remote")]
    public void A_rehashed_removed_restriction_is_rejected(string field)
    {
        var plan = Approved();
        var intent = Intent(plan);
        var node = Fixture(intent);
        node[field] = false;
        var wire = Wire(node);

        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, wire.Plan, wire.Hash, Now)));
    }

    [Fact]
    public void Unknown_fields_bad_hash_and_duplicate_fields_cannot_prepare_scope()
    {
        var plan = Approved();
        var intent = Intent(plan);
        var node = Fixture(intent);
        var good = Wire(node);
        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, good.Plan, new string('0', 64), Now)));
        node["extra"] = true;
        var extra = Wire(node);
        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, extra.Plan, extra.Hash, Now)));
        node.Remove("extra");
        node["control"]!["extra"] = true;
        var nested = Wire(node);
        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, nested.Plan, nested.Hash, Now)));
        using var duplicate = JsonDocument.Parse(good.Plan.GetRawText().Insert(1, "\"stage\":\"M1.12\","));
        Assert.Equal(ErrorCode.InvalidExecutionPlan, ErrorOf(() => intent.Prepare(plan, duplicate.RootElement, good.Hash, Now)));
        Assert.Equal(M1RunState.AwaitingExecutionAuthorization, intent.State);
    }

    [Theory]
    [InlineData(M1RunState.Starting)]
    [InlineData(M1RunState.Running)]
    [InlineData(M1RunState.Cancelling)]
    public void Recovery_requires_reconciliation_and_never_reauthorizes_consumed_state(M1RunState active)
    {
        Assert.True(M1RunIntent.Transitions.CanMove(active, M1RunState.RecoveryBlocked));
        Assert.False(M1RunIntent.Transitions.CanMove(active, M1RunState.Authorized));
        Assert.False(M1RunIntent.Transitions.CanMove(M1RunState.RecoveryBlocked, M1RunState.Starting));
        Assert.True(M1RunIntent.Transitions.CanMove(M1RunState.RecoveryBlocked, M1RunState.Interrupted));
        Assert.False(M1RunIntent.Transitions.CanMove(M1RunState.Interrupted, M1RunState.Authorized));
        Assert.False(M1RunIntent.Transitions.CanMove(M1RunState.Cancelled, M1RunState.Starting));

        var intent = Intent(Approved());
        Assert.False(intent.MarkRecoveryBlocked(Now));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            M1RunEvent.Create(intent, 2, "ExecutionRecoveryBlocked", Now)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            M1RunEvent.Create(intent, 2, "UnrecognizedEvent", Now)));
    }
}
