using Avalonia.Media;

namespace Reel.Avalonia;

/// <summary>
/// Record and review videos in process with FFmpeg.AutoGen and a host-supplied FFmpeg 7.1 runtime.
/// </summary>
public static partial class NativeFFmpeg
{
    /// <summary>
    /// Create a silent constant-rate MP4 without a CLI process. The destination is
    /// published only after a successful flush. Odd dimensions are padded at the right and bottom.
    /// </summary>
    /// <param name="path">A fresh .mp4 destination. The timeline is a sibling .reel.json.</param>
    /// <param name="encoder">Per-take codec profile. Defaults to libx264 CRF 16. No automatic fallback.</param>
    /// <param name="background">Opaque matte behind transparent pixels and padding. Defaults to black.</param>
    /// <param name="scaleThreads">CPU workers for the BT.709 conversion (1–32). Unused for direct RGBA.</param>
    public static IFrameOutput Mp4(string path, FFmpegEncoder? encoder = null, Color? background = null, int scaleThreads = 8)
    {
        var settings = VideoSettings.Mp4(path, encoder ?? FFmpegEncoder.X264(), background);
        return Create(path, settings, scaleThreads, null, null);
    }

    /// <summary>
    /// Configure a constant-rate video file. The callback runs once before recording starts.
    /// </summary>
    public static IFrameOutput Video(string path, Action<NativeVideoOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new NativeVideoOptions();
        configure(options);
        return Create(path, new VideoSettings(path, options), options.ScaleThreads, options.ConfigureCodec, options.ConfigureMuxer);
    }

    private static NativeOutput Create(
        string path, VideoSettings settings, int scaleThreads, NativeCodecConfiguration? codec, NativeMuxerConfiguration? muxer)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scaleThreads, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scaleThreads, 32);
        return new NativeOutput(path, settings, scaleThreads, codec, muxer);
    }

    private sealed class NativeOutput(
        string path, VideoSettings settings, int scaleThreads, NativeCodecConfiguration? codec, NativeMuxerConfiguration? muxer)
        : VideoFileOutput(path, settings.PreserveAlpha ? null : settings.Background, settings.PadToEven)
    {
        private NativeEncoder? _writer;

        protected override ValueTask WriteFrameAsync(ReadOnlyMemory<byte> pixels, int index, CancellationToken token)
        {
            // Reel serializes writes on its worker. No pin or borrowed pixels survive this call.
            _writer ??= new NativeEncoder(Temporary, CodedSize.Width, CodedSize.Height, Fps, scaleThreads, settings, codec, muxer);
            token.ThrowIfCancellationRequested();
            _writer.Write(pixels, index);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask FinishAsync(CancellationToken token)
        {
            var writer = _writer ?? throw new InvalidOperationException("Missing FFmpeg encoder.");
            // Completion can be called on the UI thread. Never detach an in-flight
            // native flush on cancellation: disposal must wait for it to finish.
            return new ValueTask(Task.Run(writer.Complete, token));
        }

        protected override ValueTask CloseAsync()
        {
            _writer?.Dispose();
            _writer = null;
            return ValueTask.CompletedTask;
        }
    }
}
