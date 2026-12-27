using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Reel.Avalonia.Samples.Desktop.Input;

namespace Reel.Avalonia.Experiments.Desktop;

[Explicit("Desktop input sidecars, using routed events on a headless window")]
public sealed class InputTrackTests
{
    [Test]
    public void ReachedTail_WhenEncodeSpansCompletion_WaitsForANewSnapshotRequest()
    {
        var map = new PlaybackMap(0.5);
        var tail = TimeSpan.FromMilliseconds(550);
        map.Begin(TimeSpan.TicksPerSecond);
        var request = 2 * TimeSpan.TicksPerSecond;
        Assert.That(map.ReachedTail(request, tail), Is.False);

        // Installation ends during a write. Even if the encoder returned well
        // past the deadline, the image we requested before completion is stale.
        var completed = 3 * TimeSpan.TicksPerSecond;
        map.End(completed);
        Assert.That(map.ReachedTail(request, tail), Is.False);
        Assert.That(map.ReachedTail(completed + tail.Ticks - 1, tail), Is.False);
        Assert.That(map.ReachedTail(completed + tail.Ticks, tail), Is.True);
        Assert.That(map.Project(completed + tail.Ticks) - map.Project(completed), Is.EqualTo(tail.Ticks));
    }

    [Test]
    public void Save_WhenSeekingAcrossQuietSeconds_PreservesDragAndClearsOnReset()
    {
        const long second = TimeSpan.TicksPerSecond;
        InputSample[] samples =
        [
            new("Down", 1, 30, 40, "Left"),
            new("KeyDown", 2, Key: "Space"),
            new("Move", 3, 50, 70),
            new("Leave", 2 * second),
            new("Up", 3 * second, Button: "Left"),
            new("Down", 3 * second + 1, 90, 30, "Right"),
            new("Reset", 4 * second),
            new("Move", 5 * second, 80, 60),
            new("Down", 8 * second, 0, 0, "Left") // Exclusive end; not a checkpoint input.
        ];
        var video = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N") + ".mp4");
        new InputArchive(new PixelSize(120, 90), 1, null, 2, samples)
            .Save(video, 60, 480, static ticks => ticks, "Headless", CancellationToken.None);
        var index = ReadIndex(Path.ChangeExtension(video, ".input.jsonl"));
        var chunks = index.GetProperty("Chunks");
        Assert.That(chunks.GetArrayLength(), Is.EqualTo(5), "Do not allocate chunks for silent seconds.");
        Assert.That(index.GetProperty("EventCount").GetInt32(), Is.EqualTo(8));

        // A cut starting in the gap before the Leave needs no earlier JSONL bytes.
        var drag = chunks.EnumerateArray().First(chunk => chunk.GetProperty("EndFrame").GetInt32() > 90);
        Assert.That(drag.GetProperty("StartFrame").GetInt32(), Is.EqualTo(120));
        CheckState(drag.GetProperty("StateBefore"), 50, 70, ["Left"], ["Space"]);
        CheckState(chunks[2].GetProperty("StateBefore"), null, null, ["Left"], ["Space"]);
        CheckState(chunks[3].GetProperty("StateBefore"), 90, 30, ["Right"], ["Space"]);
        CheckState(chunks[4].GetProperty("StateBefore"), null, null, [], []);
        CheckState(index.GetProperty("FinalState"), 80, 60, [], []);

        static void CheckState(JsonElement state, double? x, double? y, string[] buttons, string[] keys)
        {
            Assert.That(state.GetProperty("X").Deserialize<double?>(), Is.EqualTo(x));
            Assert.That(state.GetProperty("Y").Deserialize<double?>(), Is.EqualTo(y));
            Assert.That(state.GetProperty("Buttons").Deserialize<string[]>(), Is.EqualTo(buttons));
            Assert.That(state.GetProperty("Keys").Deserialize<string[]>(), Is.EqualTo(keys));
        }
    }

    [AvaloniaTest]
    public async Task Save_WhenMovesStraddleAClick_DecimatesOnlyUninterruptedRuns()
    {
        var window = Show();
        try
        {
            var now = 0L;
            // The dispatcher reads the clock at each input event, not at subscription time.
            // ReSharper disable once AccessToModifiedClosure
            long ReadClock() => now;
            var raw = new WindowInput(window, ReadClock, moveHz: null);
            var sampled = new WindowInput(window, ReadClock, moveHz: 60);
            var actions = new WindowInput(window, ReadClock, moveHz: 0);
            // One second at 1 kHz. Split the very first bucket with a short press.
            for (var i = 0; i < 1000; i++)
            {
                now = i * TimeSpan.TicksPerMillisecond;
                var point = new Point(10 + i % 100, 20);
                window.MouseMove(point);
                if (i != 4) continue;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            raw.Dispose();
            sampled.Dispose();
            actions.Dispose();
            window.MouseDown(new Point(52, 21), MouseButton.Right);
            window.MouseUp(new Point(52, 21), MouseButton.Right);
            var all = await SaveAsync(raw);
            var reduced = await SaveAsync(sampled);
            var edges = await SaveAsync(actions);
            var rows = ReadRows(reduced);
            var index = ReadIndex(reduced);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(ReadIndex(all).GetProperty("MovesStored").GetInt32(), Is.EqualTo(1000));
                Assert.That(index.GetProperty("MovesReceived").GetInt32(), Is.EqualTo(1000));
                Assert.That(index.GetProperty("MovesStored").GetInt32(), Is.EqualTo(61));
                Assert.That(index.GetProperty("Highlights").GetArrayLength(), Is.EqualTo(1));
                Assert.That(rows.Take(4).Select(Kind), Is.EqualTo(["Move", "Down", "Up", "Move"]));
                Assert.That(rows.Take(4).Select(r => r.GetProperty("X").GetDouble()), Is.EqualTo([14d, 14d, 14d, 26d]));
                Assert.That(ReadRows(edges).Select(Kind), Is.EqualTo(["Down", "Up"]));
                Assert.That(rows[1].GetProperty("Button").GetString(), Is.EqualTo("Left"));
            }
            await TestContext.Out.WriteLineAsync($"1 kHz burst: raw {new FileInfo(all).Length} B, sampled {new FileInfo(reduced).Length} B, " +
                $"index {new FileInfo(Path.ChangeExtension(reduced, ".json")).Length} B.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Save_WhenOnlyInstallationIsSlowed_SeeksByOutputSecondInSourcePixels()
    {
        var window = Show();
        try
        {
            window.SetRenderScaling(1.25);
            var now = 333333L; // Rounded start of frame 2 at 60 fps.
            // The dispatcher reads the clock at each input event, not at subscription time.
            // ReSharper disable once AccessToModifiedClosure
            long ReadClock() => now;
            var input = new WindowInput(window, ReadClock);
            window.MouseMove(new Point(20, 20));
            now = TimeSpan.FromSeconds(1.5).Ticks;
            window.MouseWheel(new Point(40, 20), new Vector(0.25, -1));
            now = TimeSpan.FromSeconds(3.5).Ticks;
            window.MouseMove(new Point(80, 20));
            now = TimeSpan.FromSeconds(4).Ticks; // Exclusive end of the three-second cut.
            window.MouseMove(new Point(100, 20));
            input.Dispose();

            var map = new PlaybackMap(0.5);
            map.Begin(TimeSpan.TicksPerSecond);
            map.End(3 * TimeSpan.TicksPerSecond);
            var data = await SaveAsync(input, map.Project);
            var index = ReadIndex(data);
            var rows = ReadRows(data);
            var chunk = index.GetProperty("Chunks")[1];
            await using var file = File.OpenRead(data);
            file.Position = chunk.GetProperty("Offset").GetInt64();
            var bytes = new byte[chunk.GetProperty("Length").GetInt32()];
            await file.ReadExactlyAsync(bytes);
            var wheel = JsonSerializer.Deserialize<JsonElement>(Encoding.UTF8.GetString(bytes));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(rows.Select(r => r.GetProperty("Frame").GetInt32()), Is.EqualTo([2, 75, 150]));
                Assert.That(index.GetProperty("Width").GetInt32(), Is.EqualTo(250));
                Assert.That(chunk.GetProperty("StartFrame").GetInt32(), Is.EqualTo(60));
                Assert.That(chunk.GetProperty("EndFrame").GetInt32(), Is.EqualTo(120));
                Assert.That(Kind(wheel), Is.EqualTo("Wheel"));
                Assert.That(wheel.GetProperty("X").GetDouble(), Is.EqualTo(50));
                Assert.That(wheel.GetProperty("Y").GetDouble(), Is.EqualTo(25));
                Assert.That(wheel.GetProperty("DeltaX").GetDouble(), Is.EqualTo(0.25));
                Assert.That(wheel.GetProperty("DeltaY").GetDouble(), Is.EqualTo(-1));
                Assert.That(wheel.GetProperty("WallTicks").GetInt64(), Is.EqualTo(15000000));
                Assert.That(wheel.GetProperty("OutputTicks").GetInt64(), Is.EqualTo(12500000));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Save_WhenEditingOrOperatingAnotherWindow_ExcludesTextAndUnrelatedGestures()
    {
        var other = Show();
        var window = Show();
        try
        {
            var editor = new TextBox();
            window.Content = editor;
            editor.Focus();
            var input = new WindowInput(window, () => 100);
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            window.KeyTextInput("example");
            window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            other.MouseDown(new Point(40, 40), MouseButton.Left);
            other.MouseUp(new Point(40, 40), MouseButton.Left);
            input.Dispose();
            var rows = ReadRows(await SaveAsync(input));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(editor.Text, Does.Contain("example"));
                Assert.That(rows.Where(r => Kind(r) != "Reset"), Is.Empty);
            }
        }
        finally
        {
            window.Close();
            other.Close();
        }
    }

    private static Window Show()
    {
        var window = new Window { Width = 200, Height = 100, Background = Brushes.White };
        window.Show();
        return window;
    }

    private static async Task<string> SaveAsync(WindowInput input, Func<long, long>? project = null)
    {
        var name = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N") + ".mp4");
        await input.SaveAsync(name, 60, 180, project ?? (ticks => ticks), "Headless", CancellationToken.None);
        return Path.ChangeExtension(name, ".input.jsonl");
    }

    private static string? Kind(JsonElement row) => row.GetProperty("Kind").GetString();

    private static JsonElement ReadIndex(string data) =>
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.ChangeExtension(data, ".json")));

    private static JsonElement[] ReadRows(string data) =>
        [.. File.ReadLines(data).Select(line => JsonSerializer.Deserialize<JsonElement>(line))];
}
