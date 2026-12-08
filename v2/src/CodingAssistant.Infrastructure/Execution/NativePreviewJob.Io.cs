using System.Diagnostics;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.Win32.SafeHandles;

namespace CodingAssistant.Infrastructure.Execution;

internal sealed partial class NativePreviewJob
{
    private sealed class PipePair : IDisposable
    {
        internal SafeFileHandle Read { get; }
        internal SafeFileHandle Write { get; }

        internal PipePair(bool childReads)
        {
            var attributes = new SecurityAttributes
            {
                Length = System.Runtime.InteropServices.Marshal.SizeOf<SecurityAttributes>(),
                Inherit = 1,
            };
            if (!CreatePipe(out var read, out var write, ref attributes, 0))
            {
                read?.Dispose();
                write?.Dispose();
                throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
            }

            Read = read;
            Write = write;
            if (!SetHandleInformation(childReads ? Write : Read, HandleInherit, 0))
            {
                Dispose();
                throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
            }
        }

        public void Dispose()
        {
            Read.Dispose();
            Write.Dispose();
        }
    }

    // Only the closed host-operation factories can create an invocation. No arbitrary command/flags
    // or generic process execution API is exposed even to the other infrastructure modules.
    private sealed record HostInvocation(string NodeExecutable, string Script, string Payload,
        string Environment, Action VerifyFiles, int ResponseLimit, TimeSpan Deadline, string? JobName = null,
        QualificationPipeHandoff? Handoff = null);

    // Same suspended-process ownership and bounded pipes as the existing fixed preview.
    // This bridge queries local Docker metadata only; never dispatches generated source.
    internal static Task<string> EvaluatePlanAsync(NativeEvaluationBinderRequest request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var inherited = new ProcessStartInfo(request.NodeExecutable).Environment;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var environment = PilotPreviewEnvironment.BuildCleanup(inherited, request.NodeSha256, request.DockerExecutable,
            request.DockerSha256, localAppData);
        return RunAsync(new HostInvocation(request.NodeExecutable, request.Script, request.Payload,
            environment, request.VerifyFiles, PilotTransportRequest.ResponseByteLimit, TimeSpan.FromSeconds(60)), cancellation);
    }

    internal static Task<string> PreviewAsync(PilotTransportRequest request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        var inherited = new ProcessStartInfo(request.NodeExecutable).Environment;
        var environment = PilotPreviewEnvironment.Build(inherited, request.NodeSha256, request.DockerExecutable, request.DockerSha256);
        return RunAsync(new HostInvocation(request.NodeExecutable, request.Script, request.Payload,
            environment, request.VerifyFiles, PilotTransportRequest.ResponseByteLimit, TimeSpan.FromSeconds(60)), cancellation);
    }

    internal static async Task<NativeCleanupObservation> ObserveCleanupAsync(NativeCleanupObservationRequest request,
        NativeCleanupObservationPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        RequireDispatchAbsent(request);
        RequireRecoveryAbsent(request);
        var inherited = new ProcessStartInfo(pins.NodeExecutable).Environment;
        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var environment = PilotPreviewEnvironment.BuildCleanup(inherited, pins.NodeSha256, pins.DockerExecutable,
            pins.DockerSha256, localAppData);
        var raw = await RunAsync(new HostInvocation(pins.NodeExecutable, pins.Script, request.Payload,
            environment, pins.VerifyFiles, NativeCleanupObservationRequest.ByteLimit, TimeSpan.FromSeconds(90)), cancellation);
        RequireDispatchAbsent(request);
        RequireRecoveryAbsent(request);
        cancellation.ThrowIfCancellationRequested();
        return request.Validate(raw);
    }

    internal static async Task<string> ObserveMissingJournalAsync(NativeDispatchObligation obligation,
        NativeMissingJournalPins pins, CancellationToken cancellation)
    {
        var request = NativeCleanupObservationRequest.Create(obligation);
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        RequireDispatchAbsent(request);
        RequireRecoveryAbsent(request);
        pins.VerifyFiles();
        var observer = pins.Observer;
        var inherited = new ProcessStartInfo(observer.NodeExecutable).Environment;
        var environment = PilotPreviewEnvironment.BuildCleanup(inherited, observer.NodeSha256, observer.DockerExecutable,
            observer.DockerSha256, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var raw = await RunAsync(new HostInvocation(observer.NodeExecutable, pins.Script, NativeMissingJournalRequest.Payload(obligation),
            environment, pins.VerifyFiles, NativeCleanupObservationRequest.ByteLimit, TimeSpan.FromSeconds(90)), cancellation);
        RequireDispatchAbsent(request);
        RequireRecoveryAbsent(request);
        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        NativeMissingJournalRequest.Validate(obligation, raw);
        return raw;
    }

    // The active bridge is cleanup-only and cannot supply a receipt. A durable terminal
    // preflight under the caller's lease is mandatory even when invoking this transport directly.
    internal static async Task<NativeActiveCleanupOutcome> RecoverCleanupAsync(EfNativeEvaluationLedger ledger,
        NativeOwnerLease lease, NativeActiveCleanupRequest request, NativeActiveCleanupPins pins, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var observation = request.ObservationRequest;
        await ledger.RevalidateCleanupRequestAsync(lease, observation, cancellation);
        RequireDispatchAbsent(observation);
        RequireRecoveryAbsent(observation);
        pins.VerifyFiles();
        var observer = pins.Observer;
        var inherited = new ProcessStartInfo(observer.NodeExecutable).Environment;
        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var environment = PilotPreviewEnvironment.BuildCleanup(inherited, observer.NodeSha256, observer.DockerExecutable,
            observer.DockerSha256, localAppData);
        var raw = await RunAsync(new HostInvocation(observer.NodeExecutable, pins.Script, request.Payload,
            environment, pins.VerifyFiles, NativeCleanupObservationRequest.ByteLimit, TimeSpan.FromSeconds(90), request.JobName),
            cancellation);
        RequireDispatchAbsent(observation);
        RequireRecoveryAbsent(observation);
        await ledger.RevalidateCleanupRequestAsync(lease, observation, cancellation);
        pins.VerifyFiles();
        cancellation.ThrowIfCancellationRequested();
        return request.Validate(raw);
    }

    private static async Task<string> RunAsync(HostInvocation request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        request.VerifyFiles();
        var payload = PilotPreviewIo.Encode(request.Payload);
        using var deadline = new CancellationTokenSource(request.Deadline);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        var token = linked.Token;
        var name = request.JobName ?? NewName();
        try
        {
            string raw;
            using (var job = CreateCore(name))
            {
                raw = await job.InvokeAsync(request, payload, request.Environment, token);
            }

            if (ExistsCore(name))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            token.ThrowIfCancellationRequested();
            return raw;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new DomainException(ErrorCode.EvaluationBinderTimeout);
        }
        catch (IOException)
        {
            throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
        }
    }

    private async Task<string> InvokeAsync(HostInvocation request, byte[] payload, string environment,
        CancellationToken cancellation)
    {
        using var input = new PipePair(true);
        using var output = new PipePair(false);
        using var error = new PipePair(false);
        SafeFileHandle? child = null;
        using var handoffCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task? all = null;
        try
        {
            var started = Start(request, input.Read, output.Write, error.Write, environment, cancellation);
            child = started;
            // Close the owner's copies of the three child ends, otherwise EOF may never arrive.
            input.Read.Dispose();
            output.Write.Dispose();
            error.Write.Dispose();

            // Anonymous pipes are synchronous; dedicated workers prevent a blocked pipe from
            // starving the exit waiter or another stream. Never await one stream before draining the others.
            var stdout = Worker(() => DrainPipe(output.Read, request.ResponseLimit));
            var stderr = Worker(() => DrainPipe(error.Read, PilotTransportRequest.ErrorByteLimit));
            var write = Worker(() =>
            {
                using var stream = new FileStream(input.Write, FileAccess.Write, 4096, isAsync: false);
                stream.Write(payload);
                return true;
            });
            var exit = Worker(() => WaitExit(started, cancellation));
            Task[] workers = request.Handoff is null
                ? [stdout, stderr, write, exit]
                : [stdout, stderr, write, exit, request.Handoff.SendAsync(started, this, handoffCancellation.Token)];
            all = Task.WhenAll(workers);
            await PilotPreviewIo.WaitWorkersAsync(workers, cancellation);
            await all;
            ConfirmEmpty();
            cancellation.ThrowIfCancellationRequested();
            request.VerifyFiles();
            cancellation.ThrowIfCancellationRequested();
            return PilotPreviewIo.Decode(await exit, await stdout, await stderr);
        }
        catch
        {
            handoffCancellation.Cancel();
            // A terminated job is not proof of Docker/container cleanup. Never return a response
            // from this branch. Closing the owner handle remains the kill-on-close fallback.
            try
            {
                TerminateAndConfirm();
            }
            catch
            {
                // If termination/query fails, close the owning handle before joining pipe workers.
                // This is a fallback, not confirmation of termination.
                Dispose();
                throw;
            }
            finally
            {
                if (all is not null)
                {
                    try
                    {
                        await all.WaitAsync(TimeSpan.FromSeconds(15));
                    }
                    catch (TimeoutException)
                    {
                        _ = all.ContinueWith(completed => _ = completed.Exception, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                        throw new DomainException(ErrorCode.PilotJobIoUnconfirmed);
                    }
                    catch
                    {
                        // Worker errors are already blocked; observe them before disposing handles.
                    }
                }
            }

            throw;
        }
        finally
        {
            child?.Dispose();
        }
    }

    private static Task<T> Worker<T>(Func<T> action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static byte[] DrainPipe(SafeFileHandle handle, int limit)
    {
        using var stream = new FileStream(handle, FileAccess.Read, 4096, isAsync: false);
        return PilotPreviewIo.Drain(stream, limit);
    }
}
