using System.Diagnostics;
using System.Collections.ObjectModel;

namespace Reel.Avalonia;

internal static class CodecOptions
{
    public static IReadOnlyDictionary<string, string> Empty => ReadOnlyDictionary<string, string>.Empty;

    public static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!char.IsAsciiLetterOrDigit(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
        {
            throw new ArgumentException("Use a codec name or option key without CLI prefixes or stream specifiers.", nameof(name));
        }
    }

    public static IReadOnlyDictionary<string, string> With(IReadOnlyDictionary<string, string> options, string key, string value)
    {
        CheckName(key);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\0')) throw new ArgumentException("Codec values cannot contain NUL.", nameof(value));
        if (key is "video_size" or "pixel_format" or "pix_fmt" or "time_base" or "framerate" or "colorspace" or "color_range"
            or "width" or "height" or "skip_frame" or "lowres" or "s" or "r" or "vcodec" or "codec" or "c" or "vf" or "filter" or "frames")
        {
            throw new ArgumentException($"Reel controls '{key}' to preserve frame geometry, timing and color.", nameof(key));
        }
        return new Dictionary<string, string>(options, StringComparer.Ordinal) { [key] = value }.AsReadOnly();
    }

    // Some options only produce a warning even though the process exits successfully.
    // Keep the original diagnostic; an unused option is not a successful configuration.
    public static void ThrowIfIgnored(string message)
    {
        foreach (var line in message.Split('\n'))
        {
            if (line.Contains("has not been used for any stream", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Error parsing option", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Incompatible pixel format", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("auto-selecting format", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"FFmpeg did not honor the requested configuration: {line.Trim()}");
            }
        }
    }

    // Only append value-taking AVOptions. A command flag can accidentally turn the
    // following argument into a second output file. Use the selected executable's
    // own option declarations for private keys rather than baking in each codec.
    public static async Task ValidateCliAsync(
        string executable, IReadOnlyDictionary<string, string> options, string kind, string? name, CancellationToken token)
    {
        var unknown = options.Keys.Where(key => !IsCommon(key)).ToArray();
        if (unknown.Length == 0) return;
        if (name == null)
        {
            throw new ArgumentException($"Select a {kind} by name to use private option '{unknown[0]}'.", nameof(options));
        }

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-hide_banner", "-nostdin", "-h", $"{kind}={name}" }
        };
        using var process = Process.Start(info) ?? throw new IOException($"Cannot query {name} options.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }

        var help = stdout.Result.Split('\n', StringSplitOptions.TrimEntries);
        foreach (var key in unknown)
        {
            var option = "-" + key;
            if (process.ExitCode != 0 || !help.Any(line => line.StartsWith(option, StringComparison.Ordinal) &&
                line.Length > option.Length && char.IsWhiteSpace(line[option.Length]) &&
                line.AsSpan(option.Length).TrimStart().StartsWith("<", StringComparison.Ordinal)))
            {
                throw new ArgumentException($"'{key}' is not a value option advertised by the {name} {kind}. {stderr.Result.Trim()}", nameof(options));
            }
        }
        return;

        bool IsCommon(string key) => kind == "muxer"
            ? key is "movflags" or "fflags" or "flush_packets" or "avoid_negative_ts" or "max_interleave_delta"
            : key is "threads" or "thread_type" or "profile" or "level" or "bf" or "g" or "b" or "refs" or
                "qmin" or "qmax" or "maxrate" or "minrate" or "bufsize" or "flags" or "flags2" or
                "crf" or "preset" or "tune" or "rc" or "cq" or "qp" or "x264-params" or "x265-params";
    }

    public static void AppendCli(Collection<string> arguments, IReadOnlyDictionary<string, string> options)
    {
        foreach (var (key, value) in options)
        {
            arguments.Add($"-{key}:v");
            arguments.Add(value);
        }
    }
}
