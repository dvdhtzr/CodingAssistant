using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Capabilities;

/// <summary>Durable owner authority for the isolated AK2 fixture only. No caller-supplied transport or generic tools.</summary>
public interface IMcpFixtureGrantStore
{
    Task<McpCapabilityGrant> ApproveAsync(McpFixtureGrant grant, string? confirmation, CancellationToken cancellation);

    Task<IReadOnlyList<McpCapabilityGrant>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task<McpCapabilityGrant> ReadAsync(ProjectId projectId, string grantId, CancellationToken cancellation);

    Task RevokeAsync(ProjectId projectId, string grantId, string approvalSha256, string? confirmation, CancellationToken cancellation);

    Task<McpCapabilityGrant> BeginAsync(McpFixtureInvocation invocation, string? confirmation, CancellationToken cancellation);

    Task<McpCapabilityGrant> RequirePhaseAsync(McpFixtureInvocation invocation, McpGrantState phase, CancellationToken cancellation);

    Task AdmitDispatchAsync(McpFixtureInvocation invocation, string leaseId, string selectionText, CancellationToken cancellation);

    Task RecordResultAsync(McpFixtureInvocation invocation, string argumentSha256, string resultSha256, CancellationToken cancellation);

    Task CompleteAsync(McpFixtureInvocation invocation, string resultSha256, string leaseId, string responseSha256,
        CancellationToken cancellation);

    Task StopAsync(McpFixtureInvocation invocation, CancellationToken cancellation);

    Task RecoverAsync(CancellationToken cancellation);
}
