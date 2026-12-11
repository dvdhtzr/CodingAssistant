using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record VerifyIssueRequest(string? IssueId, string? OriginalRunId, string? ReferencesSha256,
    string? CandidateRunId, string? CandidateSourceSha256, string? CandidateLineageSha256);

public sealed record IssueVerificationBinding(VerifyIssueRequest Request, AgentRole Role, string Model, string ModelDigest,
    string OriginalSourceSha256, string OriginalLineageSha256, string PlanSha256, string Gate);

public sealed record IssueVerificationWork(IssueVerificationBinding Binding, EngineeringFinding Finding,
    IReadOnlyList<EngineeringSourceFile> Files);

public sealed record IssueVerificationReceipt(string Gate, string Verdict, string? LeaseId, string? ResponseSha256,
    string? RationaleSha256);

public sealed record IssueVerificationView(string Id, IssueVerificationBinding Binding, string State, bool Current,
    IssueVerificationReceipt? Receipt, string? ErrorCode)
{
    public bool Verified => false;
    public bool SourceWriteAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool IssueClosed => false;
}

public interface IIssueVerificationStore
{
    Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, VerifyIssueRequest request, AgentRole role, string model,
        string digest, CancellationToken cancellation);
    Task<IssueVerificationWork> RequireAsync(ProjectId project, JobId id, string? binding, CancellationToken cancellation);
    Task CompleteAsync(ProjectId project, JobId id, string? binding, AcceptedAgentReply? reply, CancellationToken cancellation);
    Task<IssueVerificationView> GetAsync(ProjectId project, JobId id, CancellationToken cancellation);
}

public sealed class IssueVerificationService(IIssueVerificationStore store, IRepairProposalStore issues, RoleModelService models,
    IModelCatalog catalog, JobRunner jobs)
{
    public async Task<IssueVerificationView> StartAsync(ProjectId project, VerifyIssueRequest request, CancellationToken cancellation)
    {
        _ = HexId.Require(request.OriginalRunId);
        _ = HexId.Require(request.CandidateRunId);
        _ = Sha256Hex.Parse(request.IssueId);
        _ = Sha256Hex.Parse(request.ReferencesSha256);
        _ = Sha256Hex.Parse(request.CandidateSourceSha256);
        _ = Sha256Hex.Parse(request.CandidateLineageSha256);
        var issue = (await issues.IssuesAsync(project, request.OriginalRunId, cancellation)).Issues
            .SingleOrDefault(e => e.Issue.Id == request.IssueId)?.Issue ?? throw new DomainException(ErrorCode.NotFound);
        var role = issue.Finding.Origin switch
        {
            "LeadSoftwareEngineer" => AgentRole.LeadSoftwareEngineer,
            "QaEngineer" => AgentRole.QaEngineer,
            _ => throw new DomainException(ErrorCode.InvalidState),
        };
        var model = await models.InstalledAsync(project, role, cancellation);
        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admission = await store.AdmitAsync(project, request, role, model, digest!, cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Id, CancellationToken.None);
        }

        return await store.GetAsync(project, admission.Id, cancellation);
    }

    public Task<IssueVerificationView> GetAsync(ProjectId project, string id, CancellationToken cancellation) =>
        store.GetAsync(project, JobId.Parse(id), cancellation);
}

public sealed class IssueVerificationHandler(IIssueVerificationStore store, IReceiptBoundAgentInvoker invoker,
    RoleModelService models, IModelCatalog catalog) : IJobHandler
{
    public const string JobKind = "review.issue-verification";
    public string Kind => JobKind;

    public static string Reference(JobId id, string binding) => "issue-verification:" + CanonicalJson.Hash(new
    {
        id = id.Value,
        binding,
    }).Value;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        var work = await store.RequireAsync(project, job.Id, job.BindingSha256, cancellation);
        var binding = work.Binding;
        async Task RequireCurrent(CancellationToken token)
        {
            _ = await store.RequireAsync(project, job.Id, job.BindingSha256, token);
            if (await models.InstalledAsync(project, binding.Role, token) != binding.Model ||
                await catalog.DigestAsync(binding.Model, token) != binding.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }
        }

        await RequireCurrent(cancellation);
        AcceptedAgentReply? reply = null;
        if (binding.Gate == RepairRecheckGate.Passed)
        {
            var evidence = JsonSerializer.Serialize(new
            {
                work.Finding,
                files = work.Files.Select(f => new { f.Path, f.Sha256, f.Content }),
                verification = "GENERATED_NOT_TESTED",
            });
            if (evidence.Length > 160000)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            var call = new AgentCall(project, binding.Role,
                binding.Role == AgentRole.QaEngineer ? AgentPurpose.QaEngineer : AgentPurpose.LeadSoftwareEngineer,
                binding.Model, Reference(job.Id, job.BindingSha256!), binding.Request.CandidateSourceSha256,
                LineageRecheckExecutor.Policy, [new AgentMessage(AgentSpeaker.User, evidence)])
            {
                ObservationOperation = AgentObservationOperation.IssueVerification,
            };
            reply = await invoker.InvokeBoundAsync(call, binding.ModelDigest, cancellation, RequireCurrent);
        }

        await RequireCurrent(cancellation);
        await store.CompleteAsync(project, job.Id, job.BindingSha256, reply, cancellation);
        return JobOutcome.Success;
    }
}
