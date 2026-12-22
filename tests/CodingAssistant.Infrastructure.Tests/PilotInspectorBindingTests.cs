using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Tests.Shared;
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


    // Structural capture fixture only. Host tests exercise the real SQLite/CodeAtlas capture.
    private static NativeTransportSnapshot TransportCapture(JsonObject report)
    {
        var policy = report["buildQualification"]!["policy"]!;
        var hash = Hash("fixture");
        var archive = new byte[] { 1, 2, 3, 4 };
        var identity = new NativeEvaluationIdentity(HexId.New(), HexId.New(), HexId.New(), hash, hash,
            hash, "qwen2.5-coder:14b", hash, hash, hash, Sha256Hex.Of(archive).Value, hash, hash, hash,
            hash, hash, hash, hash, policy["evaluatorSha256"]!.GetValue<string>(), NativeEvaluationIdentity.CurrentProfileSha256());
        var scope = JsonSerializer.Serialize(new
        {
            taskId = identity.ProjectId,
            engineeringRunId = identity.RunId,
            planSha256 = identity.PlanSha256,
            specificationSha256 = identity.SpecificationSha256,
            architectureSha256 = identity.ArchitectureSha256,
            model = identity.Model,
            sourceFingerprint = identity.SourceFingerprint,
            scopeSha256 = identity.ScopeSha256,
            lineageSha256 = identity.LineageSha256,
            status = "SCOPE_CANDIDATE",
            executionEnabled = false,
            files = new[] { new { path = "index.html", sha256 = hash, utf8Bytes = 4 } },
        });
        var qualification = JsonSerializer.Serialize(new
        {
            imageId = policy["imageId"]!.GetValue<string>(),
            registryDigest = policy["registryDigest"]!.GetValue<string>(),
            seccompSha256 = policy["seccompSha256"]!.GetValue<string>(),
            fixturePidLimit = 256,
            evaluatorSha256 = identity.EvaluatorSha256,
        });
        return new NativeTransportSnapshot(identity, HexId.New(), hash, scope, "[{\"id\":\"notes:1\",\"text\":\"fixture\"}]",
            "{}", qualification, Convert.ToBase64String(archive), 1);
    }

    private static string TransportResponse(PilotTransportSelection selection) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        status = "CANDIDATE_TRANSPORT_PREPARED_ONLY",
        attemptId = selection.AttemptId,
        admissionSha256 = selection.AdmissionSha256,
        candidateSha256 = selection.CandidateSha256,
        archiveSha256 = selection.ArchiveSha256,
        completeEvidenceSha256 = selection.CompleteEvidenceSha256,
        policySha256 = selection.PolicySha256,
        adapterSha256 = selection.AdapterSha256,
        evaluatorSha256 = selection.EvaluatorSha256,
        engineId = selection.EngineId,
        sourceFingerprint = selection.SourceFingerprint,
        assetCount = selection.AssetCount,
        payloadSha256 = Hash("payload"),
        transportSha256 = Hash("transport"),
        transportBytes = 100,
        executionEnabled = false,
        runtimeQualified = false,
        generatedArtifactVerified = false,
    });

    [Fact]
    public void Transport_request_preserves_exact_legacy_wire_contract_and_full_history_binding()
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var inspected = history.Complete(report.ToJsonString());
        var capture = TransportCapture(report);
        var attempt = HexId.New();
        var request = PilotTransportRequest.Prepare(history, inspected, capture, "windows-static-web-000000000011.json", attempt);
        using var json = JsonDocument.Parse(request.Payload);
        var value = json.RootElement;
        Assert.Equal(8, value.EnumerateObject().Count());
        Assert.Equal("prepare-candidate-transport", value.GetProperty("operation").GetString());
        Assert.Equal(_receipts[..7], value.GetProperty("receiptNames").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(capture.ArchiveBase64, value.GetProperty("archiveBase64").GetString());
        Assert.Equal(7, value.GetProperty("selection").EnumerateObject().Count());
        Assert.Equal(attempt, request.Selection.AttemptId);
        Assert.Equal(report["dispatchEvidenceSha256"]!.GetValue<string>(), request.Selection.CompleteEvidenceSha256);
        Assert.Equal(inspected.JobIoEvidenceSha256, request.HistoricalEvidenceSha256);
        Assert.Equal(inspected.BindingSha256, request.HistoricalBindingSha256);
        var result = request.Complete(TransportResponse(request.Selection), capture, inspected);
        Assert.Equal(Hash("transport"), result.TransportSha256);
    }

    [Theory]
    [InlineData("../windows-static-web-000000000011.json")]
    [InlineData("windows-static-web-000000000001.json")]
    [InlineData("windows-static-web-00000000000A.json")]
    public void Transport_rejects_noncanonical_or_overlapping_trusted_receipt_name(string receipt)
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        Assert.Throws<DomainException>(() => PilotTransportRequest.Prepare(history, history.Complete(report.ToJsonString()),
            TransportCapture(report), receipt, HexId.New()));
    }

    [Fact]
    public void Transport_rejects_historical_attempt_and_substituted_archive()
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var inspected = history.Complete(report.ToJsonString());
        var capture = TransportCapture(report);
        Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, Assert.Throws<DomainException>(() =>
            PilotTransportRequest.Prepare(history, inspected, capture, "windows-static-web-000000000011.json",
                report["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"]!.GetValue<string>())).Error);
        Assert.Throws<DomainException>(() => PilotTransportRequest.Prepare(history, inspected,
            capture with { ArchiveBase64 = Convert.ToBase64String(new byte[] { 4, 3, 2, 1 }) },
            "windows-static-web-000000000011.json", HexId.New()));
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("history")]
    [InlineData("pins")]
    [InlineData("response")]
    public void Transport_completion_requires_exact_recapture_and_pins(string change)
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var inspected = history.Complete(report.ToJsonString());
        var capture = TransportCapture(report);
        var request = PilotTransportRequest.Prepare(history, inspected, capture, "windows-static-web-000000000011.json", HexId.New());
        var response = TransportResponse(request.Selection);
        if (change == "capture")
        {
            capture = capture with { AuthorizationSha256 = Hash("changed") };
        }
        else if (change == "history")
        {
            report["jobIoQualification"]!["fixedReceiptSha256"] = Hash("changed receipt");
            Rechain(report);
            inspected = history.Complete(report.ToJsonString());
        }
        else if (change == "pins")
        {
            File.AppendAllText(Path.Combine(_root.FullName, PilotTransportRequest.ScriptPath), "changed");
        }
        else
        {
            response = response.Replace(Hash("transport"), "not-a-digest", StringComparison.Ordinal);
        }

        Assert.Throws<DomainException>(() => request.Complete(response, capture, inspected));
    }

    [Theory]
    [InlineData("imageId")]
    [InlineData("registryDigest")]
    [InlineData("seccompSha256")]
    [InlineData("evaluatorSha256")]
    [InlineData("fixturePidLimit")]
    public void Transport_rejects_fixture_policy_substitution(string field)
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var inspected = history.Complete(report.ToJsonString());
        var capture = TransportCapture(report);
        var qualification = JsonNode.Parse(capture.QualificationJson)!.AsObject();
        qualification[field] = field == "fixturePidLimit" ? JsonValue.Create(512) : JsonValue.Create(Hash("substitution"));
        Assert.Throws<DomainException>(() => PilotTransportRequest.Prepare(history, inspected,
            capture with { QualificationJson = qualification.ToJsonString() }, "windows-static-web-000000000011.json", HexId.New()));
    }

    [Fact]
    public void Transport_rejects_forged_historical_binding_and_mutated_pin_selection()
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var inspected = history.Complete(report.ToJsonString());
        var capture = TransportCapture(report);
        Assert.Throws<DomainException>(() => PilotTransportRequest.Prepare(history,
            inspected with { BindingSha256 = Hash("forged historical binding") }, capture, "windows-static-web-000000000011.json", HexId.New()));
        var request = PilotTransportRequest.Prepare(history, inspected, capture, "windows-static-web-000000000011.json", HexId.New());
        var reverse = PilotInspectorBinding.Prepare(Pins(), _receipts.Reverse().ToArray()).Complete(report.ToJsonString());
        Assert.Throws<DomainException>(() => request.Complete(TransportResponse(request.Selection), capture, reverse));
        Assert.Equal(Hash(request.Payload), request.PayloadSha256);
    }

    // Explicit owner-host opt-in. Only the test assembly writes these harmless fixed controls;
    // the production preview runner still accepts only an immutable owner-pinned request.
    private PilotTransportRequest NativeControlRequest(string script)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows native preview control requires Windows.");
        }

        var node = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE");
        var nodeHash = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE_SHA256");
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(nodeHash))
        {
            Assert.Skip("Set explicit owner-local Node path and SHA256 to run native preview controls.");
        }

        var scriptPath = Path.Combine(_root.FullName, PilotTransportRequest.ScriptPath);
        File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(false));
        _pins[PilotTransportRequest.ScriptPath] = Sha256Hex.Of(script).Value;
        var pins = Pins() with { NodeExecutable = node!, NodeSha256 = nodeHash! };
        var history = PilotInspectorBinding.Prepare(pins, _receipts);
        var report = CurrentReport();
        foreach (var stage in new[] { "dispatchQualification", "jobQualification", "jobIoQualification" })
        {
            report[stage]!["nodeSha256"] = nodeHash;
        }

        Rechain(report);
        return PilotTransportRequest.Prepare(history, history.Complete(report.ToJsonString()), TransportCapture(report),
            "windows-static-web-000000000011.json", HexId.New());
    }

    [Theory]
    [InlineData("success")]
    [InlineData("overflow")]
    [InlineData("stderr")]
    public async Task Owner_native_preview_controls_exercise_real_job_and_pipe_lifecycle(string control)
    {
        var output = control switch
        {
            "success" => "process.stdout.write(JSON.stringify({control:'ok'}));",
            "overflow" => "process.stdout.write('x'.repeat(16001));",
            _ => "process.stderr.write('unexpected'); process.stdout.write('{}');",
        };
        var request = NativeControlRequest("import fs from 'node:fs'; fs.readFileSync(0); " + output);
        var cancellation = TestContext.Current.CancellationToken;
        if (control == "success")
        {
            Assert.Equal("{\"control\":\"ok\"}", await NativePreviewJob.PreviewAsync(request, cancellation));
        }
        else
        {
            Assert.Equal(ErrorCode.PilotTransportResponseInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
                NativePreviewJob.PreviewAsync(request, cancellation))).Error);
        }
    }

    [Fact]
    public async Task Owner_native_preview_cancellation_terminates_child_and_descendant()
    {
        var marker = Path.Combine(_root.FullName, "native-preview-ready.json");
        var script = "import fs from 'node:fs'; import {spawn} from 'node:child_process'; fs.readFileSync(0); " +
            "const child=spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore',windowsHide:true}); " +
            "fs.writeFileSync(" + JsonSerializer.Serialize(marker + ".tmp") + ",JSON.stringify([process.pid,child.pid])); " +
            "fs.renameSync(" + JsonSerializer.Serialize(marker + ".tmp") + "," + JsonSerializer.Serialize(marker) + "); " +
            "setInterval(()=>{},1000);";
        var request = NativeControlRequest(script);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var running = NativePreviewJob.PreviewAsync(request, cancellation.Token);
        var watch = Stopwatch.StartNew();
        try
        {
            while (!File.Exists(marker) && !running.IsCompleted && watch.Elapsed < TestLimits.Stuck)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(File.Exists(marker), "The native control never created its child/descendant marker.");
            var ids = JsonSerializer.Deserialize<int[]>(await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken))!;
            Assert.Equal(2, ids.Length);
            Assert.All(ids, id => Assert.True(id > 0));
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            foreach (var id in ids)
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    Assert.True(process.HasExited);
                }
                catch (ArgumentException)
                {
                    // No process with this ID remains.
                }
            }
        }
        finally
        {
            await cancellation.CancelAsync();
            try
            {
                await running;
            }
            catch (Exception)
            {
                // The assertion above checks the expected outcome; never leave the job running.
            }
        }
    }

    [Fact]
    public async Task Precancelled_native_preview_does_not_check_pins_or_launch()
    {
        var history = PilotInspectorBinding.Prepare(Pins(), _receipts);
        var report = CurrentReport();
        var request = PilotTransportRequest.Prepare(history, history.Complete(report.ToJsonString()), TransportCapture(report),
            "windows-static-web-000000000011.json", HexId.New());
        File.AppendAllText(Path.Combine(_root.FullName, PilotTransportRequest.ScriptPath), "changed");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativePreviewJob.PreviewAsync(request, cancelled.Token));
    }

    public void Dispose() => _root.Delete(true);
}
