using FFmpeg.AutoGen;

namespace Reel.Avalonia;

/// <summary>
/// Configure an allocated video codec before avcodec_open2. The pointers are borrowed for this
/// call only. Do not retain or free them, change the negotiated frame layout or open the codec.
/// Explicit codec options are applied after this callback.
/// </summary>
public unsafe delegate void NativeCodecConfiguration(AVCodecContext* context, AVCodec* codec);

/// <summary>
/// Configure a muxer after the video stream is added and before opening its output file.
/// The pointer is borrowed for this call only. Reel owns the output IO, streams and trailer.
/// </summary>
public unsafe delegate void NativeMuxerConfiguration(AVFormatContext* context);

/// <summary>
/// A decoder profile with an optional in-process setup hook. Use this with NativeFFmpeg.
/// </summary>
public sealed record NativeDecoder : FFmpegDecoder
{
    /// <summary>
    /// Optional native codec setup. The callback runs on the decoder worker.
    /// </summary>
    public NativeCodecConfiguration? ConfigureCodec { get; init; }

    /// <summary>
    /// Select a decoder by FFmpeg name or use the one matching the stream.
    /// </summary>
    public NativeDecoder(string? name = null) : base(name) { }

    internal override void CheckCli()
    {
        if (ConfigureCodec != null)
        {
            throw new ArgumentException("Use NativeFFmpeg to configure a decoder context.");
        }
    }
}
