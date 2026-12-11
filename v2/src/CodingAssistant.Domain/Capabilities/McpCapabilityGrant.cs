using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Capabilities;

public enum McpGrantState
{
    Approved,
    Selecting,
    Dispatched,
    Returned,
    Completed,
    Failed,
    Interrupted,
}

/// <summary>One exact owner-authorized qualification invocation. It is not an engineering task or source authority.</summary>
public sealed record McpFixtureInvocation(ProjectId ProjectId, string GrantId, string ApprovalSha256, string InvocationId)
{
    public string Digest()
    {
        _ = ProjectId.Parse(ProjectId.Value);
        _ = HexId.Require(GrantId);
        _ = Sha256Hex.Parse(ApprovalSha256);
        _ = HexId.Require(InvocationId);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-mcp-invocation-v1",
            projectId = ProjectId.Value,
            GrantId,
            ApprovalSha256,
            InvocationId,
            scenario = "fixture-journal-question-v1",
        }).Value;
    }

    public string Confirmation() => "AUTHORIZE MCP FIXTURE INVOCATION " + Digest();

    public string SelectionReference => "mcp:" + InvocationId + ":selection";

    public string ContinuationReference => "mcp:" + InvocationId + ":continuation";

    public string ContinuationDigest(string resultSha256)
    {
        _ = Sha256Hex.Parse(resultSha256);
        return CanonicalJson.Hash(new { protocol = "codingassistant-mcp-continuation-v1", invocation = Digest(), resultSha256 }).Value;
    }

    public void Require(string? confirmation)
    {
        if (confirmation != Confirmation())
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }
}

/// <summary>Only a single closed selection is accepted. Raw provider response is never stored in this ledger.</summary>
public sealed record McpFixtureSelection(string FactId, string ResponseSha256)
{
    public static McpFixtureSelection Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > 1024)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            _ = CanonicalJson.Canonicalize(root);
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
                tool.GetString() != McpFixtureProtocol.ToolName ||
                !root.TryGetProperty("factId", out var fact) || fact.ValueKind != JsonValueKind.String ||
                fact.GetString() is not { } id)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            McpFixtureProtocol.RequireArgument(id);
            return new(id, Sha256Hex.Of(text).Value);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    public string ArgumentSha256()
    {
        McpFixtureProtocol.RequireArgument(FactId);
        return CanonicalJson.Hash(new { factId = FactId }).Value;
    }
}

/// <summary>Single-use durable fixture grant and metadata-only invocation receipt. Every transition is
/// committed by the owning store with optimistic concurrency. No retry/replay or production authority.</summary>
public sealed class McpCapabilityGrant
{
    private McpCapabilityGrant()
    {
        GrantId = "";
        Model = "";
        ModelDigest = "";
        ApprovalSha256 = "";
    }

    public ProjectId ProjectId { get; private set; }
    public string GrantId { get; private set; }
    public int Port { get; private set; }
    public string Model { get; private set; }
    public string ModelDigest { get; private set; }
    public string ApprovalSha256 { get; private set; }
    public DateTimeOffset ApprovedUtc { get; private set; }
    public DateTimeOffset? RevokedUtc { get; private set; }
    public DateTimeOffset? FinishedUtc { get; private set; }
    public McpGrantState State { get; private set; }
    public int Revision { get; private set; }
    public string? InvocationId { get; private set; }
    public string? InvocationSha256 { get; private set; }
    public string? SelectionLeaseId { get; private set; }
    public string? SelectionSha256 { get; private set; }
    public string? ArgumentSha256 { get; private set; }
    public string? ResultSha256 { get; private set; }
    public string? ContinuationLeaseId { get; private set; }
    public string? ContinuationSha256 { get; private set; }

    public McpFixtureGrant Binding() => new(ProjectId, GrantId, AgentRole.SoftwareEngineer,
        McpFixtureGrant.QualificationPurpose, Port, Model, ModelDigest);

    public static McpCapabilityGrant Approve(McpFixtureGrant grant, string? confirmation, DateTimeOffset now)
    {
        grant.Require(confirmation);
        return new()
        {
            ProjectId = grant.ProjectId,
            GrantId = grant.GrantId,
            Port = grant.Port,
            Model = grant.Model,
            ModelDigest = grant.ModelDigest,
            ApprovalSha256 = grant.ApprovalSha256(),
            ApprovedUtc = now,
            State = McpGrantState.Approved,
        };
    }

    public void RequireApproval(string approvalSha256)
    {
        if (RevokedUtc is not null || approvalSha256 != ApprovalSha256 ||
            Binding().ApprovalSha256() != ApprovalSha256)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    public string RevocationConfirmation() => "REVOKE MCP FIXTURE " + CanonicalJson.Hash(new
    {
        protocol = "codingassistant-mcp-revoke-v1",
        projectId = ProjectId.Value,
        GrantId,
        ApprovalSha256,
    }).Value;

    public void Revoke(string? confirmation, DateTimeOffset now)
    {
        RequireApproval(ApprovalSha256);
        if (confirmation != RevocationConfirmation())
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        RevokedUtc = now;
        if (State is McpGrantState.Selecting or McpGrantState.Dispatched or McpGrantState.Returned)
        {
            State = McpGrantState.Failed;
            FinishedUtc = now;
        }

        Revision++;
    }

    public void Begin(McpFixtureInvocation invocation, string? confirmation)
    {
        invocation.Require(confirmation);
        RequireApproval(invocation.ApprovalSha256);
        if (State != McpGrantState.Approved || invocation.ProjectId != ProjectId || invocation.GrantId != GrantId)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        InvocationId = invocation.InvocationId;
        InvocationSha256 = invocation.Digest();
        State = McpGrantState.Selecting;
        Revision++;
    }

    public void RequirePhase(McpFixtureInvocation invocation, McpGrantState expected)
    {
        RequireApproval(invocation.ApprovalSha256);
        if (invocation.ProjectId != ProjectId || invocation.GrantId != GrantId ||
            InvocationId != invocation.InvocationId || InvocationSha256 != invocation.Digest() || State != expected)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    public void AdmitDispatch(McpFixtureInvocation invocation, string leaseId, McpFixtureSelection selection)
    {
        RequirePhase(invocation, McpGrantState.Selecting);
        SelectionLeaseId = HexId.Require(leaseId);
        SelectionSha256 = Sha256Hex.Parse(selection.ResponseSha256).Value;
        ArgumentSha256 = selection.ArgumentSha256();
        State = McpGrantState.Dispatched;
        Revision++;
    }

    public void RecordResult(McpFixtureInvocation invocation, string argumentSha256, string resultSha256)
    {
        RequirePhase(invocation, McpGrantState.Dispatched);
        if (ArgumentSha256 != argumentSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        ResultSha256 = Sha256Hex.Parse(resultSha256).Value;
        State = McpGrantState.Returned;
        Revision++;
    }

    public void Complete(McpFixtureInvocation invocation, string resultSha256, string leaseId,
        string continuationSha256, DateTimeOffset now)
    {
        RequirePhase(invocation, McpGrantState.Returned);
        if (ResultSha256 != resultSha256 || leaseId == SelectionLeaseId)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        ContinuationLeaseId = HexId.Require(leaseId);
        ContinuationSha256 = Sha256Hex.Parse(continuationSha256).Value;
        State = McpGrantState.Completed;
        FinishedUtc = now;
        Revision++;
    }

    public void Stop(bool interrupted, DateTimeOffset now)
    {
        if (State is not (McpGrantState.Selecting or McpGrantState.Dispatched or McpGrantState.Returned))
        {
            return;
        }

        State = interrupted ? McpGrantState.Interrupted : McpGrantState.Failed;
        FinishedUtc = now;
        Revision++;
    }
}
