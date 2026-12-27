using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Av = FFmpeg.AutoGen.ffmpeg;

namespace Reel.Avalonia;

internal static unsafe class NativeCodec
{
    private static readonly Lazy<uint> Version = new(Load);

    // AutoGen resolves functions process-wide. Respect a host's custom library
    // directory; only select the NuGet runtime folder when using the app default.
    public static void EnsureLoaded()
    {
        if (Version.Value >> 16 != Av.LIBAVCODEC_VERSION_MAJOR)
        {
            throw new NotSupportedException("Expected FFmpeg 7.1 (libavcodec 61).");
        }
    }

    private static uint Load()
    {
        var root = AppContext.BaseDirectory;
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
            (string.IsNullOrEmpty(Av.RootPath) || Path.TrimEndingDirectorySeparator(Av.RootPath) == Path.TrimEndingDirectorySeparator(root)))
        {
            var native = Path.Combine(root, "runtimes", "win-x64", "native");
            if (File.Exists(Path.Combine(native, "avcodec-61.dll")))
            {
                Av.RootPath = native;
            }
        }
        try
        {
            return Av.avcodec_version();
        }
        catch (Exception error) when (error is DllNotFoundException or NotSupportedException or BadImageFormatException)
        {
            throw new DllNotFoundException(
                $"Cannot load FFmpeg 7.1 ({RuntimeInformation.ProcessArchitecture}) from '{Av.RootPath}'. " +
                "Check the host runtime and restart after changing library paths. For Windows x64 use " +
                "Sdcb.FFmpeg.runtime.windows-x64 7.1.0.", error);
        }
    }

    public static void Open(AVCodecContext* context, AVCodec* codec, IReadOnlyDictionary<string, string> options,
        NativeCodecConfiguration? configure = null)
    {
        configure?.Invoke(context, codec);
        AVDictionary* dictionary = null;
        try
        {
            foreach (var (key, value) in options)
            {
                Check(Av.av_dict_set(&dictionary, key, value, 0), $"set {key}");
            }
            var name = Marshal.PtrToStringUTF8((nint)codec->name);
            Check(Av.avcodec_open2(context, codec, &dictionary), $"open {name}");
            // avcodec_open2 returns unconsumed options even on success. Never
            // report a successful recording with an accidentally ignored setting.
            CheckConsumed(dictionary, $"{name} codec");
        }
        finally
        {
            Av.av_dict_free(&dictionary);
        }
    }

    public static void WriteHeader(AVFormatContext* output, IReadOnlyDictionary<string, string> options)
    {
        AVDictionary* dictionary = null;
        try
        {
            foreach (var (key, value) in options)
            {
                Check(Av.av_dict_set(&dictionary, key, value, 0), $"set muxer option {key}");
            }
            Check(Av.avformat_write_header(output, &dictionary), "write video header");
            CheckConsumed(dictionary, "muxer");
        }
        finally
        {
            Av.av_dict_free(&dictionary);
        }
    }

    private static void CheckConsumed(AVDictionary* dictionary, string owner)
    {
        var unused = Av.av_dict_get(dictionary, "", null, Av.AV_DICT_IGNORE_SUFFIX);
        if (unused == null) return;
        var key = Marshal.PtrToStringUTF8((nint)unused->key);
        throw new ArgumentException($"The {owner} did not accept '{key}'.");
    }

    public static void Check(int status, string operation)
    {
        if (status >= 0) return;
        var buffer = stackalloc byte[256];
        Av.av_strerror(status, buffer, 256);
        throw new IOException($"FFmpeg failed to {operation} ({status}): {Marshal.PtrToStringUTF8((nint)buffer)}");
    }
}
