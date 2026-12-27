namespace Reel.Avalonia;

/// <summary>
/// An immutable video decoder selection for contact sheets, independent of the recording encoder.
/// </summary>
public record FFmpegDecoder
{
    /// <summary>
    /// The FFmpeg decoder name or null to select from the video stream.
    /// </summary>
    public string? Name { get; }

    /// <summary>
    /// Codec parameters for this review only.
    /// </summary>
    public IReadOnlyDictionary<string, string> Options { get; private init; } = CodecOptions.Empty;

    /// <summary>
    /// Select a decoder by FFmpeg name, e.g. "h264", or leave it unspecified for automatic selection.
    /// </summary>
    public FFmpegDecoder(string? name = null)
    {
        if (name != null) CodecOptions.CheckName(name);
        Name = name;
    }

    internal virtual void CheckCli() { }

    /// <summary>
    /// Return a new profile with one codec option added or replaced, e.g. WithOption("threads", "2").
    /// </summary>
    public FFmpegDecoder WithOption(string key, string value) =>
        this with { Options = CodecOptions.With(Options, key, value) };
}
