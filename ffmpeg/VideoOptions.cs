using Avalonia.Media;

namespace Reel.Avalonia;

/// <summary>
/// How to handle the recorder's straight alpha channel.
/// </summary>
public enum VideoAlpha
{
    /// <summary>Blend the frame onto an opaque matte.</summary>
    Flatten,
    /// <summary>Keep straight alpha and make any padded pixels transparent.</summary>
    Preserve
}

/// <summary>
/// Matrix used for explicit RGB to YUV conversion and the corresponding video tag.
/// </summary>
public enum VideoMatrix
{
    /// <summary>BT.709, the default for YUV delivery.</summary>
    Bt709,
    /// <summary>BT.601 coefficients, signalled as BT.470BG.</summary>
    Bt601
}

/// <summary>
/// Settings for a single-file, constant-rate video. Values are captured when the output is created.
/// </summary>
public class VideoOptions
{
    /// <summary>Single-file muxer name. Inferred for .mp4, .mkv, .mov, .webm and .avi.</summary>
    public string? Container { get; set; }

    /// <summary>Video encoder and per-codec options. Defaults to libx264 CRF 16.</summary>
    public FFmpegEncoder Encoder { get; set; } = FFmpegEncoder.X264();

    /// <summary>Encoder input format such as yuv444p or yuva444p10le. Defaults to yuv420p or the direct profile's rgba.</summary>
    public string? PixelFormat { get; set; }

    /// <summary>Explicit YUV matrix. Leave unset for RGB formats and NVENC packed input.</summary>
    public VideoMatrix? Matrix { get; set; }

    /// <summary>Use full rather than limited range for YUV conversion. RGB is already full range.</summary>
    public bool FullRange { get; set; }

    /// <summary>How to process transparent pixels. The default is to flatten.</summary>
    public VideoAlpha Alpha { get; set; }

    /// <summary>Opaque matte for flattening. Defaults to black.</summary>
    public Color? Background { get; set; }

    /// <summary>Pad odd dimensions on the right and bottom. Disable for codecs accepting exact dimensions.</summary>
    public bool PadToEven { get; set; } = true;

    /// <summary>Muxer AVOptions, separate from encoder options. For example, movflags = +faststart.</summary>
    public IDictionary<string, string> MuxerOptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    internal VideoOptions() { }
}

/// <summary>
/// Video options specific to a CLI process.
/// </summary>
public sealed class CliVideoOptions : VideoOptions
{
    /// <summary>
    /// Optional trusted simple filter chain applied before color conversion.
    /// It must preserve frame count, order and dimensions.
    /// </summary>
    public string? Filter { get; set; }

    internal CliVideoOptions() { }
}
