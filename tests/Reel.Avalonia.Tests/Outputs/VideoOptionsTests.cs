using System.Runtime.InteropServices;
using Avalonia;

namespace Reel.Avalonia.Tests.Outputs;

public sealed class VideoOptionsTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Video_WhenPreservingAlpha_RoundTripsStraightProResFrames(bool native)
    {
        RequireHost(native);
        var path = NextPath("mov");
        var configured = false;
        var muxed = false;
        var decoded = false;
        void Configure(VideoOptions options)
        {
            options.Encoder = new FFmpegEncoder("prores_ks").WithOption("profile", "4").WithOption("alpha_bits", "16");
            options.PixelFormat = "yuva444p10le";
            options.Alpha = VideoAlpha.Preserve;
            options.MuxerOptions["movflags"] = "+faststart";
        }

        var output = native
            ? NativeFFmpeg.Video(path, options =>
            {
                Configure(options);
                unsafe
                {
                    options.ConfigureCodec = (context, _) =>
                    {
                        configured = context->width == 128;
                        context->thread_count = 1;
                    };
                    options.ConfigureMuxer = context => muxed = context->nb_streams == 1;
                }
            })
            : FFmpeg.Video(path, Configure);
        await RecordAsync(output);

        var frames = new List<byte[]>();
        void Read(ReviewImage image)
        {
            Assert.That(image.Size, Is.EqualTo(new PixelSize(128, 64)));
            frames.Add(image.Pixels.ToArray());
        }
        if (native)
        {
            NativeDecoder decoder;
            unsafe
            {
                decoder = new NativeDecoder { ConfigureCodec = (context, _) => decoded = context->width == 128 };
            }
            await NativeFFmpeg.ReadFramesAsync(path, [0, 2], Read, decoder: decoder);
            Assert.That(configured && muxed && decoded, Is.True);
        }
        else await FFmpeg.ReadFramesAsync(path, [0, 2], Read);

        Assert.That(frames, Has.Count.EqualTo(2));
        Assert.That(frames[0][3], Is.EqualTo(64).Within(2));
        Assert.That(frames[1][3], Is.EqualTo(192).Within(2));
        Assert.That(frames[0][0], Is.EqualTo(255).Within(7), "Partial alpha must not darken straight RGB.");
        Assert.That(frames[0][1], Is.LessThan(7), "A BT.709 red patch must decode as red.");
        Assert.That(frames[0][127 * 4 + 3], Is.Zero, "Padding should be transparent.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Video_WhenEncodingUi_CanKeepFullChromaAndExactDimensions(bool native)
    {
        RequireHost(native);
        var path = NextPath("mkv");
        void Configure(VideoOptions options)
        {
            options.PixelFormat = "yuv444p";
            options.Matrix = VideoMatrix.Bt601;
            options.Encoder = FFmpegEncoder.X264(0).WithOption("aq-mode", "0");
            options.PadToEven = false;
            options.MuxerOptions["cluster_time_limit"] = "500";
        }
        var output = native ? NativeFFmpeg.Video(path, Configure) : FFmpeg.Video(path, options =>
        {
            Configure(options);
            options.Filter = "hflip";
        });
        await RecordAsync(output, opaque: true);
        TestContext.Out.WriteLine(path);

        var seen = false;
        void Read(ReviewImage image)
        {
            Assert.That(image.Size, Is.EqualTo(new PixelSize(127, 63)));
            var pixels = image.Pixels.Span;
            // The filter flips the blue right edge to the left. The next column is red.
            var edge = native ? 126 * 4 : 0;
            Assert.That(pixels[edge + 2], Is.GreaterThan(230));
            Assert.That(pixels[edge + (native ? -4 : 4)], Is.GreaterThan(230));
            seen = true;
        }
        if (native) await NativeFFmpeg.ReadFramesAsync(path, [2], Read);
        else await FFmpeg.ReadFramesAsync(path, [2], Read);
        Assert.That(seen, Is.True);
    }

    [Test]
    public async Task Video_WhenCliIgnoresAnOptionOrDropsFrames_RefusesToPublish()
    {
        RequireHost(false);
        foreach (var mode in new[] { "unused", "dropped", "nested" })
        {
            var path = NextPath("mp4");
            var output = FFmpeg.Video(path, options =>
            {
                if (mode == "unused") options.Encoder = FFmpegEncoder.X264().WithOption("cq", "12");
                if (mode == "nested") options.Encoder = FFmpegEncoder.X264().WithOption("x264-params", "presett=medium");
                if (mode == "dropped") options.Filter = "select=not(n)";
            });
            var error = await Assert.ThrowsAsync<IOException>(() => RecordAsync(output));
            Assert.That(error?.Message, Does.Contain(mode == "dropped" ? "frames" : mode == "unused" ? "cq" : "presett"));
            Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Is.Empty);
        }
    }

    [Test]
    public void Video_WhenConfigurationConflicts_FailsBeforeRecording()
    {
        var path = NextPath("mp4");
        Assert.Throws<ArgumentException>(() => FFmpeg.Video(path, options => options.Alpha = VideoAlpha.Preserve));
        Assert.Throws<ArgumentException>(() => NativeFFmpeg.Video(path, options =>
        {
            options.Encoder = FFmpegEncoder.Nvenc(directRgba: true);
            options.Matrix = VideoMatrix.Bt709;
        }));
        var preset = FFmpegEncoder.Nvenc();
        Assert.That(preset.WithoutOption("cq").Options.ContainsKey("cq"), Is.False);
        Assert.That(preset.Options.ContainsKey("cq"), Is.True);
    }

    private static async Task RecordAsync(IFrameOutput output, bool opaque = false)
    {
        await using (output)
        {
            var size = new PixelSize(127, 63);
            var pixels = new byte[size.Width * size.Height * 4];
            for (var frame = 0; frame < 3; frame++)
            {
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var blue = i / 4 % size.Width == size.Width - 1;
                    pixels[i] = blue ? (byte)0 : (byte)255;
                    pixels[i + 2] = blue ? (byte)255 : (byte)0;
                    pixels[i + 3] = opaque ? (byte)255 : (byte)((frame + 1) * 64);
                }
                await output.WriteAsync(new VideoFrame(frame, 60, size, pixels), CancellationToken.None);
            }
            await output.CompleteAsync(CancellationToken.None);
        }
    }

    private static string NextPath(string extension) =>
        Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", $"video-{Guid.NewGuid():N}", $"画面 1.{extension}");

    private static void RequireHost(bool native)
    {
        if (native && (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64))
        {
            Assert.Ignore("The native test host supplies FFmpeg on Windows x64.");
        }
        if (native) return;
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        if (!(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(dir => File.Exists(Path.Combine(dir, name))))
        {
            Assert.Ignore("FFmpeg is required for CLI integration tests.");
        }
    }
}
