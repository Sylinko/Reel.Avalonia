using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Reel.Avalonia.Samples.Desktop.Input;

// A single take. Listen on the client visual tree, not the process or the desktop.
// Use the same monotonic clock as the snapshots, sampled on arrival in the UI thread.
internal sealed class WindowInput : IDisposable
{
    public int? MoveHz { get; }

    private readonly Window _window;
    private readonly Func<long> _now;
    private readonly double _scale;
    private readonly PixelSize _size;
    private readonly List<InputSample> _samples = [];
    private readonly HashSet<Key> _activeKeys = [];
    private int _movesReceived;
    private int _bucket = -1;
    private bool _isInside;
    private bool _isStopped;

    public WindowInput(Window window, Func<long> now, int? moveHz = 60)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(moveHz.GetValueOrDefault());
        _window = window;
        _now = now;
        MoveHz = moveHz;
        _scale = window.RenderScaling;
        _size = PixelSize.FromSize(window.ClientSize, _scale);
        window.AddHandler(InputElement.PointerMovedEvent, OnPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, OnPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerWheelChangedEvent, OnPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyUpEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.PointerExited += OnExit;
        window.Deactivated += OnDeactivated;
    }

    public void Dispose()
    {
        if (_isStopped) return;
        _window.RemoveHandler(InputElement.PointerMovedEvent, OnPointer);
        _window.RemoveHandler(InputElement.PointerPressedEvent, OnPointer);
        _window.RemoveHandler(InputElement.PointerReleasedEvent, OnPointer);
        _window.RemoveHandler(InputElement.PointerWheelChangedEvent, OnPointer);
        _window.RemoveHandler(InputElement.KeyDownEvent, OnKey);
        _window.RemoveHandler(InputElement.KeyUpEvent, OnKey);
        _window.PointerExited -= OnExit;
        _window.Deactivated -= OnDeactivated;
        _isStopped = true;
    }

    public Task SaveAsync(string video, int fps, int frameCount, Func<long, long> project, string source, CancellationToken token)
    {
        if (!_isStopped) throw new InvalidOperationException("Detach the window before saving a take.");
        var archive = new InputArchive(_size, _scale, MoveHz, _movesReceived, _samples);
        return Task.Run(() => archive.Save(video, fps, frameCount, project, source, token), token);
    }

    private void OnPointer(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse) return;
        var wall = _now();
        var point = e.GetCurrentPoint(_window);
        var isInside = new Rect(_window.ClientSize).ContainsExclusive(point.Position);
        if (!isInside)
        {
            // A captured drag can leave the client. Keep the release, never the outside coordinates.
            Leave(wall);
            if (e is not PointerReleasedEventArgs) return;
        }
        _isInside = isInside;
        double? x = isInside ? point.Position.X * _scale : null;
        double? y = isInside ? point.Position.Y * _scale : null;
        switch (e)
        {
            case PointerPressedEventArgs down:
                _samples.Add(new InputSample("Down", wall, x, y, point.Properties.PointerUpdateKind.GetMouseButton().ToString(),
                    ClickCount: down.ClickCount, PointerTimestamp: e.Timestamp));
                break;
            case PointerReleasedEventArgs up:
                _samples.Add(new InputSample("Up", wall, x, y, up.InitialPressMouseButton.ToString(), PointerTimestamp: e.Timestamp));
                break;
            case PointerWheelEventArgs wheel:
                _samples.Add(new InputSample("Wheel", wall, x, y, DeltaX: wheel.Delta.X, DeltaY: wheel.Delta.Y, PointerTimestamp: e.Timestamp));
                break;
            default:
                _movesReceived++;
                if (MoveHz == 0) return;
                var move = new InputSample("Move", wall, x, y, PointerTimestamp: e.Timestamp);
                if (MoveHz is { } hz)
                {
                    // Only replace adjacent moves. A click splits a bucket even within a single video frame.
                    var bucket = PlaybackMap.BucketAt(wall, hz);
                    if (_bucket == bucket && _samples[^1].Kind == "Move")
                    {
                        _samples[^1] = move;
                        return;
                    }
                    _bucket = bucket;
                }
                _samples.Add(move);
                break;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // Only activation/navigation gestures on the fixture's buttons. A click can move
        // focus before KeyUp, so pair releases with recognized presses rather than the new focus.
        if (e.Key is not (Key.Enter or Key.Space or Key.Tab)) return;
        var isDown = e.RoutedEvent == InputElement.KeyDownEvent;
        if (isDown)
        {
            if (e.Source is not Button || !_activeKeys.Add(e.Key)) return;
        }
        else if (!_activeKeys.Remove(e.Key)) return;
        _samples.Add(new InputSample(isDown ? "KeyDown" : "KeyUp", _now(), Key: e.Key == Key.Enter ? "Enter" : e.Key.ToString()));
    }

    private void OnExit(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse) Leave(_now());
    }

    private void Leave(long wall)
    {
        if (!_isInside) return;
        _isInside = false;
        _samples.Add(new InputSample("Leave", wall));
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _isInside = false;
        _activeKeys.Clear();
        _samples.Add(new InputSample("Reset", _now()));
    }
}
