using Avalonia.Headless;

// A clock experiment must never leave a shared compositor advanced for the next shot.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]
