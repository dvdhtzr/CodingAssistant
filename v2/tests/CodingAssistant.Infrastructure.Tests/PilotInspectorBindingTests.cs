using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using static CodingAssistant.Tests.Shared.PilotQualificationFixture;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class PilotInspectorBindingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ca-v2-inspector-");
    private readonly Dictionary<string, string> _pins = new(StringComparer.Ordinal);
    private readonly string[] _receipts = Enumerable.Range(1, 10)
        .Select(i => $"windows-static-web-{i:x12}.json").ToArray();

    public PilotInspectorBindingTests()
    {
        foreach (var file in EvaluationBinderPins.PilotFiles)
        {
            _pins.Add(file, Write(file));
        }

        Write(PilotInspectorBinding.InspectorPath);
        Write(PilotInspectorBinding.BridgePath);
        Write("node.exe");
        Write("docker.exe");
    }

    private string Write(string relative)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative, new System.Text.UTF8Encoding(false));
        return Hash(relative);
    }

    private PilotInspectorPins Pins() => new(_root.FullName, Path.Combine(_root.FullName, "node.exe"),
        Hash("node.exe"), Path.Combine(_root.FullName, "docker.exe"), Hash("docker.exe"),
        Hash(PilotInspectorBinding.InspectorPath), Hash(PilotInspectorBinding.BridgePath), _pins);

    private JsonObject CurrentReport()
    {
        var report = Report();
        foreach (var stage in new[] { "dispatchQualification", "jobQualification", "jobIoQualification" })
        {
            report[stage]!["nodeSha256"] = Hash("node.exe");
            report[stage]!["dockerSha256"] = Hash("docker.exe");
        }

        // Independent expected closure: the five later job modules were not in the dispatch closure.
        var excluded = new[] { "static_web_candidate_payload.mjs", "static_web_candidate_transport.mjs",
            "static_web_candidate_transport_bridge.mjs", "static_web_candidate_dispatch.mjs", "windows_job_recovery_control.mjs" };
        var dispatch = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var job = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, hash) in _pins)
        {
            job.Add(path, hash);
            if (!excluded.Contains(Path.GetFileName(path), StringComparer.Ordinal))
            {
                dispatch.Add(path, hash);
            }
        }

        report["dispatchQualification"]!["moduleClosureSha256"] = Hash(JsonSerializer.Serialize(dispatch));
        var jobDigest = Hash(JsonSerializer.Serialize(job));
        report["jobQualification"]!["modulePinsSha256"] = jobDigest;
        report["jobIoQualification"]!["modulePinsSha256"] = jobDigest;
        report["jobIoQualification"]!["bridgeSha256"] = Hash(PilotInspectorBinding.BridgePath);
        Rechain(report);
        return report;
    }

    [Fact]
    public void Full_ordered_selection_and_exact_host_pins_bind_historical_summary_only()
    {
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        using var request = JsonDocument.Parse(prepared.Payload);
        Assert.Equal("inspect-complete-pilot", request.RootElement.GetProperty("operation").GetString());
        Assert.Equal(_receipts, request.RootElement.GetProperty("receiptNames").EnumerateArray()
            .Select(x => x.GetString()).ToArray());
        var report = CurrentReport();
        var result = prepared.Complete(report.ToJsonString());
        Assert.Equal(report["jobIoEvidenceSha256"]!.GetValue<string>(), result.JobIoEvidenceSha256);
        Assert.True(Sha256Hex.IsValid(result.BindingSha256));
        Assert.False(result.ExecutionEnabled);
        Assert.False(result.RuntimeQualified);
        Assert.Equal(result.BindingSha256, prepared.Complete(report.ToJsonString()).BindingSha256);
        var reverse = PilotInspectorBinding.Prepare(Pins(), _receipts.Reverse().ToArray());
        Assert.NotEqual(result.BindingSha256, reverse.Complete(report.ToJsonString()).BindingSha256);
    }

    [Theory]
    [InlineData("../windows-static-web-000000000001.json")]
    [InlineData("windows-static-web-00000000000A.json")]
    [InlineData("windows-static-web-000000000001.json")]
    public void Traversal_noncanonical_or_duplicate_receipt_selection_is_rejected(string badName)
    {
        _receipts[1] = badName;
        Assert.Throws<DomainException>(() => PilotInspectorBinding.Prepare(Pins(), _receipts));
    }

    [Fact]
    public void Partial_selection_and_missing_bridge_pin_are_rejected()
    {
        Assert.Throws<DomainException>(() => PilotInspectorBinding.Prepare(Pins(), _receipts[..8]));
        Assert.Throws<DomainException>(() => PilotInspectorBinding.Prepare(Pins() with { BridgeSha256 = "" }, _receipts));
    }

    [Theory]
    [InlineData("node.exe")]
    [InlineData("docker.exe")]
    [InlineData(PilotInspectorBinding.InspectorPath)]
    [InlineData(PilotInspectorBinding.BridgePath)]
    [InlineData("tools/m4/static_web_pilot_policy.mjs")]
    public void Host_file_mutation_after_prepare_prevents_acceptance(string file)
    {
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        File.AppendAllText(Path.Combine(_root.FullName, file), "changed");
        Assert.Throws<DomainException>(() => prepared.Complete(CurrentReport().ToJsonString()));
    }

    [Theory]
    [InlineData("nodeSha256")]
    [InlineData("dockerSha256")]
    [InlineData("moduleClosureSha256")]
    [InlineData("modulePinsSha256")]
    [InlineData("bridgeSha256")]
    public void Rehashed_summary_cannot_substitute_current_host_identity(string field)
    {
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        foreach (var stage in new[] { "dispatchQualification", "jobQualification", "jobIoQualification" })
        {
            var member = report[stage]!.AsObject();
            if (member.ContainsKey(field))
            {
                member[field] = Hash("wrong " + field);
            }
        }

        Rechain(report);
        Assert.Throws<DomainException>(() => prepared.Complete(report.ToJsonString()));
    }

    [Fact]
    public void Caller_mutation_cannot_change_prepared_selection_or_pins()
    {
        var report = CurrentReport();
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var original = prepared.Complete(report.ToJsonString()).BindingSha256;
        _receipts[0] = "not-a-receipt";
        _pins.Clear();
        Assert.Equal(original, prepared.Complete(report.ToJsonString()).BindingSha256);
    }

    [Fact]
    public void Oversized_malformed_or_blocked_response_is_not_historical_evidence()
    {
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        foreach (var raw in new[] { new string('x', 90001), "{", "{\"status\":\"BLOCKED\"}" })
        {
            Assert.Throws<DomainException>(() => prepared.Complete(raw));
        }
    }

    [Fact]
    public void Inspector_launch_is_fixed_shell_free_and_receipt_names_are_only_in_stdin()
    {
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var start = PilotHistoricalInspector.CreateStartInfo(prepared);
        Assert.Equal(Path.Combine(_root.FullName, "node.exe"), start.FileName);
        Assert.Equal(Path.GetDirectoryName(prepared.Script), start.WorkingDirectory);
        Assert.Equal(new[] { prepared.Script, "--stdin" }, start.ArgumentList.ToArray());
        Assert.False(start.UseShellExecute);
        Assert.True(start.RedirectStandardInput);
        Assert.True(start.RedirectStandardOutput);
        Assert.True(start.RedirectStandardError);
        Assert.Equal(Hash("node.exe"), start.Environment["CA_PILOT_NODE_SHA256"]);
        Assert.Equal(Hash("docker.exe"), start.Environment["CA_EVALUATION_DOCKER_SHA256"]);
        Assert.Equal(Path.Combine(_root.FullName, "docker.exe"), start.Environment["CA_EVALUATION_DOCKER_EXE"]);
        Assert.DoesNotContain(start.Environment.Keys, name =>
            name.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Pre_cancelled_inspection_never_starts_a_process()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var prepared = PilotInspectorBinding.Prepare(Pins(), _receipts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PilotHistoricalInspector.InspectAsync(prepared, cancelled.Token));
    }

    public void Dispose() => _root.Delete(true);
}
