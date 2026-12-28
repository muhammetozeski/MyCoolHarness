#if WINDOWS
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Assigns spawned child process IDs to a Win32 job object configured with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>.</summary>
public static unsafe class ProcessJobTracker
{
    const bool IsLogEnabled = true;

    static readonly Lock SyncLock = new();
    static HANDLE JobHandle;
    static bool Disposed;

    /// <summary>Opens the target process and attaches it to the shared kill-on-close job object.</summary>
    /// <param name="pid">Operating system process identifier of the child process.</param>
    /// <returns>True when the process was assigned to the job object; otherwise false.</returns>
    public static bool TryRegisterProcess(int pid)
    {
        if (pid <= 0)
        {
            Log($"[ProcessJobTracker] Ignored invalid PID {pid}.", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        HANDLE job = EnsureJobObject();
        if (job.IsNull)
        {
            return false;
        }

        HANDLE processHandle = PInvoke.OpenProcess(
            PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA | PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE,
            false,
            (uint)pid);
        if (processHandle.IsNull)
        {
            int error = Marshal.GetLastWin32Error();
            Log($"[ProcessJobTracker] OpenProcess failed for PID {pid} (Win32 error {error}).", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        try
        {
            if (!PInvoke.AssignProcessToJobObject(job, processHandle))
            {
                int error = Marshal.GetLastWin32Error();
                Log($"[ProcessJobTracker] AssignProcessToJobObject failed for PID {pid} (Win32 error {error}).", LogLevel.Warning, isRun: IsLogEnabled);
                return false;
            }

            Log($"[ProcessJobTracker] Attached PID {pid} to kill-on-close job object.", isRun: IsLogEnabled);
            return true;
        }
        finally
        {
            PInvoke.CloseHandle(processHandle);
        }
    }

    /// <summary>Closes the job object handle so Windows terminates every attached child process.</summary>
    public static void Dispose()
    {
        HANDLE handleToClose;
        lock (SyncLock)
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            handleToClose = JobHandle;
            JobHandle = HANDLE.Null;
        }

        if (!handleToClose.IsNull)
        {
            PInvoke.CloseHandle(handleToClose);
            Log("[ProcessJobTracker] Closed job object handle; attached child processes terminated.", isRun: IsLogEnabled);
        }
    }

    static HANDLE EnsureJobObject()
    {
        lock (SyncLock)
        {
            if (Disposed)
            {
                return HANDLE.Null;
            }

            if (!JobHandle.IsNull)
            {
                return JobHandle;
            }

            SECURITY_ATTRIBUTES* attributes = null;
            PCWSTR jobName = default;
            HANDLE created = PInvoke.CreateJobObject(attributes, jobName);
            if (created.IsNull)
            {
                int error = Marshal.GetLastWin32Error();
                Log($"[ProcessJobTracker] CreateJobObject failed (Win32 error {error}).", LogLevel.Error, isRun: IsLogEnabled);
                return HANDLE.Null;
            }

            JOBOBJECT_EXTENDED_LIMIT_INFORMATION limitInfo = new();
            limitInfo.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!PInvoke.SetInformationJobObject(
                created,
                JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation,
                &limitInfo,
                (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
            {
                int error = Marshal.GetLastWin32Error();
                Log($"[ProcessJobTracker] SetInformationJobObject failed (Win32 error {error}).", LogLevel.Error, isRun: IsLogEnabled);
                PInvoke.CloseHandle(created);
                return HANDLE.Null;
            }

            JobHandle = created;
            Log("[ProcessJobTracker] Created kill-on-close Win32 job object.", isRun: IsLogEnabled);
            return JobHandle;
        }
    }
}
#endif
