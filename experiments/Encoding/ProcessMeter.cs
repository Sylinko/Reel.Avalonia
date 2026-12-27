using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Reel.Avalonia.Experiments.Encoding;

// One private job per benchmark process. No limits; membership lasts until process exit.
// Subtract two readings so CLI runs include the encoder even after its process has exited.
internal sealed partial class ProcessMeter : IDisposable
{
    private const int JobObjectBasicAccountingInformation = 1;
    private readonly SafeFileHandle _job;

    public ProcessMeter()
    {
        using var process = Process.GetCurrentProcess();
        _job = CreateJobObjectW(0, 0);
        if (_job.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot create the CPU accounting job.");
        if (AssignProcessToJobObject(_job, process.SafeHandle) != 0) return;

        var error = Marshal.GetLastPInvokeError();
        _job.Dispose();
        throw new Win32Exception(error, $"Cannot join the CPU accounting job (Win32 {error}). Run outside a restrictive host job.");
    }

    public unsafe long ReadCpuTicks()
    {
        if (QueryInformationJobObject(_job, JobObjectBasicAccountingInformation, out var totals, sizeof(Accounting), 0) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot read job CPU totals.");
        }
        return totals.UserTicks + totals.KernelTicks;
    }

    public void Dispose() => _job.Dispose();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObjectW(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting data, int size, nint returned);

    // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION: four LARGE_INTEGERs and four DWORDs.
    // Only the first two are cumulative times, in the same 100 ns units as TimeSpan.
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    private struct Accounting
    {
        public long UserTicks;
        public long KernelTicks;
    }
}
