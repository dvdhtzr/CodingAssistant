using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class TaskBuildTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static (Project Project, ProjectDraftState Draft) Fixture(string model = TaskAgentContract.QualifiedModel,
        string[]? paths = null)
    {
        var project = Project.Create(HexId.New(), "Inventory", "Maintain café inventory", Now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, Now, model);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        return (project, TaskBuildScenario.Completed(planning, Now, paths ?? ["src/Z.cs", "src/Inventory.csproj"]));
    }

    [Fact]
    public void Wire_contract_keeps_v1_property_order_and_exact_utf8_digest()
    {
        var (project, draft) = Fixture();
        var preview = TaskAgentContract.Preview(project, draft);
        var spec = draft.Planning.Specification!;
        var expected = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "codingassistant-task-contract-v1",
            taskId = project.Id.Value,
            specificationVersion = spec.Version,
            approvedSpecificationSha256 = spec.Sha256,
            specificationSha256 = Sha256Hex.Of(spec.Content).Value,
            objective = project.Objective,
            specification = spec.Content,
            model = spec.Model,
            files = new[] { "src/Inventory.csproj", "src/Z.cs" },
        });

        Assert.Equal(expected, TaskAgentContract.Export(preview));
        Assert.Equal(Sha256Hex.Of(expected).Value, preview.ContractSha256);
        Assert.False(preview.ExecutionEnabled);
        Assert.Equal(Encoding.UTF8.GetString(expected), preview.Contract.GetRawText());
    }

    [Fact]
    public void Missing_unfinished_foreign_or_unqualified_drafts_are_refused()
    {
        var (project, draft) = Fixture();
        var (other, _) = Fixture();
        var (unqualified, wrongModel) = Fixture("qwen2.5-coder:14b");
        var spec = draft.Planning.Specification!;
        var running = ProjectDraftState.Admit(draft.Planning, spec.Version, spec.Sha256, null, Now);

        Assert.Equal(ErrorCode.SpecificationConflict, Assert.Throws<DomainException>(() => TaskAgentContract.Preview(project, null)).Error);
        Assert.Equal(ErrorCode.SpecificationConflict, Assert.Throws<DomainException>(() => TaskAgentContract.Preview(project, running)).Error);
        Assert.Equal(ErrorCode.SpecificationConflict, Assert.Throws<DomainException>(() => TaskAgentContract.Preview(other, draft)).Error);
        Assert.Equal(ErrorCode.ModelNotQualified, Assert.Throws<DomainException>(() => TaskAgentContract.Preview(unqualified, wrongModel)).Error);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("Program.cs")]
    [InlineData("App.CSPROJ")]
    public void Unsupported_scopes_can_be_previewed_but_not_prepared(string path)
    {
        var (project, draft) = Fixture(paths: [path]);
        var preview = TaskAgentContract.Preview(project, draft);

        Assert.Equal(ErrorCode.TaskProfileUnsupported,
            Assert.Throws<DomainException>(() => TaskBuild.Prepare(project.Id, HexId.New(), preview, Now)).Error);
    }

    [Fact]
    public void Tampered_hash_and_execution_enabled_preview_cannot_prepare_scope()
    {
        var (project, draft) = Fixture();
        var preview = TaskAgentContract.Preview(project, draft);

        Assert.Equal(ErrorCode.InvalidExecutionPlan, Assert.Throws<DomainException>(() =>
            TaskBuild.Prepare(project.Id, HexId.New(), preview with { ContractSha256 = new string('0', 64) }, Now)).Error);
        Assert.Equal(ErrorCode.InvalidExecutionPlan, Assert.Throws<DomainException>(() =>
            TaskBuild.Prepare(project.Id, HexId.New(), preview with { ExecutionEnabled = true }, Now)).Error);
    }

    [Fact]
    public void Scope_transitions_are_exact_and_cancellation_is_terminal()
    {
        var (project, draft) = Fixture();
        var preview = TaskAgentContract.Preview(project, draft);
        var build = TaskBuild.Prepare(project.Id, HexId.New(), preview, Now);
        var approval = "APPROVE " + preview.ContractSha256;

        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<DomainException>(build.RequireAcknowledged).Error);
        Assert.Equal(ErrorCode.ApprovalMismatch, Assert.Throws<DomainException>(() => build.Acknowledge("APPROVE wrong", Now)).Error);
        Assert.True(build.Acknowledge(approval, Now));
        Assert.False(build.Acknowledge(approval, Now));
        build.RequireAcknowledged();
        Assert.True(build.Cancel(Now));
        Assert.False(build.Cancel(Now));
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<DomainException>(() => build.Acknowledge(approval, Now)).Error);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<DomainException>(build.RequireAcknowledged).Error);
    }

    [Fact]
    public void Changed_manifest_cannot_authorize_existing_scope()
    {
        var (project, draft) = Fixture();
        var preview = TaskAgentContract.Preview(project, draft);
        var build = TaskBuild.Prepare(project.Id, HexId.New(), preview, Now);
        var changed = TaskBuildScenario.Completed(draft.Planning, Now.AddSeconds(1), "New.csproj", "New.cs");
        var current = TaskAgentContract.Preview(project, changed);

        Assert.Equal(ErrorCode.SpecificationConflict, Assert.Throws<DomainException>(() => build.RequireCurrent(current)).Error);
        build.RequireCurrent(preview);
    }
}
