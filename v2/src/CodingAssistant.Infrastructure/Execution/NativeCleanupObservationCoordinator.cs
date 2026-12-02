using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Owner-local independent read-only observation. No active removal, persistence,
/// authorization, result delivery or cleanup fence release. Not registered in production.</summary>
internal static class NativeCleanupObservationCoordinator
{
    internal static async Task<NativeCleanupObservation> ObserveAsync(EfNativeEvaluationLedger ledger,
        NativeOwnerLease lease, string attemptId, NativeCleanupObservationPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        var request = await ledger.CaptureCleanupRequestAsync(lease, attemptId, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        var observed = await NativePreviewJob.ObserveCleanupAsync(request, pins, cancellation);
        // Recheck the durable identity and owner lease after external I/O. The next milestone
        // must repeat the exact check inside its confirmation transaction before releasing a fence.
        await ledger.RevalidateCleanupRequestAsync(lease, request, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        NativePreviewJob.RequireDispatchAbsent(request);
        cancellation.ThrowIfCancellationRequested();
        return observed;
    }

    private static void RequirePrivateJournalRoot()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(local) || !System.Text.RegularExpressions.Regex.IsMatch(
                    Path.GetPathRoot(local) ?? "", @"^[A-Za-z]:\\\z"))
            {
                throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
            }

            var root = Path.Combine(local, "CodingAssistant", "pilot-attempts");
            for (DirectoryInfo? current = new DirectoryInfo(root); current is not null; current = current.Parent)
            {
                if (!current.Exists || current.LinkTarget is not null ||
                    (current.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
                }
            }

            // Do not create a missing journal root. Its existence cannot establish cleanup.
            PrivateDataDirectory.Ensure(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
        }
    }
}
