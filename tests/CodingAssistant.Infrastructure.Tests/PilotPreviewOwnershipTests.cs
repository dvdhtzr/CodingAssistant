using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class PilotPreviewOwnershipTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("NODE_OPTIONS")]
    [InlineData("node_path")]
    [InlineData("OPENSSL_CONF")]
    [InlineData("OPENSSL_MODULES")]
    [InlineData("DOCKER_HOST")]
    [InlineData("docker_context")]
    [InlineData("DOCKER_CONFIG")]
    public void Preview_environment_rejects_nonempty_overrides(string key)
    {
        Assert.Throws<DomainException>(() => PilotPreviewEnvironment.Build(
            new Dictionary<string, string?> { [key] = "override" }, "node-pin", "docker-path", "docker-pin"));
    }

    [Fact]
    public void Preview_environment_replaces_pin_values_and_does_not_inherit_secrets()
    {
        var block = PilotPreviewEnvironment.Build(new Dictionary<string, string?>
        {
            ["SystemRoot"] = @"C:\Windows",
            ["LOCALAPPDATA"] = @"C:\Users\owner\AppData\Local",
            ["PATH"] = "inherited path",
            ["NODE_OPTIONS"] = "",
            ["CA_PILOT_NODE_SHA256"] = "forged",
            ["CA_EVALUATION_DOCKER_EXE"] = "forged",
            ["CA_EVALUATION_DOCKER_SHA256"] = "forged",
            ["API_KEY"] = "secret",
        }, "node-pin", "docker-path", "docker-pin");
        Assert.EndsWith("\0\0", block, StringComparison.Ordinal);
        var entries = block.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("CA_PILOT_NODE_SHA256=node-pin", entries);
        Assert.Contains("CA_EVALUATION_DOCKER_EXE=docker-path", entries);
        Assert.Contains("CA_EVALUATION_DOCKER_SHA256=docker-pin", entries);
        Assert.Contains(@"LOCALAPPDATA=C:\Users\owner\AppData\Local", entries);
        Assert.DoesNotContain(entries, entry => entry.Contains("forged", StringComparison.Ordinal) ||
            entry.Contains("secret", StringComparison.Ordinal) || entry.StartsWith("NODE_", StringComparison.Ordinal));
        Assert.Equal(entries.OrderBy(entry => entry.Split('=')[0], StringComparer.OrdinalIgnoreCase).ToArray(), entries);
    }

    [Fact]
    public void Preview_environment_rejects_embedded_nul()
    {
        Assert.Throws<DomainException>(() => PilotPreviewEnvironment.Build(
            new Dictionary<string, string?> { ["PATH"] = "valid\0CA_PILOT_NODE_SHA256=forged" },
            "node-pin", "docker-path", "docker-pin"));
    }

    [Fact]
    public void Preview_request_bound_is_measured_in_utf8_bytes()
    {
        var limit = PilotTransportRequest.RequestByteLimit;
        Assert.Equal(limit, PilotPreviewIo.Encode(new string('a', limit)).Length);
        Assert.Throws<DomainException>(() => PilotPreviewIo.Encode(new string('a', limit + 1)));
        Assert.Throws<DomainException>(() => PilotPreviewIo.Encode(new string('漢', limit / 3 + 1)));
    }

    [Fact]
    public void Preview_pipe_reader_enforces_byte_limit_without_truncation()
    {
        using var exact = new MemoryStream(new byte[16]);
        Assert.Equal(16, PilotPreviewIo.Drain(exact, 16).Length);
        using var overflow = new MemoryStream(new byte[17]);
        Assert.Throws<DomainException>(() => PilotPreviewIo.Drain(overflow, 16));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void Preview_rejects_nonzero_exit_or_unexpected_stderr(int exit, bool stderr)
    {
        Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(exit, Encoding.UTF8.GetBytes("{}"),
            stderr ? [1] : []));
    }

    [Fact]
    public void Preview_retains_only_closed_bounded_failure_diagnostics()
    {
        const string blocked = """{"status":"BLOCKED","reason":"PILOT_DISPATCH_PIN_CHANGED","executionEnabled":false,"runtimeQualified":false,"generatedArtifactVerified":false}""";
        var bytes = Encoding.UTF8.GetBytes(blocked);
        var rejected = Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(2, bytes, []));
        Assert.Equal(ErrorCode.PilotTransportResponseInvalid, rejected.Error);
        Assert.Equal(2, rejected.Data["TransportExitCode"]);
        Assert.Equal(bytes.Length, rejected.Data["TransportStdoutBytes"]);
        Assert.Equal(0, rejected.Data["TransportStderrBytes"]);
        Assert.Equal("PILOT_DISPATCH_PIN_CHANGED", rejected.Data["TransportBlockedReason"]);

        foreach (var invalid in new[]
        {
            blocked.Replace("PILOT_DISPATCH_PIN_CHANGED", "C:/private/candidate.txt", StringComparison.Ordinal),
            blocked.Replace("false", "true", StringComparison.Ordinal),
            blocked.Replace("\"status\"", "\"unknown\"", StringComparison.Ordinal),
        })
        {
            var error = Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(2, Encoding.UTF8.GetBytes(invalid), []));
            Assert.Null(error.Data["TransportBlockedReason"]);
        }

        Assert.Null(Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(2, bytes, [1]))
            .Data["TransportBlockedReason"]);
    }

    [Fact]
    public void Preview_rejects_invalid_utf8_or_nonobject_and_preserves_exact_json()
    {
        Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(0, [0xff], []));
        Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(0, Encoding.UTF8.GetBytes("[]"), []));
        Assert.Throws<DomainException>(() => PilotPreviewIo.Decode(0, Encoding.UTF8.GetBytes("{"), []));
        Assert.Equal("{\"a\": 1}", PilotPreviewIo.Decode(0, Encoding.UTF8.GetBytes("{\"a\": 1}\r\n"), []));
    }

    [Fact]
    public async Task Preview_worker_failure_is_observed_without_waiting_for_blocked_sibling()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Assert.ThrowsAsync<DomainException>(() => PilotPreviewIo.WaitWorkersAsync(
                [blocked.Task, Task.FromException(new DomainException(ErrorCode.PilotTransportResponseInvalid))], Token));
            Assert.False(blocked.Task.IsCompleted);
        }
        finally
        {
            blocked.TrySetResult();
        }
    }

    [Fact]
    public async Task Preview_worker_wait_honors_cancellation_with_pending_sibling()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PilotPreviewIo.WaitWorkersAsync(
                [blocked.Task], cancelled.Token));
        }
        finally
        {
            blocked.TrySetResult();
        }
    }

    [Fact]
    public async Task Preview_worker_wait_requires_every_worker()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = PilotPreviewIo.WaitWorkersAsync([Task.CompletedTask, blocked.Task], Token);
        Assert.False(wait.IsCompleted);
        blocked.SetResult();
        await wait;
    }

    [Fact]
    public void Native_preview_job_is_independently_observable_and_cannot_be_reopened_as_owner()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows Job Object ownership requires Windows.");
        }

        var name = NativePreviewJob.NewName();
        using (var job = NativePreviewJob.Create(name))
        {
            Assert.Empty(job.Members());
            Assert.Empty(NativePreviewJob.Inspect(name));
            Assert.Throws<DomainException>(() => NativePreviewJob.Create(name));
            job.ConfirmEmpty();
        }

        Assert.False(NativePreviewJob.Exists(name));
    }

    [Fact]
    public void Native_preview_job_namespace_is_distinct_from_durable_attempt()
    {
        var attempt = HexId.New();
        var name = NativePreviewJob.NewName();
        Assert.StartsWith(@"Local\CodingAssistant-PilotPreview-", name, StringComparison.Ordinal);
        Assert.DoesNotContain(attempt, name, StringComparison.Ordinal);
        Assert.False(NativePreviewJob.IsName(@"Local\CodingAssistant-Pilot-" + attempt));
        Assert.True(NativePreviewJob.IsName(name));
        Assert.NotEqual(name, NativePreviewJob.NewName());
    }
}
