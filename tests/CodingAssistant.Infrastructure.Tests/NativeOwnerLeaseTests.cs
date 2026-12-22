using System.Diagnostics;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class NativeOwnerLeaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ca-v2-native-owner-" + Guid.NewGuid().ToString("N"));

    public NativeOwnerLeaseTests() => PrivateDataDirectory.Ensure(_root);

    [Fact]
    public void Lease_is_exclusive_and_never_deletes_lock_file()
    {
        using (var lease = NativeOwnerLease.Acquire(_root))
        {
            lease.RequireDirectory(_root);
            Assert.Throws<DomainException>(() => NativeOwnerLease.Acquire(_root));
        }

        Assert.True(File.Exists(Path.Combine(_root, NativeOwnerLease.FileName)));
        using var next = NativeOwnerLease.Acquire(_root);
        next.RequireDirectory(_root);
    }

    [Fact]
    public void Disposed_or_wrong_directory_lease_is_not_ownership()
    {
        var lease = NativeOwnerLease.Acquire(_root);
        using (lease)
        {
            Assert.Throws<DomainException>(() => lease.RequireDirectory(Path.Combine(_root, "other")));
        }

        Assert.Throws<DomainException>(() => lease.RequireDirectory(_root));
    }

    [Fact]
    public void Relative_missing_and_directory_lock_paths_are_rejected()
    {
        Assert.Throws<DomainException>(() => NativeOwnerLease.Acquire("relative"));
        Assert.Throws<DomainException>(() => NativeOwnerLease.Acquire(Path.Combine(_root, "missing")));
        Directory.CreateDirectory(Path.Combine(_root, NativeOwnerLease.FileName));
        Assert.Throws<DomainException>(() => NativeOwnerLease.Acquire(_root));
    }

    [Fact]
    public void Separate_private_directories_have_separate_lease_identity()
    {
        var second = Path.Combine(_root, "other");
        PrivateDataDirectory.Ensure(second);
        using var first = NativeOwnerLease.Acquire(_root);
        using var other = NativeOwnerLease.Acquire(second);
        first.RequireDirectory(_root);
        other.RequireDirectory(second);
        Assert.Throws<DomainException>(() => first.RequireDirectory(second));
    }

    [Fact]
    public async Task Windows_cross_process_lease_refuses_live_owner_and_reacquires_after_death()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows share-mode and process death control requires Windows.");
        }

        // Fixed test-only child. No production launch API or arbitrary command input.
        var marker = Path.Combine(_root, "ready");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        start.Environment["CA_TEST_LOCK"] = Path.Combine(_root, NativeOwnerLease.FileName);
        start.Environment["CA_TEST_READY"] = marker;
        const string script = "$ErrorActionPreference='Stop'; " +
            "$f=[IO.File]::Open($env:CA_TEST_LOCK,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None); " +
            "[IO.File]::WriteAllText($env:CA_TEST_READY,'ready'); " +
            "try { Start-Sleep -Seconds 180 } finally { $f.Dispose() }";
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
        {
            start.ArgumentList.Add(arg);
        }

        using (NativeOwnerLease.Acquire(_root))
        {
            // Establish and validate the permanent private lock file before the child opens it.
        }

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Control did not start.");
        var childError = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        try
        {
            // Hosted runners can be heavily loaded while the other test assemblies
            // run in parallel. Allow bounded startup without weakening lock assertions.
            var watch = Stopwatch.StartNew();
            while (!File.Exists(marker) && !child.HasExited && watch.Elapsed < TestLimits.Stuck)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            if (!File.Exists(marker))
            {
                var exitState = child.HasExited ? $"exited ({child.ExitCode})" : "startup timed out";
                if (!child.HasExited)
                {
                    child.Kill();
                    await child.WaitForExitAsync(CancellationToken.None);
                }

                var diagnostics = await childError;
                Assert.Fail($"Child did not acquire the lock: {exitState}. PowerShell stderr: {diagnostics}");
            }
            Assert.False(child.HasExited);
            Assert.Equal(ErrorCode.PilotNativeOwnerLeaseUnavailable,
                Assert.Throws<DomainException>(() => NativeOwnerLease.Acquire(_root)).Error);
            child.Kill();
            await child.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(child.HasExited);
            // Process exit and release of the file's share state need not become observable
            // simultaneously. Only the test observes eventual OS release, after confirmed
            // death. Production acquisition remains a single fail-closed attempt.
            using var next = await ObserveReleasedLeaseAsync(TestContext.Current.CancellationToken);
            next.RequireDirectory(_root);
            Assert.True(File.Exists(Path.Combine(_root, NativeOwnerLease.FileName)));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private async Task<NativeOwnerLease> ObserveReleasedLeaseAsync(CancellationToken cancellation)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                return NativeOwnerLease.Acquire(_root);
            }
            catch (DomainException exception) when (exception.Error == ErrorCode.PilotNativeOwnerLeaseUnavailable &&
                deadline.Elapsed < TestLimits.Stuck)
            {
                await Task.Delay(50, cancellation);
            }
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
