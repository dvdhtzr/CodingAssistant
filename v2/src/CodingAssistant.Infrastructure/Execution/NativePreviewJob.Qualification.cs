using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.Win32.SafeHandles;

namespace CodingAssistant.Infrastructure.Execution;

internal sealed partial class NativePreviewJob
{
    // Private owner-to-exact-child channel. No candidate bytes in command line, stdin,
    // environment or a shared file. CurrentUserOnly is not protection against a malicious
    // same-account process; the trusted host additionally checks the exact live process handle.
    private sealed class QualificationPipeHandoff : IDisposable
    {
        private const int MaxBytes = 4 * 1024 * 1024;
        private readonly NamedPipeServerStream _pipe;
        private readonly byte[] _envelope;
        private readonly Func<CancellationToken, Task> _verify;
        private int _sent;

        internal QualificationPipeHandoff(string envelope, Func<CancellationToken, Task> verify)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
            }

            _envelope = new UTF8Encoding(false, true).GetBytes(envelope);
            if (_envelope.Length is < 2 or > MaxBytes)
            {
                throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
            }

            _verify = verify;
            PipeName = "CodingAssistant-Qualification-" + HexId.New();
            _pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            ConnectionPayload = JsonSerializer.Serialize(new { operation = "connect-qualification-owner", pipeName = PipeName });
        }

        internal string PipeName { get; }
        internal string ConnectionPayload { get; }
        internal bool ForeignClientRefused { get; private set; }

        internal async Task SendAsync(SafeFileHandle child, NativePreviewJob owner, CancellationToken cancellation)
        {
            if (Interlocked.Exchange(ref _sent, 1) != 0)
            {
                throw new DomainException(ErrorCode.PilotAdmissionAttemptReused);
            }

            try
            {
                await _pipe.WaitForConnectionAsync(cancellation);
                RequireExactClient(child, owner);
                // Readback immediately before releasing any candidate data.
                await _verify(cancellation);
                cancellation.ThrowIfCancellationRequested();
                RequireExactClient(child, owner);
                var length = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(length, _envelope.Length);
                await _pipe.WriteAsync(length.AsMemory(), cancellation);
                await _pipe.WriteAsync(_envelope.AsMemory(), cancellation);
                await _pipe.FlushAsync(cancellation);
                var acknowledgement = new byte[1];
                await _pipe.ReadExactlyAsync(acknowledgement.AsMemory(), cancellation);
                if (acknowledgement[0] != 1)
                {
                    throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
                }

                // Keep the server alive until the child has completed its ACK write
                // and accepted our final byte. The child owns the successful close.
                RequireExactClient(child, owner);
                await _pipe.WriteAsync(new byte[] { 2 }.AsMemory(), cancellation);
                if (await _pipe.ReadAsync(acknowledgement.AsMemory(), cancellation) != 0)
                {
                    throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
                }
            }
            finally
            {
                _pipe.Dispose();
            }
        }

        private void RequireExactClient(SafeFileHandle child, NativePreviewJob owner)
        {
            // Keep each native predicate independently observable without changing the
            // authorization boundary. No candidate bytes, paths or consent are logged.
            DomainException Refused(string predicate, string detail)
            {
                var error = new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
                error.Data["QualificationOwnershipPredicate"] = predicate;
                error.Data["QualificationOwnershipDetail"] = detail;
                return error;
            }

            var pid = GetProcessId(child);
            if (pid == 0)
            {
                throw Refused("GetProcessId", $"win32={Marshal.GetLastWin32Error()}");
            }

            if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var client))
            {
                throw Refused("GetNamedPipeClientProcessId", $"win32={Marshal.GetLastWin32Error()}");
            }

            if (client != pid)
            {
                ForeignClientRefused = true;
                throw Refused("ExactClientPid", $"expected={pid}; actual={client}");
            }

            var wait = WaitForSingleObject(child, 0);
            if (wait != 258)
            {
                var waitError = Marshal.GetLastWin32Error();
                var exitKnown = GetExitCodeProcess(child, out var exit);
                throw Refused("ChildLiveness", $"wait={wait}; win32={waitError}; exitKnown={exitKnown}; exit={exit}");
            }

            if (!IsProcessInJob(child, owner._handle, out var member))
            {
                throw Refused("IsProcessInJob", $"win32={Marshal.GetLastWin32Error()}");
            }

            if (!member)
            {
                throw Refused("JobMembership", $"child={pid}; member=false");
            }

            int[] members;
            try
            {
                members = owner.Members();
            }
            catch (DomainException)
            {
                throw Refused("JobMemberEnumeration", "Could not confirm exact member list");
            }

            if (!members.SequenceEqual(new[] { checked((int)pid) }))
            {
                // Names are diagnostics only. Never whitelist a name or tolerate an
                // extra member, even if it appears to be a Windows console host.
                var identities = string.Join(",", members.Select(DescribeMember));
                throw Refused("ExactJobMembers", $"expected={pid}; actual={string.Join(",", members)}; images={identities}");
            }
        }

        private static string DescribeMember(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return $"{pid}:{process.ProcessName}";
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return $"{pid}:unavailable";
            }
        }

        public void Dispose() => _pipe.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(SafeFileHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    private static string QualificationEnvironment(NativeQualificationLaunchPins pins)
    {
        var owner = pins.Preflight;
        var inherited = new ProcessStartInfo(owner.NodeExecutable).Environment;
        return PilotPreviewEnvironment.BuildCleanup(inherited, owner.NodeSha256, owner.DockerExecutable,
            owner.DockerSha256, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    // The only no-launch operation accepted by the new bridge. The probe cannot carry
    // candidate data, consume an execution claim or create a dispatch job/container.
    internal static async Task ProbeQualificationOwnerAsync(NativeQualificationLaunchPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        pins.VerifyFiles();
        var challenge = Sha256Hex.Of(HexId.New()).Value;
        using var handoff = new QualificationPipeHandoff(JsonSerializer.Serialize(new
        {
            operation = "probe-qualification-owner",
            challenge,
        }), token =>
        {
            token.ThrowIfCancellationRequested();
            pins.VerifyFiles();
            return Task.CompletedTask;
        });
        var owner = pins.Preflight;
        var raw = await RunAsync(new HostInvocation(owner.NodeExecutable, pins.Script, handoff.ConnectionPayload,
            QualificationEnvironment(pins), pins.VerifyFiles, PilotTransportRequest.ResponseByteLimit,
            TimeSpan.FromSeconds(60), Handoff: handoff), cancellation);
        using var json = JsonDocument.Parse(raw);
        var response = json.RootElement;
        if (response.EnumerateObject().Count() != 3 ||
            response.GetProperty("status").GetString() != "QUALIFICATION_OWNER_HANDOFF_PROBED" ||
            response.GetProperty("challenge").GetString() != challenge ||
            response.GetProperty("executionEnabled").ValueKind != JsonValueKind.False)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }
    }

    // Model-free negative control. Occupy the private pipe from the host itself before
    // starting the probe child. The exact client-PID check must refuse even this same-user
    // connection without releasing the challenge bytes.
    internal static async Task ProbeQualificationForeignClientRefusedAsync(NativeQualificationLaunchPins pins,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        pins.VerifyFiles();
        var released = false;
        using var handoff = new QualificationPipeHandoff(JsonSerializer.Serialize(new
        {
            operation = "probe-qualification-owner",
            challenge = Sha256Hex.Of(HexId.New()).Value,
        }), token =>
        {
            token.ThrowIfCancellationRequested();
            released = true;
            return Task.CompletedTask;
        });
        using var foreign = new NamedPipeClientStream(".", handoff.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await foreign.ConnectAsync(cancellation);
        var owner = pins.Preflight;
        try
        {
            _ = await RunAsync(new HostInvocation(owner.NodeExecutable, pins.Script, handoff.ConnectionPayload,
                QualificationEnvironment(pins), pins.VerifyFiles, PilotTransportRequest.ResponseByteLimit,
                TimeSpan.FromSeconds(60), Handoff: handoff), cancellation);
        }
        catch (DomainException error) when (error.Error == ErrorCode.PilotJobOwnershipUnconfirmed && handoff.ForeignClientRefused && !released)
        {
            // The verification callback was never entered; no owner bytes were released.
            return;
        }

        throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
    }

    // Full read-only reconstruction through the exact dispatch bridge before executable
    // consent. No claim, launch operation, cleanup mutation or candidate execution.
    internal static async Task ProbeQualificationTransportAsync(EfNativeEvaluationLedger ledger, NativeOwnerLease lease,
        NativeQualificationLaunchPins pins, PilotNativePreviewCoordinator.PreparedEvidence pilot, CancellationToken cancellation)
    {
        await ledger.RequireNativeOwnerLeaseAsync(lease, cancellation);
        pins.VerifyFiles();
        pilot.Request.VerifyFiles();
        var envelope = JsonSerializer.Serialize(new
        {
            operation = "probe-qualification-transport",
            requestSha256 = pilot.Request.PayloadSha256,
            request = pilot.Request.Payload,
            descriptor = pilot.Preview.DescriptorJson,
        });
        using var handoff = new QualificationPipeHandoff(envelope, async token =>
        {
            await ledger.RequireNativeOwnerLeaseAsync(lease, token);
            pins.VerifyFiles();
            pilot.Request.VerifyFiles();
        });
        var owner = pins.Preflight;
        var raw = await RunAsync(new HostInvocation(owner.NodeExecutable, pins.Script, handoff.ConnectionPayload,
            QualificationEnvironment(pins), pins.VerifyFiles, PilotTransportRequest.ResponseByteLimit,
            TimeSpan.FromSeconds(120), Handoff: handoff), cancellation);
        using var json = JsonDocument.Parse(raw);
        var response = json.RootElement;
        if (response.EnumerateObject().Count() != 4 ||
            response.GetProperty("status").GetString() != "QUALIFICATION_TRANSPORT_PROBED" ||
            response.GetProperty("requestSha256").GetString() != pilot.Request.PayloadSha256 ||
            response.GetProperty("descriptorSha256").GetString() != pilot.Preview.DescriptorSha256 ||
            response.GetProperty("executionEnabled").ValueKind != JsonValueKind.False)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }

        await ledger.RequireNativeOwnerLeaseAsync(lease, cancellation);
        pins.VerifyFiles();
        pilot.Request.VerifyFiles();
    }

    // This is the sole actual qualification dispatch factory. A rehearsal receipt is a
    // different type and cannot be used here. The owner retains the original lease.
    internal static async Task<NativeQualificationObservation> DispatchQualificationAsync(EfNativeEvaluationLedger ledger,
        NativeOwnerLease lease, NativeQualificationExecutionPlan plan, NativeQualificationDispatchClaim claim,
        NativeQualificationLaunchPins pins, PilotNativePreviewCoordinator.PreparedEvidence pilot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        claim.Consume();
        var obligation = claim.Obligation;
        var receipt = claim.Receipt;
        await ledger.VerifyQualificationExecutionAsync(lease, plan, receipt, obligation, pins, pilot, cancellation);
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var cleanup = NativeCleanupObservationRequest.Create(obligation);
        RequireDispatchAbsent(cleanup);
        RequireRecoveryAbsent(cleanup);
        var envelope = JsonSerializer.Serialize(new
        {
            operation = "execute-qualification-only",
            executionPlanSha256 = plan.ExecutionPlanSha256,
            claimReceiptSha256 = receipt.ReceiptSha256,
            requestSha256 = pilot.Request.PayloadSha256,
            request = pilot.Request.Payload,
            descriptor = pilot.Preview.DescriptorJson,
        });
        using var handoff = new QualificationPipeHandoff(envelope, token =>
            ledger.VerifyQualificationExecutionAsync(lease, plan, receipt, obligation, pins, pilot, token));
        var owner = pins.Preflight;
        var raw = await RunAsync(new HostInvocation(owner.NodeExecutable, pins.Script, handoff.ConnectionPayload,
            QualificationEnvironment(pins), pins.VerifyFiles, PilotTransportRequest.ResponseByteLimit,
            TimeSpan.FromSeconds(180), obligation.JobName, handoff), cancellation);
        RequireDispatchAbsent(cleanup);
        RequireRecoveryAbsent(cleanup);
        return NativeQualificationObservation.Validate(plan, receipt, raw);
    }
}
