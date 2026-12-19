using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Owner-local cleanup-only recovery, independent observation and confirmation.
/// No authorization or result delivery. Not registered in production.</summary>
internal static class NativeCleanupObservationCoordinator
{
    internal static async Task<NativeCleanupReceipt> ConfirmAsync(EfNativeEvaluationLedger ledger,
        string attemptId, NativeCleanupObservationPins pins, CancellationToken cancellation)
    {
        using var lease = await ledger.AcquireNativeOwnerLeaseAsync(cancellation);
        var request = await ledger.CaptureCleanupRequestAsync(lease, attemptId, cancellation);
        var observed = await ObserveAsync(ledger, lease, attemptId, pins, cancellation);
        await ledger.RevalidateCleanupRequestAsync(lease, request, cancellation);
        RequirePrivateJournalRoot();
        return await ledger.CommitCleanupConfirmationAsync(lease, request, observed, pins, cancellation);
    }

    internal static async Task<NativeCleanupReceipt> RecoverAndConfirmAsync(EfNativeEvaluationLedger ledger,
        string attemptId, NativeActiveCleanupPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        using var lease = await ledger.AcquireNativeOwnerLeaseAsync(cancellation);
        var request = await ledger.CaptureCleanupRequestAsync(lease, attemptId, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        var active = NativeActiveCleanupRequest.Create(request);
        var outcome = await NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, cancellation);

        // Never use the mutating subprocess's output as confirmation. A separate
        // pinned read-only subprocess must observe the same exact container and journal.
        await ledger.RevalidateCleanupRequestAsync(lease, request, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        var observed = await ObserveAsync(ledger, lease, attemptId, pins.Observer, cancellation);
        outcome.RequireIndependentAgreement(observed);
        await ledger.RevalidateCleanupRequestAsync(lease, request, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        return await ledger.CommitCleanupConfirmationAsync(lease, request, observed, pins.Observer, cancellation);
    }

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
        // Recheck the durable identity and owner lease after external I/O. Confirmation
        // repeats the exact check inside its write transaction before releasing a fence.
        await ledger.RevalidateCleanupRequestAsync(lease, request, cancellation);
        RequirePrivateJournalRoot();
        pins.VerifyFiles();
        NativePreviewJob.RequireDispatchAbsent(request);
        NativePreviewJob.RequireRecoveryAbsent(request);
        cancellation.ThrowIfCancellationRequested();
        return observed;
    }

    internal static void RequirePrivateJournalRoot()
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
