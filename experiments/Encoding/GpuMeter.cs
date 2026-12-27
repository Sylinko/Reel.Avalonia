using System.Runtime.InteropServices;

namespace Reel.Avalonia.Experiments.Encoding;

// NVML device 0, whole board. This includes other applications, not just the
// encoder. Report a sampled change from the pre-take baseline, not process VRAM.
internal sealed partial class GpuMeter : IDisposable
{
    private readonly nint _device;
    private bool _isDisposed;

    public GpuMeter()
    {
        Check(Initialize(), "nvmlInit_v2");
        try
        {
            Check(GetDevice(0, out _device), "nvmlDeviceGetHandleByIndex_v2");
        }
        catch
        {
            Shutdown();
            throw;
        }
    }

    public unsafe int ReadUsedMiB()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        // NVML_STRUCT_VERSION encodes the ABI revision in the high byte.
        var memory = new MemoryV2 { Version = (2u << 24) | (uint)sizeof(MemoryV2) };
        Check(GetMemory(_device, ref memory), "nvmlDeviceGetMemoryInfo_v2");
        return checked((int)(memory.Used >> 20));
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Check(Shutdown(), "nvmlShutdown");
    }

    private static void Check(int status, string function)
    {
        if (status != 0) throw new InvalidOperationException($"{function} returned NVML error {status}.");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    private static partial int Initialize();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static partial int GetDevice(uint index, out nint device);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo_v2")]
    private static partial int GetMemory(nint device, ref MemoryV2 memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    private static partial int Shutdown();

    // nvmlMemory_v2_t: uint32 version followed by four aligned uint64 byte counts.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryV2
    {
        public uint Version;
        public ulong Total;
        public ulong Reserved;
        public ulong Free;
        public ulong Used;
    }
}
