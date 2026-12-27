using System.Globalization;

namespace Reel.Avalonia;

/// <summary>
/// An immutable video encoder selection. Options are FFmpeg codec keys, not CLI arguments.
/// </summary>
public sealed record FFmpegEncoder
{
    /// <summary>
    /// The FFmpeg encoder name, for example libx264 or h264_nvenc.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Codec parameters for this recording only.
    /// </summary>
    public IReadOnlyDictionary<string, string> Options { get; private init; } = CodecOptions.Empty;

    /// <summary>
    /// Feed opaque RGBA to NVENC instead of first converting to limited BT.709 YUV420P.
    /// Packed RGB uses the BT.601 matrix on the tested FFmpeg 7.1 runtime.
    /// </summary>
    public bool DirectRgba { get; private init; }

    /// <summary>
    /// Select a video encoder by FFmpeg name. It must support the chosen container and pixel format.
    /// </summary>
    public FFmpegEncoder(string name)
    {
        CodecOptions.CheckName(name);
        Name = name;
    }

    /// <summary>
    /// Create a libx264 profile with a constant rate factor from 0 to 51.
    /// </summary>
    public static FFmpegEncoder X264(int crf = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(crf);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(crf, 51);
        return new FFmpegEncoder("libx264").WithOption("crf", crf.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Select NVIDIA H.264 VBR with a target quality from 1 to 51. Requires a compatible
    /// FFmpeg build, driver and GPU. Direct RGBA trades color matrix control for lower CPU usage.
    /// </summary>
    public static FFmpegEncoder Nvenc(int cq = 24, bool directRgba = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cq, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cq, 51);
        return new FFmpegEncoder("h264_nvenc")
        {
            DirectRgba = directRgba,
            Options = new Dictionary<string, string>
            {
                ["preset"] = "p4", ["tune"] = "hq", ["rc"] = "vbr", ["b"] = "0",
                ["cq"] = cq.ToString(CultureInfo.InvariantCulture)
            }.AsReadOnly()
        };
    }

    /// <summary>
    /// Return a new profile with one codec option added or replaced, e.g. WithOption("preset", "fast").
    /// </summary>
    public FFmpegEncoder WithOption(string key, string value) =>
        this with { Options = CodecOptions.With(Options, key, value) };

    /// <summary>
    /// Remove a preset option when changing rate control, leaving the original profile intact.
    /// </summary>
    public FFmpegEncoder WithoutOption(string key)
    {
        CodecOptions.CheckName(key);
        if (!Options.ContainsKey(key)) return this;
        var copy = new Dictionary<string, string>(Options, StringComparer.Ordinal);
        copy.Remove(key);
        return this with { Options = copy.AsReadOnly() };
    }
}
