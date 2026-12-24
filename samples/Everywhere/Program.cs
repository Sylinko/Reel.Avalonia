using Avalonia.Headless;
using Avalonia.Media;
using Reel.Avalonia;
using Reel.Avalonia.Samples.Everywhere;

var directory = Environment.GetEnvironmentVariable("REEL_SAMPLE_DIR")
    ?? Path.Combine("artifacts", "chat-v1", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
var output = Path.GetFullPath(Path.Combine(directory, "Everywhere.mp4"));

var scale = Environment.GetEnvironmentVariable("REEL_SAMPLE_SCALE") switch
{
    null or "1" => 1,
    "2" => 2,
    _ => throw new ArgumentException("Use REEL_SAMPLE_SCALE=1 or 2.")
};

var script = new (int Frame, string Text)[]
{
    (18, "先把播放头"),
    (24, "停在两个人"),
    (30, "**刚碰到**的那一帧。"),
    (52, "\n\n1. 打开时间线上的"),
    (60, "**吸附**，就是那块小磁铁。"),
    (80, "\n2. 拖动「咚」的音频片段，"),
    (88, "让波形的第一个尖峰对准播放头。"),
    (106, "\n3. 从碰撞前一点开始回放，"),
    (115, "听听看。"),
    (132, "\n\n如果开头有一段静音，"),
    (140, "记得先把它剪掉。")
};

await ChatFixture.RunAsync(async chat =>
{
    using var recorder = WindowRecorder.Attach(chat.Window);
    chat.Window.Show();
    if (scale == 2)
    {
        // Render at twice the pixel density without changing the layout in DIPs.
        chat.Window.SetRenderScaling(scale);
    }
    chat.Window.Activate();
    await chat.BeginReplyAsync("剪辑时，怎么让「咚」刚好落在两个人撞上的那一帧");

    var take = await recorder.RecordAsync(
        output: FFmpeg.Mp4(output, background: Color.Parse("#DDE6F4")),
        fps: 60,
        play: shot =>
        {
            foreach (var (frame, text) in script)
            {
                shot.AdvanceToFrame(frame);
                if (frame == script[0].Frame)
                {
                    shot.Mark("reply.start");
                }
                chat.Model.Offer(text);
            }

            chat.Model.Complete();
            shot.Mark("reply.eof");
            shot.RunUntil(chat.Generation, maxFrames: 50);
            shot.Mark("reply.completed");

            // The button transition and text reveal can outlive the task.
            shot.AdvanceToFrame(203);
            chat.VerifyReply(string.Concat(script.Select(item => item.Text)), script.Length);
            return shot.CutAtFrame(204);
        });

    if (take.Width != 600 * scale || take.Height != 360 * scale || take.FrameCount != 204 || take.DroppedFrames != 0)
    {
        throw new InvalidOperationException($"Unexpected take: {take.Width}x{take.Height}, {take.FrameCount} frames, {take.DroppedFrames} dropped.");
    }
    Console.WriteLine($"{take.Width}x{take.Height}, {take.FrameCount} frames ({take.HeldFrames} held): {output}");
});
