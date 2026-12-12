using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PaddleOcrVL.Desktop.Platforms.Windows;

/// <summary>
/// Ties child processes (llama-server.exe) to a Windows Job Object with KILL_ON_JOB_CLOSE
/// so closing or crashing the desktop app never leaves orphaned background inference processes.
/// </summary>
internal static class ProcessJobTracker
{
    private static readonly nint JobHandle = CreateJob();

    private static nint CreateJob()
    {
        nint handle = NativeMethods.CreateJobObject(nint.Zero, null);
        if (handle == nint.Zero)
        {
            return nint.Zero;
        }

        var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new NativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            }
        };

        uint length = (uint)Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        NativeMethods.SetInformationJobObject(
            handle,
            NativeMethods.JobObjectExtendedLimitInformation,
            ref info,
            length);

        return handle;
    }

    public static void AddProcess(Process process)
    {
        if (JobHandle == nint.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.AssignProcessToJobObject(JobHandle, process.Handle);
        }
        catch
        {
            // Ignore if already in an incompatible nested job on older Windows
        }
    }
}
