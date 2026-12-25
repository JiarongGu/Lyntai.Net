using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Lyntai.Processes;

/// <summary>A started child and every process started under it, held so a run can end them together.
/// <para>On Windows a job object holds them, so one whose own parent has exited is still reached, and the system ends
/// them all if the host process dies first. Elsewhere, and where the job is refused, the tree is what a walk through
/// living parents finds.</para>
/// <para>Disposing ends what is left on Windows, unless <see cref="LeaveRunning"/> was called.</para></summary>
internal sealed class ProcessTree : IDisposable
{
    private readonly Process _root;
    private readonly Job? _job;

    private ProcessTree(Process root, Job? job) => (_root, _job) = (root, job);

    /// <summary>Whether a job object holds the tree; false means <see cref="Kill"/> has only the walk.</summary>
    internal bool IsHeld => _job is not null;

    /// <summary>Hold <paramref name="root"/>, straight after it started: a process it starts before this is not in the
    /// job. Never throws, since a run without a job still has the walk.</summary>
    public static ProcessTree Hold(Process root) => new(root, OperatingSystem.IsWindows() ? Job.Around(root) : null);

    /// <summary>End the child and everything under it. Safe to repeat, and once the child has exited.</summary>
    public void Kill()
    {
        // The walk goes first: it follows parent ids, and ending the job takes away the parents it follows. It is what
        // reaches a process that broke away from the job, or was started before the job held its parent.
        try { _root.Kill(entireProcessTree: true); }
        catch { /* already exited */ }
        if (OperatingSystem.IsWindows()) _job?.End();
    }

    /// <summary>The child ended by itself: what it started and left behind goes on without the run.</summary>
    public void LeaveRunning()
    {
        if (OperatingSystem.IsWindows()) _job?.KeepOnClose();
    }

    public void Dispose() => _job?.Dispose();

    /// <summary>A job object that ends what it holds when its one handle closes, whoever closes it.</summary>
    private sealed class Job() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        // without it, a child that starts a process with CREATE_BREAKAWAY_FROM_JOB is refused the start itself
        private const uint BreakawayOk = 0x800;
        // what Process.Kill gives, so a killed child reads the same whichever ended it
        private const uint KilledExitCode = uint.MaxValue;

        [SupportedOSPlatform("windows")]
        public static Job? Around(Process root)
        {
            var job = CreateJobObjectW(0, 0);
            try
            {
                if (!job.IsInvalid && job.Limit(KillOnJobClose | BreakawayOk) && AssignProcessToJobObject(job, root.SafeHandle))
                    return job;
            }
            catch (InvalidOperationException) { /* no handle to assign */ }
            job.Dispose();
            return null;
        }

        [SupportedOSPlatform("windows")]
        public void End()
        {
            try { TerminateJobObject(this, KilledExitCode); }
            catch (ObjectDisposedException) { /* the run is over, and closing the handle ended it */ }
        }

        [SupportedOSPlatform("windows")]
        public void KeepOnClose() => Limit(BreakawayOk);

        [SupportedOSPlatform("windows")]
        private bool Limit(uint flags)
        {
            var limits = new ExtendedLimits { LimitFlags = flags };
            return SetInformationJobObject(this, ExtendedLimitInformation, in limits, Unsafe.SizeOf<ExtendedLimits>());
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern Job CreateJobObjectW(nint attributes, nint name);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(Job job, int kind, in ExtendedLimits limits, int length);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(Job job, SafeProcessHandle process);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(Job job, uint exitCode);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);

        /// <summary><c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c>, whole because its length is checked; only the flags are set.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass, SchedulingClass;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }
    }
}
