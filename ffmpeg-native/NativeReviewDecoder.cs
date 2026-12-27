using Avalonia;
using global::FFmpeg.AutoGen;
using Av = global::FFmpeg.AutoGen.ffmpeg;

namespace Reel.Avalonia;

internal static unsafe class NativeReviewDecoder
{
    public static Task ReadImagesAsync(
        string videoPath,
        FFmpegDecoder decoder,
        PixelSize? sourceSize,
        IReadOnlyList<int> indices,
        Action<ReviewImage> consume,
        CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(videoPath);
        return Task.Run(() => Read(path, decoder, sourceSize, indices, consume, cancellationToken), cancellationToken);
    }

    private static void Read(
        string path,
        FFmpegDecoder decoder,
        PixelSize? sourceSize,
        IReadOnlyList<int> indices,
        Action<ReviewImage> consume,
        CancellationToken token)
    {
        NativeCodec.EnsureLoaded();
        byte[] pixels = [];
        AVFormatContext* input = null;
        AVCodecContext* context = null;
        AVPacket* packet = null;
        AVFrame* frame = null;
        AVDictionary* options = null;
        try
        {
            NativeCodec.Check(Av.av_dict_set(&options, "protocol_whitelist", "file", 0), "Restrict input to files");
            NativeCodec.Check(Av.avformat_open_input(&input, path, null, &options), $"open {path}");
            NativeCodec.Check(Av.avformat_find_stream_info(input, null), "read video stream information");
            var stream = FirstVideo(input);
            var id = stream->codecpar->codec_id;
            var codec = decoder.Name is { } name ? Av.avcodec_find_decoder_by_name(name) : Av.avcodec_find_decoder(id);
            if (codec == null) throw new IOException($"FFmpeg decoder not found: {decoder.Name ?? id.ToString()}.");
            if (codec->id != id) throw new IOException($"Decoder {decoder.Name} does not match {id}.");

            context = Av.avcodec_alloc_context3(codec);
            packet = Av.av_packet_alloc();
            frame = Av.av_frame_alloc();
            if (context == null || packet == null || frame == null) throw new OutOfMemoryException();
            NativeCodec.Check(Av.avcodec_parameters_to_context(context, stream->codecpar), "Copy video parameters");
            context->pkt_timebase = stream->time_base;
            context->err_recognition |= Av.AV_EF_EXPLODE;
            NativeCodec.Open(context, codec, decoder.Options, (decoder as NativeDecoder)?.ConfigureCodec);

            // Receive in display order, not packet order. A null packet drains delayed B-frames at EOF.
            var selected = 0;
            var displayIndex = 0;
            while (selected < indices.Count)
            {
                token.ThrowIfCancellationRequested();
                var read = Av.av_read_frame(input, packet);
                var isEnd = read == Av.AVERROR_EOF;
                if (!isEnd)
                {
                    NativeCodec.Check(read, "Read video packet");
                    if (packet->stream_index != stream->index)
                    {
                        Av.av_packet_unref(packet);
                        continue;
                    }
                }

                NativeCodec.Check(Av.avcodec_send_packet(context, isEnd ? null : packet), "Send video packet");
                Av.av_packet_unref(packet);
                while (selected < indices.Count)
                {
                    token.ThrowIfCancellationRequested();
                    var status = Av.avcodec_receive_frame(context, frame);
                    if (isEnd && status == Av.AVERROR_EOF)
                        throw new IOException($"Missing or incomplete frame {indices[selected]} in {path}.");
                    if (!isEnd && status == Av.AVERROR(Av.EAGAIN)) break;
                    NativeCodec.Check(status, "Decode video frame");
                    var size = ReviewDecoder.OutputSize(new PixelSize(frame->width, frame->height), sourceSize);
                    if (frame->decode_error_flags != 0 || (frame->flags & Av.AV_FRAME_FLAG_CORRUPT) != 0)
                        throw new IOException($"Corrupt video frame {displayIndex} in {path}.");

                    if (displayIndex++ != indices[selected]) continue;
                    var length = checked(size.Width * size.Height * 4);
                    if (pixels.Length != length) pixels = GC.AllocateUninitializedArray<byte>(length);
                    ConvertFrame(frame, size, pixels);
                    token.ThrowIfCancellationRequested();
                    consume(new ReviewImage(indices[selected], size, pixels));
                    token.ThrowIfCancellationRequested();
                    selected++;
                }
            }
        }
        finally
        {
            Av.av_dict_free(&options);
            Av.av_frame_free(&frame);
            Av.av_packet_free(&packet);
            Av.avcodec_free_context(&context);
            Av.avformat_close_input(&input);
        }
    }

    private static AVStream* FirstVideo(AVFormatContext* input)
    {
        for (var i = 0; i < input->nb_streams; i++)
        {
            var stream = input->streams[i];
            if (stream->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO) return stream;
        }
        throw new IOException("No video stream in the review file.");
    }

    private static void ConvertFrame(AVFrame* frame, PixelSize size, Span<byte> pixels)
    {
        var format = (AVPixelFormat)frame->format;
        var rgba = AVPixelFormat.AV_PIX_FMT_RGBA;
        var scaler = Av.sws_getContext(frame->width, frame->height, format, frame->width, frame->height,
            rgba, Av.SWS_BICUBIC, null, null, null);
        if (scaler == null) throw new IOException($"Cannot convert decoded {format} to RGBA.");
        AVFrame* output = null;
        try
        {
            // NVENC packed input uses BT.470BG (601); Reel's explicit YUV conversion uses 709.
            var space = frame->colorspace switch
            {
                AVColorSpace.AVCOL_SPC_BT709 => Av.SWS_CS_ITU709,
                AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => Av.SWS_CS_ITU601,
                AVColorSpace.AVCOL_SPC_BT2020_NCL => Av.SWS_CS_BT2020,
                _ => Av.SWS_CS_DEFAULT
            };
            var matrix = *(int_array4*)Av.sws_getCoefficients(space);
            var range = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0;
            NativeCodec.Check(Av.sws_setColorspaceDetails(scaler, in matrix, range, in matrix, 1, 0, 1 << 16, 1 << 16),
                "Configure review color conversion");
            output = Av.av_frame_alloc();
            if (output == null) throw new OutOfMemoryException();
            output->format = (int)rgba;
            output->width = frame->width;
            output->height = frame->height;
            NativeCodec.Check(Av.av_frame_get_buffer(output, 32), "Allocate review image");
            NativeCodec.Check(Av.sws_scale_frame(scaler, output, frame), "Convert review image");

            // Crop after conversion to avoid subsampled YUV rounding odd dimensions down.
            var stride = checked(size.Width * 4);
            for (var row = 0; row < size.Height; row++)
            {
                new ReadOnlySpan<byte>(output->data[0] + row * output->linesize[0], stride).CopyTo(pixels[(row * stride)..]);
            }
        }
        finally
        {
            Av.av_frame_free(&output);
            Av.sws_freeContext(scaler);
        }
    }
}
