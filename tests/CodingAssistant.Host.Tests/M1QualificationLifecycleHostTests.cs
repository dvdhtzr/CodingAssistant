using CodingAssistant.Application.Execution;
using CodingAssistant.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class M1QualificationLifecycleHostTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Qualification_journal_survives_host_restart_and_fences_without_replay()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ca-m1-journal-" + Guid.NewGuid().ToString("N"));
        var binding = new M1QualificationBinding(
            "0123456789abcdef0123456789abcdef",
            "abcdef0123456789abcdef0123456789",
            new string('a', 64), new string('b', 64), new string('c', 64));
        try
        {
            using (var first = TestHost.Open(directory, retainDataDirectory: true,
                       qualificationServices: services => services.AddM1QualificationLifecycleForQualification()))
            {
                var lifecycle = first.Services.GetRequiredService<M1QualificationLifecycle>();
                await lifecycle.InitializeAsync(binding, Token);
                await lifecycle.StartAsync(binding, cancellation: Token);
            }

            using (var restarted = TestHost.Open(directory, retainDataDirectory: true,
                       qualificationServices: services => services.AddM1QualificationLifecycleForQualification()))
            {
                var lifecycle = restarted.Services.GetRequiredService<M1QualificationLifecycle>();
                var blocked = await lifecycle.RecoverAsync(binding, Token);
                Assert.Equal(M1QualificationState.RecoveryBlocked, blocked.State);
                Assert.Equal(1, blocked.DispatchCount);
                Assert.Equal(blocked, await lifecycle.RecoverAsync(binding, Token));
                await Assert.ThrowsAsync<Domain.DomainException>(() =>
                    lifecycle.StartAsync(binding, cancellation: Token));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
