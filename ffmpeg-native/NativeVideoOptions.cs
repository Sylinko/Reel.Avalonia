namespace Reel.Avalonia;

/// <summary>
/// Per-output options for in-process encoding. Callbacks are synchronous and run on the writer worker.
/// </summary>
public sealed class NativeVideoOptions : VideoOptions
{
    /// <summary>Worker count for CPU pixel conversion (1 to 32).</summary>
    public int ScaleThreads { get; set; } = 8;

    /// <summary>Optional hook before avcodec_open2. The pointer is borrowed only during the call.</summary>
    public NativeCodecConfiguration? ConfigureCodec { get; set; }

    /// <summary>Optional hook before the output header. Do not open or replace the file.</summary>
    public NativeMuxerConfiguration? ConfigureMuxer { get; set; }

    internal NativeVideoOptions() { }
}
