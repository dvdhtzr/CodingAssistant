using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryCrashAcceptanceTests
{
    [Fact]
    public async Task Interrupted_capture_transaction_is_rolled_back_and_committed_capture_survives_process_death()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_CRASH_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local abrupt storage process termination qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "ca-v2-ao2-crash-" + HexId.New());
        var firstId = HexId.New();
        var interruptedId = HexId.New();
        var committedId = HexId.New();
        ProjectId project = default;
        var activityCount = 0;
        try
        {
            using (var seed = TestHost.Open(directory, retainDataDirectory: true))
            {
                project = (await seed.SeedProjectAsync("Disposable crash fixture")).Id;
                var contexts = seed.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
                var initial = await store.ReadPolicyAsync(project, cancellation);
                var policy = await store.ChangePolicyAsync(project, 0, RecordingLevel.Detailed,
                    initial.ConfirmationFor(RecordingLevel.Detailed), true, cancellation);
                var keys = new WindowsObservatoryKeyStore(directory);
                keys.Create();
                var key = keys.Open();
                try
                {
                    var identity = ObservatoryCrashChildTests.Identity(project, firstId);
                    Assert.Equal(policy.Revision, identity.PolicyRevision);
                    Assert.True(await store.AppendAsync(identity,
                        ObservatoryCaptureCipher.Encrypt(identity, ObservatoryCrashChildTests.Payload(), key), true, cancellation));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }

                await using var db = await contexts.CreateDbContextAsync(cancellation);
                activityCount = await db.ActivityEvents.CountAsync(cancellation);
            }

            await KillAtBoundaryAsync(directory, project, interruptedId, "before", cancellation);
            await VerifyAsync([firstId]);
            await KillAtBoundaryAsync(directory, project, committedId, "after", cancellation);
            await VerifyAsync([firstId, committedId]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        async Task VerifyAsync(string[] expected)
        {
            using var reopened = TestHost.Open(directory, retainDataDirectory: true);
            using var client = reopened.CreateAuthenticatedClient();
            var contexts = reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
            var policy = await store.ReadPolicyAsync(project, cancellation);
            Assert.Equal(1, policy.Revision);
            Assert.Equal(RecordingLevel.Detailed, policy.Level);
            await using var db = await contexts.CreateDbContextAsync(cancellation);
            Assert.Equal(expected.Order(), (await db.ObservatoryCaptures.Select(row => row.Id).ToListAsync(cancellation)).Order());
            Assert.Equal(expected.Order(), (await db.ObservatoryCaptureMetadata.Select(row => row.Id).ToListAsync(cancellation)).Order());
            Assert.Equal(activityCount, await db.ActivityEvents.CountAsync(cancellation));
            Assert.Equal(1, await db.Projects.CountAsync(cancellation));
            Assert.Null(await store.ReadEnvelopeAsync(project, interruptedId, true, cancellation));
            var key = new WindowsObservatoryKeyStore(directory).Open();
            try
            {
                foreach (var id in expected)
                {
                    var row = await store.ReadEnvelopeAsync(project, id, true, cancellation);
                    Assert.NotNull(row);
                    var bytes = ObservatoryCaptureCipher.Decrypt(row.Identity(), row.Envelope(), key);
                    try
                    {
                        Assert.Equal(ObservatoryCrashChildTests.Payload(), bytes);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static async Task KillAtBoundaryAsync(string directory, ProjectId project, string captureId, string boundary,
        CancellationToken cancellation)
    {
        var marker = Path.Combine(directory, "crash-" + captureId + ".ready");
        var executable = Path.ChangeExtension(typeof(ObservatoryCrashAcceptanceTests).Assembly.Location, ".exe");
        Assert.True(File.Exists(executable), "Windows test apphost missing.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Direct xUnit apphost uses the native runner CLI, not the dotnet test MTP CLI.
        start.ArgumentList.Add("-class");
        start.ArgumentList.Add(typeof(ObservatoryCrashChildTests).FullName!);
        start.Environment["CA_AO2_CRASH_QUALIFY"] = "0";
        start.Environment["CA_AO2_CRASH_CHILD"] = "1";
        start.Environment["CA_AO2_CRASH_DIRECTORY"] = directory;
        start.Environment["CA_AO2_CRASH_PROJECT"] = project.Value;
        start.Environment["CA_AO2_CRASH_CAPTURE"] = captureId;
        start.Environment["CA_AO2_CRASH_BOUNDARY"] = boundary;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Unable to start isolated crash child.");
        var stdout = child.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = child.StandardError.ReadToEndAsync(cancellation);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TestLimits.Stuck);
        try
        {
            while (!File.Exists(marker))
            {
                if (child.HasExited)
                {
                    var output = await stdout;
                    var errors = await stderr;
                    Assert.Fail($"Crash fixture exited before {boundary} boundary (exit {child.ExitCode}).\n" +
                        $"Child stdout (tail): {Tail(output)}\nChild stderr (tail): {Tail(errors)}");
                }

                await Task.Delay(50, deadline.Token);
            }

            var receipt = await File.ReadAllTextAsync(marker, deadline.Token);
            Assert.Equal(child.Id.ToString(CultureInfo.InvariantCulture) + ":" + boundary, receipt);
            Assert.False(child.HasExited);
            // Only the directly spawned, verified fixture apphost is terminated.
            child.Kill();
            await child.WaitForExitAsync(deadline.Token);
            Assert.NotEqual(0, child.ExitCode);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync(CancellationToken.None);
            }

            _ = await stdout;
            _ = await stderr;
            File.Delete(marker);
        }

        // The child accesses synthetic disposable fixture data only. Bound failure diagnostics.
        static string Tail(string value) => value.Length <= 4000 ? value : value[^4000..];
    }
}

/// <summary>Child entry is a filtered test, never registered in production or ordinary test runs.</summary>
public sealed class ObservatoryCrashChildTests
{
    [Fact]
    public async Task Hold_encrypted_capture_at_exact_commit_boundary()
    {
        if (Environment.GetEnvironmentVariable("CA_AO2_CRASH_CHILD") != "1")
        {
            Assert.Skip("Isolated subprocess crash fixture only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var directory = Path.GetFullPath(Required("CA_AO2_CRASH_DIRECTORY"));
        var prefix = "ca-v2-ao2-crash-";
        var name = Path.GetFileName(directory);
        Assert.StartsWith(prefix, name);
        Assert.True(HexId.IsValid(name[prefix.Length..]));
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetDirectoryName(directory), ignoreCase: true);
        var database = new SqliteDatabase(directory);
        Assert.True(File.Exists(database.FilePath));
        database.ValidateFiles();
        var project = ProjectId.Parse(Required("CA_AO2_CRASH_PROJECT"));
        var captureId = Required("CA_AO2_CRASH_CAPTURE");
        Assert.True(HexId.IsValid(captureId));
        var boundary = Required("CA_AO2_CRASH_BOUNDARY");
        Assert.Contains(boundary, new[] { "before", "after" });
        var marker = Path.Combine(directory, "crash-" + captureId + ".ready");
        var contexts = new CrashContexts(database, boundary == "before" ? new HoldBeforeCommit(marker) : null);
        var store = new EfObservatoryCaptureStore(contexts, TimeProvider.System);
        var key = new WindowsObservatoryKeyStore(directory).Open();
        try
        {
            var identity = Identity(project, captureId);
            Assert.True(await store.AppendAsync(identity, ObservatoryCaptureCipher.Encrypt(identity, Payload(), key),
                true, TestContext.Current.CancellationToken));
            Assert.Equal("after", boundary);
            await SignalAndHoldAsync(marker, boundary, TestContext.Current.CancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static byte[] Payload() => [1, 2, 3, 4];

    internal static CaptureIdentity Identity(ProjectId project, string captureId)
    {
        var now = DateTimeOffset.UtcNow;
        return new CaptureIdentity(project, captureId, HexId.New(), 1, null, 1,
            RecordingLevel.Detailed, CaptureClassification.Context, now, now.AddDays(7), false, false, Payload().Length);
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException("Missing crash fixture setting.");

    private static async Task SignalAndHoldAsync(string marker, string boundary, CancellationToken cancellation)
    {
        var temporary = marker + ".tmp";
        await File.WriteAllTextAsync(temporary,
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ":" + boundary, cancellation);
        File.Move(temporary, marker);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
    }

    private sealed class CrashContexts(SqliteDatabase database, SaveChangesInterceptor? barrier) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            InfrastructureServices.Configure(options, database);
            if (barrier is not null)
            {
                options.AddInterceptors(barrier);
            }

            return new AppDbContext(options.Options);
        }
    }

    private sealed class HoldBeforeCommit(string marker) : SaveChangesInterceptor
    {
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal(2, result);
            Assert.NotNull(eventData.Context?.Database.CurrentTransaction);
            await SignalAndHoldAsync(marker, "before", cancellationToken);
            return result;
        }
    }
}
