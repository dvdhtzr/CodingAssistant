using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Durable one-use consumption for generated-execution approvals.</summary>
public sealed class GeneratedExecutionAuthorizationLedger(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public GeneratedExecutionAuthorization Reserve(GeneratedExecutionAuthorization authorization,
        GeneratedExecutionSubject subject, string confirmation, string attemptId, DateTimeOffset readUtc)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(subject);
        var attempt = HexId.Require(attemptId);
        authorization.RequireCovers(subject, confirmation, readUtc);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, authorization.AuthorizationId + ".json");
        var spent = authorization.Spend(attempt);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, new SpentAuthorization(authorization.AuthorizationId,
                authorization.SubjectSha256, attempt, DateTimeOffset.UtcNow), Json);
            stream.Flush(true);
            return spent;
        }
        catch (IOException)
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationSpent);
        }
    }

    public void RequireSpent(GeneratedExecutionAuthorization authorization, string attemptId)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        var expectedAttempt = HexId.Require(attemptId);
        var path = Path.Combine(directory, authorization.AuthorizationId + ".json");
        if (!File.Exists(path))
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationRequired);
        }

        SpentAuthorization? spent;
        try
        {
            spent = JsonSerializer.Deserialize<SpentAuthorization>(File.ReadAllText(path, Encoding.UTF8), Json);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationRequired);
        }

        if (spent is null || spent.AuthorizationId != authorization.AuthorizationId ||
            spent.SubjectSha256 != authorization.SubjectSha256 || spent.AttemptId != expectedAttempt)
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationRequired);
        }
    }

    private sealed record SpentAuthorization(string AuthorizationId, string SubjectSha256,
        string AttemptId, DateTimeOffset SpentUtc);
}
