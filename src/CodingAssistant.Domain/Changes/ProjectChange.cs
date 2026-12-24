using System.Text.Json;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Changes;

public enum ProjectChangeStatus
{
    Running,

    /// <summary>The edits fit the commit and can be read and downloaded. Nobody has said that they are right.</summary>
    Proposed,
    Failed,
    Interrupted,
}

/// <summary>
/// One change to an imported commit that the owner described and a local model proposed. The commit is never changed: this
/// holds the edits and the patch made from them.
/// </summary>
public sealed class ProjectChange
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // For EF Core materialization only.
    private ProjectChange()
    {
        Id = ImportId = SourceRevision = Request = Model = EditsJson = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string ImportId { get; private set; }

    public string SourceRevision { get; private set; }

    /// <summary>What the owner asked for, in their words.</summary>
    public string Request { get; private set; }

    public string Model { get; private set; }

    public string? ModelDigest { get; private set; }

    public ProjectChangeStatus Status { get; private set; }

    public string? ErrorCode { get; private set; }

    public JobId? JobId { get; private set; }

    public string? Summary { get; private set; }

    public string EditsJson { get; private set; }

    public string? Patch { get; private set; }

    public string? PatchSha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public IReadOnlyList<ChangeEdit> Edits => JsonSerializer.Deserialize<ChangeEdit[]>(EditsJson, Json) ?? [];

    public static ProjectChange Start(AtlasImport import, string request, string model, string? modelDigest, DateTimeOffset now)
    {
        request = request.Trim();
        return request.Length is < ChangeRules.MinRequest or > ChangeRules.MaxRequest
            ? throw new DomainException(Domain.ErrorCode.InvalidInput)
            : new ProjectChange
            {
                Id = HexId.New(),
                ProjectId = import.ProjectId,
                ImportId = import.Id,
                SourceRevision = import.SourceRevision,
                Request = request,
                Model = model,
                ModelDigest = modelDigest,
                Status = ProjectChangeStatus.Running,
                EditsJson = "[]",
                CreatedUtc = now,
                UpdatedUtc = now,
            };
    }

    public void AttachJob(JobId job) => JobId ??= job;

    /// <summary>Saves edits that fit the commit. They are applied again here, so an unchecked proposal cannot be saved.</summary>
    public void Propose(string summary, IReadOnlyList<ChangeEdit> edits, IReadOnlyDictionary<string, GuideFile> files, DateTimeOffset now)
    {
        var check = ChangeRules.Apply(edits, files);
        if (Status != ProjectChangeStatus.Running || check.Problem is not null)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        var patch = UnifiedPatch.Write(check.Files);
        (Summary, EditsJson, Patch, PatchSha256) = (summary, JsonSerializer.Serialize(edits, Json), patch, Sha256Hex.Of(patch).Value);
        End(ProjectChangeStatus.Proposed, null, now);
    }

    public void Fail(string code, DateTimeOffset now) => End(ProjectChangeStatus.Failed, code, now);

    public void Interrupt(DateTimeOffset now) => End(ProjectChangeStatus.Interrupted, null, now);

    private void End(ProjectChangeStatus status, string? code, DateTimeOffset now)
    {
        if (Status == ProjectChangeStatus.Running)
        {
            (Status, ErrorCode, UpdatedUtc) = (status, code, now);
        }
    }
}
