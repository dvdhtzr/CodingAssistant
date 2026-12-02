using System.Text.Json;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Strict v1 fixed-fixture wire contract validation. A well-shaped preview is not qualification.
/// The future adapter must independently obtain the preview from the pinned local host, not the request body.</summary>
public static class M1ExecutablePlan
{
    private static readonly string[] Fields =
    [
        "schema_version", "stage", "assignment", "fixture", "fixture_sha256", "manifest_sha256",
        "model", "model_digest", "image_id", "evaluator_image_id", "source_sha256",
        "writable_files", "gateway_method", "no_cloud", "no_git_remote", "control",
    ];

    private static readonly string[] ControlFields = ["task_id", "run_id", "plan_version", "plan_hash"];

    private static readonly string[] Digests =
    [
        "fixture_sha256", "manifest_sha256", "model_digest", "image_id", "evaluator_image_id", "source_sha256",
    ];

    public static void Validate(M1RunIntent intent, JsonElement plan, string? hash)
    {
        if (!Sha256Hex.IsValid(hash) || hash == intent.PlanHash || plan.ValueKind != JsonValueKind.Object ||
            plan.GetRawText().Length is < 100 or > 12000)
        {
            throw Invalid();
        }

        try
        {
            var control = plan.GetProperty("control");
            var writable = plan.GetProperty("writable_files");
            if (!ExactFields(plan, Fields) || !ExactFields(control, ControlFields) ||
                control.GetProperty("task_id").GetString() != intent.ProjectId.Value ||
                control.GetProperty("run_id").GetString() != intent.Id ||
                control.GetProperty("plan_version").GetInt32() != intent.PlanVersion ||
                control.GetProperty("plan_hash").GetString() != intent.PlanHash ||
                plan.GetProperty("schema_version").GetInt32() != 1 ||
                plan.GetProperty("stage").GetString() != "M1.12" ||
                plan.GetProperty("fixture").GetString() != "02-build-repair" ||
                plan.GetProperty("assignment").GetString() != "repair fixed C# compiler errors in disposable api/Program.cs" ||
                plan.GetProperty("model").GetString() != TaskAgentContract.QualifiedModel ||
                plan.GetProperty("gateway_method").GetString() != "codingassistant.coding.run" ||
                !plan.GetProperty("no_cloud").GetBoolean() ||
                !plan.GetProperty("no_git_remote").GetBoolean() ||
                writable.GetArrayLength() != 1 || writable[0].GetString() != "api/Program.cs" ||
                Digests.Any(key => !Sha256Hex.IsValid(plan.GetProperty(key).GetString())) ||
                Sha256Hex.Of(CanonicalJson.Canonicalize(plan)).Value != hash)
            {
                throw Invalid();
            }
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw Invalid();
        }
    }

    private static bool ExactFields(JsonElement value, string[] expected) =>
        value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));

    private static DomainException Invalid() => new(ErrorCode.InvalidExecutionPlan);
}
