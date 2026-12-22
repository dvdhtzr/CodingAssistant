using System.Text.Json;
using CodingAssistant.Application.Capabilities;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>All transitions and metadata-only events are atomic. No transaction spans a provider or MCP request.</summary>
internal sealed class EfMcpFixtureGrantStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
    : IMcpFixtureGrantStore
{
    private const int MaximumGrantsPerProject = 64;

    public async Task<McpCapabilityGrant> ApproveAsync(McpFixtureGrant grant, string? confirmation,
        CancellationToken cancellation)
    {
        var row = McpCapabilityGrant.Approve(grant, confirmation, clock.GetUtcNow());
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == grant.ProjectId, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        var existing = await context.McpCapabilityGrants.SingleOrDefaultAsync(g =>
            g.ProjectId == grant.ProjectId && g.GrantId == grant.GrantId, cancellation);
        if (existing is not null)
        {
            existing.RequireApproval(row.ApprovalSha256);
            if (existing.State != McpGrantState.Approved)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return existing;
        }

        if (await context.McpCapabilityGrants.CountAsync(g => g.ProjectId == grant.ProjectId, cancellation) >=
            MaximumGrantsPerProject)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        context.McpCapabilityGrants.Add(row);
        Append(context, row, "McpFixtureGrantApproved", ActivityActor.HumanOwner);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return row;
    }

    public async Task<IReadOnlyList<McpCapabilityGrant>> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        _ = ProjectId.Parse(projectId.Value);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        if (!await context.Projects.AnyAsync(p => p.Id == projectId, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        return await context.McpCapabilityGrants.AsNoTracking().Where(g => g.ProjectId == projectId)
            .OrderByDescending(g => g.ApprovedUtc).ThenBy(g => g.GrantId).ToListAsync(cancellation);
    }

    public async Task<McpCapabilityGrant> ReadAsync(ProjectId projectId, string grantId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await FindAsync(context, projectId, grantId, cancellation);
    }

    public async Task RevokeAsync(ProjectId projectId, string grantId, string approvalSha256, string? confirmation,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await FindAsync(context, projectId, grantId, cancellation);
        row.RequireApproval(approvalSha256);
        row.Revoke(confirmation, clock.GetUtcNow());
        Append(context, row, "McpFixtureGrantRevoked", ActivityActor.HumanOwner);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task<McpCapabilityGrant> BeginAsync(McpFixtureInvocation invocation, string? confirmation,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await FindAsync(context, invocation.ProjectId, invocation.GrantId, cancellation);
        row.Begin(invocation, confirmation);
        Append(context, row, "McpFixtureInvocationAdmitted", ActivityActor.HumanOwner);
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
        return row;
    }

    public async Task<McpCapabilityGrant> RequirePhaseAsync(McpFixtureInvocation invocation, McpGrantState phase,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await CurrentAsync(context, invocation, phase, cancellation);
    }

    public async Task AdmitDispatchAsync(McpFixtureInvocation invocation, string leaseId, string selectionText,
        CancellationToken cancellation)
    {
        var selection = McpFixtureSelection.Parse(selectionText);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await CurrentAsync(context, invocation, McpGrantState.Selecting, cancellation);
        await RequireReceiptAsync(context, row, leaseId, invocation.SelectionReference, invocation.Digest(),
            selection.ResponseSha256, cancellation);
        row.AdmitDispatch(invocation, leaseId, selection);
        Append(context, row, "McpFixtureDispatchAdmitted");
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task RecordResultAsync(McpFixtureInvocation invocation, string argumentSha256, string resultSha256,
        CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await CurrentAsync(context, invocation, McpGrantState.Dispatched, cancellation);
        row.RecordResult(invocation, argumentSha256, resultSha256);
        Append(context, row, "McpFixtureResultRecorded");
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task CompleteAsync(McpFixtureInvocation invocation, string resultSha256, string leaseId,
        string responseSha256, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await CurrentAsync(context, invocation, McpGrantState.Returned, cancellation);
        await RequireReceiptAsync(context, row, leaseId, invocation.ContinuationReference,
            invocation.ContinuationDigest(resultSha256), responseSha256, cancellation);
        row.Complete(invocation, resultSha256, leaseId, responseSha256, clock.GetUtcNow());
        Append(context, row, "McpFixtureInvocationCompleted");
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task StopAsync(McpFixtureInvocation invocation, CancellationToken cancellation)
    {
        var digest = invocation.Digest();
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await context.McpCapabilityGrants.SingleOrDefaultAsync(g => g.ProjectId == invocation.ProjectId &&
            g.GrantId == invocation.GrantId && g.ApprovalSha256 == invocation.ApprovalSha256 &&
            g.InvocationId == invocation.InvocationId && g.InvocationSha256 == digest, cancellation);
        if (row is null || row.State is not (McpGrantState.Selecting or McpGrantState.Dispatched or McpGrantState.Returned))
        {
            return;
        }

        row.Stop(false, clock.GetUtcNow());
        Append(context, row, "McpFixtureInvocationStopped");
        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task RecoverAsync(CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var active = await context.McpCapabilityGrants.Where(g => g.State == McpGrantState.Selecting ||
            g.State == McpGrantState.Dispatched || g.State == McpGrantState.Returned).ToListAsync(cancellation);
        foreach (var row in active)
        {
            row.Stop(true, clock.GetUtcNow());
            Append(context, row, "McpFixtureInvocationInterrupted");
        }

        await SaveAsync(context, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static async Task<McpCapabilityGrant> FindAsync(AppDbContext context, ProjectId projectId, string grantId,
        CancellationToken cancellation)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = HexId.Require(grantId);
        return await context.McpCapabilityGrants.SingleOrDefaultAsync(g => g.ProjectId == projectId &&
            g.GrantId == grantId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
    }

    private static async Task<McpCapabilityGrant> CurrentAsync(AppDbContext context, McpFixtureInvocation invocation,
        McpGrantState phase, CancellationToken cancellation)
    {
        var row = await FindAsync(context, invocation.ProjectId, invocation.GrantId, cancellation);
        row.RequirePhase(invocation, phase);
        return row;
    }

    private static async Task RequireReceiptAsync(AppDbContext context, McpCapabilityGrant row, string leaseId,
        string reference, string inputSha256, string responseSha256, CancellationToken cancellation)
    {
        _ = HexId.Require(leaseId);
        _ = Sha256Hex.Parse(responseSha256);
        if (!await context.InferenceLeases.AsNoTracking().AnyAsync(lease =>
            lease.Id == leaseId && lease.ProjectId == row.ProjectId && lease.Role == AgentRole.SoftwareEngineer &&
            lease.ReferenceId == reference && lease.Model == row.Model && lease.ModelDigest == row.ModelDigest &&
            lease.State == InferenceLeaseState.ResponseAccepted && lease.SourceSha256 == inputSha256 &&
            lease.ResponseSha256 == responseSha256 &&
            context.ActivityEvents.Any(e => e.ProjectId == row.ProjectId && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == lease.Id && e.Kind == "OllamaResponseAccepted" &&
                e.Actor == ActivityActor.SoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
                e.SourceSha256 == inputSha256 && e.Model == row.Model), cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static async Task SaveAsync(AppDbContext context, CancellationToken cancellation)
    {
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    private void Append(AppDbContext context, McpCapabilityGrant row, string kind, ActivityActor actor = ActivityActor.Host)
    {
        var payload = JsonSerializer.Serialize(new
        {
            row.ApprovalSha256,
            row.InvocationId,
            row.InvocationSha256,
            row.SelectionLeaseId,
            row.SelectionSha256,
            row.ArgumentSha256,
            row.ResultSha256,
            row.ContinuationLeaseId,
            row.ContinuationSha256,
            state = row.State.ToString(),
            tool = McpFixtureProtocol.ToolName,
        });
        ActivityLog.Append(context, ActivityEvent.Create(row.ProjectId, kind, clock.GetUtcNow(),
            new ActivityDetails(actor, ReferenceType: "McpFixtureGrant", ReferenceId: row.GrantId,
                Model: row.Model, PayloadJson: payload)));
    }
}
