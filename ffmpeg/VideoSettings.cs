using Avalonia.Media;

namespace Reel.Avalonia;

// Never retain a caller's mutable builder after the synchronous configuration callback.
internal sealed class VideoSettings
{
    public string Container { get; }
    public FFmpegEncoder Encoder { get; }
    public string PixelFormat { get; }
    public string Matrix { get; }
    public bool FullRange { get; }
    public bool PreserveAlpha { get; }
    public bool PadToEven { get; }
    public Color Background { get; }
    public IReadOnlyDictionary<string, string> MuxerOptions { get; }

    public VideoSettings(string path, VideoOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options.Encoder);
        Container = options.Container ?? Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" => "mp4",
            ".mov" => "mov",
            ".mkv" => "matroska",
            ".webm" => "webm",
            ".avi" => "avi",
            _ => throw new ArgumentException("Specify the single-file container for this extension.", nameof(path))
        };
        CodecOptions.CheckName(Container);
        if (Container is "hls" or "dash" or "tee" or "segment" or "stream_segment" or "ssegment" or "image2" or "fifo")
        {
            throw new ArgumentException("Video requires a single-file muxer.", nameof(options));
        }
        Encoder = options.Encoder;
        PixelFormat = options.PixelFormat ?? (Encoder.DirectRgba ? "rgba" : "yuv420p");
        CodecOptions.CheckName(PixelFormat);
        if (Encoder.DirectRgba && PixelFormat != "rgba")
        {
            throw new ArgumentException("Direct RGBA requires rgba encoder input.", nameof(options));
        }

        var rgb = PixelFormat.StartsWith("rgb", StringComparison.Ordinal) || PixelFormat.StartsWith("bgr", StringComparison.Ordinal) ||
            PixelFormat.StartsWith("gbr", StringComparison.Ordinal) || PixelFormat is "argb" or "abgr" or "0rgb" or "0bgr";
        var packedNvenc = rgb && Encoder.Name.EndsWith("_nvenc", StringComparison.Ordinal);
        if (rgb && (options.Matrix != null || options.FullRange))
        {
            throw new ArgumentException("An explicit YUV matrix and range require a YUV input format.", nameof(options));
        }
        Matrix = rgb ? packedNvenc ? "bt470bg" : "rgb" : options.Matrix switch
        {
            null or VideoMatrix.Bt709 => "bt709",
            VideoMatrix.Bt601 => "bt470bg",
            _ => throw new ArgumentOutOfRangeException(nameof(options))
        };
        FullRange = Matrix == "rgb" || options.FullRange;
        PadToEven = options.PadToEven;
        if (!Enum.IsDefined(options.Alpha)) throw new ArgumentOutOfRangeException(nameof(options));
        PreserveAlpha = options.Alpha == VideoAlpha.Preserve;
        if (PreserveAlpha && (packedNvenc || !HasAlpha(PixelFormat)))
        {
            throw new ArgumentException("Preserving alpha requires an alpha-capable codec and pixel format, e.g. prores_ks and yuva444p10le.", nameof(options));
        }
        if (PreserveAlpha && options.Background != null)
        {
            throw new ArgumentException("Choose either an opaque matte or preserved alpha.", nameof(options));
        }
        if (options.Background is { A: not 255 })
        {
            throw new ArgumentException("The video background must be opaque.", nameof(options));
        }
        Background = options.Background ?? Colors.Black;
        foreach (var (key, value) in options.MuxerOptions)
        {
            CodecOptions.CheckName(key);
            ArgumentNullException.ThrowIfNull(value);
            if (value.Contains('\0')) throw new ArgumentException("Muxer options cannot contain NUL.", nameof(options));
        }
        MuxerOptions = new Dictionary<string, string>(options.MuxerOptions, StringComparer.Ordinal).AsReadOnly();
    }

    public static VideoSettings Mp4(string path, FFmpegEncoder encoder, Color? background)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Expected an .mp4 destination.", nameof(path));
        }
        return new VideoSettings(path, new VideoOptions
        {
            Encoder = encoder, Background = background, MuxerOptions = { ["movflags"] = "+faststart" }
        });
    }

    private static bool HasAlpha(string format) =>
        format.StartsWith("yuva", StringComparison.Ordinal) || format.StartsWith("gbrap", StringComparison.Ordinal) ||
        format.StartsWith("rgba", StringComparison.Ordinal) || format.StartsWith("bgra", StringComparison.Ordinal) ||
        format.StartsWith("ya", StringComparison.Ordinal) || format is "argb" or "abgr";
}
