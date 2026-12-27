using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace Reel.Avalonia.Samples.Desktop.Input;

internal readonly record struct InputSample(
    string Kind, long WallTicks, double? X = null, double? Y = null, string? Button = null, string? Key = null,
    int? ClickCount = null, double? DeltaX = null, double? DeltaY = null, ulong? PointerTimestamp = null);

// Serialize only after the last cue fixes the playback map. Agent entry point: the small
// index, then a byte range for the desired second of output (not of rehearsal time).
internal sealed class InputArchive(PixelSize size, double scale, int? moveHz, int movesReceived, IReadOnlyList<InputSample> samples)
{
    private static readonly JsonSerializerOptions RowOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public void Save(string video, int fps, int frameCount, Func<long, long> project, string source, CancellationToken token)
    {
        var data = Path.ChangeExtension(video, ".input.jsonl");
        var index = Path.ChangeExtension(video, ".input.json");
        var chunks = new List<object>();
        var highlights = new List<object>(12);
        var movesStored = 0;
        var eventCount = 0;
        var state = new PlaybackState();
        var stateBefore = state.Snapshot();
        using (var stream = new FileStream(data, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var start = 0;
            var offset = 0L;
            var count = 0;
            foreach (var sample in samples)
            {
                token.ThrowIfCancellationRequested();
                var ticks = project(sample.WallTicks);
                var frame = PlaybackMap.BucketAt(ticks, fps);
                if (frame >= frameCount) break;
                if (frame >= start + fps)
                {
                    CloseChunk();
                    start = frame / fps * fps;
                    offset = stream.Position;
                    count = 0;
                    stateBefore = state.Snapshot();
                }

                var row = new
                {
                    sample.Kind, Frame = frame, sample.WallTicks, OutputTicks = ticks,
                    sample.X, sample.Y, sample.Button, sample.Key, sample.ClickCount, sample.DeltaX, sample.DeltaY, sample.PointerTimestamp
                };
                JsonSerializer.Serialize(stream, row, RowOptions);
                stream.WriteByte((byte)'\n');
                state.Apply(sample);
                if (sample.Kind == "Move") movesStored++;
                if (highlights.Count < 12 && sample.Kind is "Down" or "KeyDown") highlights.Add(row);
                count++;
                eventCount++;
            }
            CloseChunk();

            void CloseChunk()
            {
                if (count == 0) return;
                chunks.Add(new
                {
                    StartFrame = start, EndFrame = Math.Min(start + fps, frameCount),
                    Offset = offset, Length = stream.Position - offset, Count = count,
                    StateBefore = stateBefore
                });
            }
        }

        token.ThrowIfCancellationRequested();
        using var output = new FileStream(index, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, new
        {
            Version = 1, Source = source, Data = Path.GetFileName(data),
            Fps = fps, FrameCount = frameCount, TimeSpan.TicksPerSecond,
            size.Width, size.Height, RenderScaling = scale, MoveHz = moveHz,
            MovesReceived = movesReceived, MovesStored = movesStored, EventCount = eventCount,
            Highlights = highlights, Chunks = chunks, FinalState = state.Snapshot()
        });
    }

    // Fold the published rows, not raw events, so a mid-take seek and a replay
    // from zero produce identical overlays. Empty seconds share the next checkpoint.
    private sealed class PlaybackState
    {
        private readonly HashSet<string> _buttons = [];
        private readonly HashSet<string> _keys = [];
        private double? _x;
        private double? _y;

        public object Snapshot() => new { X = _x, Y = _y, Buttons = _buttons.ToArray(), Keys = _keys.ToArray() };

        public void Apply(InputSample sample)
        {
            if (sample.X.HasValue && sample.Y.HasValue)
            {
                _x = sample.X;
                _y = sample.Y;
            }

            switch (sample.Kind)
            {
                case "Down" when sample.Button != null: _buttons.Add(sample.Button); break;
                case "Up" when sample.Button != null: _buttons.Remove(sample.Button); break;
                case "KeyDown" when sample.Key != null: _keys.Add(sample.Key); break;
                case "KeyUp" when sample.Key != null: _keys.Remove(sample.Key); break;
                case "Reset":
                    _buttons.Clear();
                    _keys.Clear();
                    goto case "Leave";
                case "Leave":
                    // Outside positions are never stored; a drag can still be held.
                    _x = _y = null;
                    break;
            }
        }
    }
}
