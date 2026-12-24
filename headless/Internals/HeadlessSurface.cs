using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Rendering.Composition;

namespace Reel.Avalonia.Internals;

// Intercept only target creation. The original window still owns its buffer and publishes it on unlock.
internal sealed class HeadlessSurface : IFramebufferPlatformSurface, IDisposable
{
    public Compositor Compositor => _window.Compositor;
    public bool IsReady => ((IPlatformRenderSurface)_window).IsReady;

    private readonly HeadlessWindowImpl _window;
    private readonly Func<ILockedFramebuffer, ILockedFramebuffer> _observe;

    public HeadlessSurface(Window window, Func<ILockedFramebuffer, ILockedFramebuffer> observe)
    {
        if (((TopLevel)window).PlatformImpl is not HeadlessWindowImpl platform)
        {
            throw new NotSupportedException("Capture requires a live Avalonia Headless window.");
        }

        // This non-ticking read also rejects the dummy Headless renderer.
        using var previous = window.GetLastRenderedFrame();
        if (window.IsVisible || previous != null)
        {
            throw new InvalidOperationException("Attach before the window is first shown. The renderer caches its target.");
        }

        if (platform.Surfaces.Length != 1 || !ReferenceEquals(platform.Surfaces[0], platform))
        {
            throw new InvalidOperationException("The headless surface is already intercepted or has an unsupported layout.");
        }

        _window = platform;
        _observe = observe;
        platform.Surfaces[0] = this;
    }

    public IFramebufferRenderTarget CreateFramebufferRenderTarget() =>
        new FuncFramebufferRenderTarget(() => _observe(_window.Lock()));

    public void Dispose()
    {
        if (ReferenceEquals(_window.Surfaces[0], this))
        {
            _window.Surfaces[0] = _window;
        }
    }
}
