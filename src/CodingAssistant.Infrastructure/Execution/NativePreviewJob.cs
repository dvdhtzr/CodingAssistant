using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using Microsoft.Win32.SafeHandles;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Exclusively owned fixed host-operation job. No generated dispatch or general command authority.
/// The child is created suspended in the job, and resumed only after independent membership checks.</summary>
internal sealed partial class NativePreviewJob : IDisposable
{
    private static readonly Regex NamePattern = new(@"\ALocal\\CodingAssistant-PilotPreview-[a-f0-9]{32}\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex RecoveryNamePattern = new(@"\ALocal\\CodingAssistant-PilotRecovery-[a-f0-9]{32}\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex DispatchNamePattern = new(@"\ALocal\\CodingAssistant-Pilot-[a-f0-9]{32}\z",
        RegexOptions.CultureInvariant);
    private readonly SafeFileHandle _handle;
    private readonly string _name;
    private bool _started;

    private NativePreviewJob(SafeFileHandle handle, string name)
    {
        _handle = handle;
        _name = name;
    }

    internal static string NewName() => @"Local\CodingAssistant-PilotPreview-" + HexId.New();

    internal static bool IsName(string name) => NamePattern.IsMatch(name);

    internal static NativePreviewJob Create(string name)
    {
        RequireWindowsName(name);
        return CreateCore(name);
    }

    private static NativePreviewJob CreateCore(string name)
    {
        RequireHostOperationName(name);
        var handle = CreateJobObjectW(IntPtr.Zero, name);
        var error = Marshal.GetLastWin32Error();
        if (handle.IsInvalid || error == 183)
        {
            handle.Dispose();
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        try
        {
            var limits = new ExtendedLimitInformation
            {
                Basic = new BasicLimitInformation { LimitFlags = KillOnClose },
            };
            if (!SetInformationJobObject(handle, ExtendedLimits, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            return new NativePreviewJob(handle, name);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void RequireWindowsName(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (!IsName(name))
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }
    }

    private static void RequireHostOperationName(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (!IsName(name) && !RecoveryNamePattern.IsMatch(name) && !DispatchNamePattern.IsMatch(name))
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }
    }

    internal static int[] Inspect(string name)
    {
        RequireWindowsName(name);
        return InspectCore(name);
    }

    private static int[] InspectCore(string name)
    {
        RequireHostOperationName(name);
        using var observer = OpenJobObjectW(JobQuery, false, name);
        if (observer.IsInvalid)
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        return ReadMembers(observer);
    }

    internal static bool Exists(string name)
    {
        RequireWindowsName(name);
        return ExistsCore(name);
    }

    private static bool ExistsCore(string name)
    {
        RequireHostOperationName(name);
        using var observer = OpenJobObjectW(JobQuery, false, name);
        if (!observer.IsInvalid)
        {
            return true;
        }

        if (Marshal.GetLastWin32Error() != 2)
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        return false;
    }

    // A live or inaccessible dispatch job is not cleanup evidence. Even an empty
    // existing object blocks: only ERROR_FILE_NOT_FOUND establishes name absence.
    internal static void RequireDispatchAbsent(NativeCleanupObservationRequest request)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        using var observer = OpenJobObjectW(JobQuery, false, request.JobName);
        if (!observer.IsInvalid || Marshal.GetLastWin32Error() != 2)
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }
    }

    internal static void RequireRecoveryAbsent(NativeCleanupObservationRequest request)
    {
        if (ExistsCore(NativeActiveCleanupRequest.Create(request).JobName))
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }
    }

    // Absence only, never recovery or a launch. Exact names are derived from
    // the permanent predecessor reservation, not caller-provided process names.
    internal static void RequirePrelaunchJobsAbsent(string attemptId)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (ExistsCore(NativeDispatchObligation.JobNameFor(attemptId)) ||
            ExistsCore(@"Local\CodingAssistant-PilotRecovery-" + HexId.Require(attemptId)))
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }
    }

    internal int[] Members() => ReadMembers(_handle);

    private static int[] ReadMembers(SafeFileHandle handle)
    {
        const int max = 128;
        var size = 8 + max * IntPtr.Size;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(handle, ProcessIdList, memory, (uint)size, out _))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            var assigned = Marshal.ReadInt32(memory);
            var count = Marshal.ReadInt32(memory, 4);
            if (count < 0 || count > max || assigned != count)
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            return Enumerable.Range(0, count)
                .Select(i => checked((int)Marshal.ReadIntPtr(memory, 8 + i * IntPtr.Size).ToInt64())).ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    // No raw executable, script, flag or command supplied by a caller. The request is constructed
    // only by the private pinned host-operation invocation factories.
    private SafeFileHandle Start(HostInvocation request, SafeFileHandle input, SafeFileHandle output,
        SafeFileHandle error, string environment, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_started || Members().Length != 0)
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        _started = true;
        request.VerifyFiles();
        if (request.NodeExecutable.Contains('"') || request.Script.Contains('"'))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        var size = IntPtr.Zero;
        _ = InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
        if (size.ToInt64() is <= 0 or > 65536)
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        var list = IntPtr.Zero;
        var jobValue = IntPtr.Zero;
        var handles = IntPtr.Zero;
        var block = IntPtr.Zero;
        var initialized = false;
        var addedRef = false;
        try
        {
            list = Marshal.AllocHGlobal(size);
            jobValue = Marshal.AllocHGlobal(IntPtr.Size);
            handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
            block = Marshal.StringToHGlobalUni(environment);
            if (!InitializeProcThreadAttributeList(list, 2, 0, ref size))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            initialized = true;
            _handle.DangerousAddRef(ref addedRef);
            Marshal.WriteIntPtr(jobValue, _handle.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 0, input.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, output.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, error.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(list, 0, JobListAttribute, jobValue, new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero) ||
                !UpdateProcThreadAttribute(list, 0, HandleListAttribute, handles, new IntPtr(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            var startup = new StartupInfoEx
            {
                Startup = new StartupInfo
                {
                    Size = Marshal.SizeOf<StartupInfoEx>(),
                    Flags = UseStdHandles,
                    StdInput = input.DangerousGetHandle(),
                    StdOutput = output.DangerousGetHandle(),
                    StdError = error.DangerousGetHandle(),
                },
                Attributes = list,
            };
            var command = new StringBuilder($"\"{request.NodeExecutable}\" \"{request.Script}\" --stdin");
            cancellation.ThrowIfCancellationRequested();
            // A hidden console can still acquire a Windows console-host process after
            // resume. The owner-pipe bridge needs no console at all: its three standard
            // handles are explicitly inherited pipes. DETACHED_PROCESS does NOT break
            // Job Object association; never use CREATE_BREAKAWAY_FROM_JOB.
            var consoleMode = request.Handoff is null ? CreateNoWindow : DetachedProcess;
            if (!CreateProcessW(request.NodeExecutable, command, IntPtr.Zero, IntPtr.Zero, true,
                    ExtendedStartup | consoleMode | CreateSuspended | UnicodeEnvironment, block,
                    Path.GetDirectoryName(request.Script), ref startup, out var process))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            using var thread = new SafeFileHandle(process.Thread, true);
            var child = new SafeFileHandle(process.Process, true);
            try
            {
                // The query handle is closed before resume, so it never prolongs the job lifetime.
                using (var observer = OpenJobObjectW(JobQuery, false, _name))
                {
                    if (observer.IsInvalid || !IsProcessInJob(child, observer, out var member) || !member ||
                        !ReadMembers(observer).SequenceEqual(new[] { checked((int)process.ProcessId) }))
                    {
                        throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
                    }
                }

                cancellation.ThrowIfCancellationRequested();
                if (ResumeThread(thread) != 1)
                {
                    throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
                }

                return child;
            }
            catch
            {
                // A failed ownership check must also kill the exact suspended child, even if
                // job membership could not be confirmed. Never rely on a PID lookup.
                try
                {
                    if (WaitForSingleObject(child, 0) != 0 &&
                        (!TerminateProcess(child, 2) || WaitForSingleObject(child, 15000) != 0))
                    {
                        throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
                    }
                }
                finally
                {
                    child.Dispose();
                }

                throw;
            }
        }
        finally
        {
            if (initialized)
            {
                DeleteProcThreadAttributeList(list);
            }

            Marshal.FreeHGlobal(block);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(jobValue);
            Marshal.FreeHGlobal(list);
            if (addedRef)
            {
                _handle.DangerousRelease();
            }
        }
    }

    internal static int WaitExit(SafeFileHandle child, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var wait = WaitForSingleObject(child, 50);
            if (wait == 258)
            {
                continue;
            }

            if (wait != 0 || !GetExitCodeProcess(child, out var exit))
            {
                throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
            }

            return unchecked((int)exit);
        }
    }

    internal void ConfirmEmpty()
    {
        var watch = Stopwatch.StartNew();
        do
        {
            if (Members().Length == 0 && InspectCore(_name).Length == 0)
            {
                return;
            }

            Thread.Sleep(50);
        }
        while (watch.Elapsed < TimeSpan.FromSeconds(15));

        throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
    }

    internal void TerminateAndConfirm()
    {
        if (Members().Length != 0 && !TerminateJobObject(_handle, 2))
        {
            throw new DomainException(ErrorCode.PilotJobOwnershipUnconfirmed);
        }

        ConfirmEmpty();
    }

    public void Dispose() => _handle.Dispose();
}
