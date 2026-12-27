using System.Text.Json;
using Avalonia;

namespace Reel.Avalonia;

/// <summary>
/// A zero-based display frame. Pixels are packed, top-down, straight-alpha RGBA8,
/// borrowed until the synchronous consumer returns. Copy them before retaining them.
/// </summary>
public readonly record struct ReviewImage(int Index, PixelSize Size, ReadOnlyMemory<byte> Pixels);

/// <summary>
/// Supply exactly the requested indices in order. Call consume synchronously and serially,
/// and finish all callbacks before completing the returned task.
/// </summary>
public delegate Task ReviewFrameReader(
    IReadOnlyList<int> indices, Action<ReviewImage> consume, CancellationToken cancellationToken);

/// <summary>
/// A recording's review selection and layout data, independent of its original capture session.
/// Loading and inspecting a plan does not require a renderer.
/// </summary>
public sealed class ReviewPlan
{
    /// <summary>
    /// Source pixel dimensions before encoder padding.
    /// </summary>
    public PixelSize Size { get; }

    /// <summary>
    /// Samples per second on the recording's output grid.
    /// </summary>
    public int Fps { get; }

    /// <summary>
    /// Total number of output samples, including holds.
    /// </summary>
    public int FrameCount { get; }

    /// <summary>
    /// The recorded verdict, reasons and selected frames. No checks are rerun on decoded pixels.
    /// </summary>
    public TakeReview Review { get; }

    internal const int CurrentVersion = 1;
    internal int Width => Size.Width;
    internal int Height => Size.Height;
    internal TimeSpan Duration => Shot.TimeAt(FrameCount, Fps);
    internal IReadOnlyList<Track> Regions { get; }

    private ReviewPlan(PixelSize size, int fps, int frameCount, TakeReview review, IReadOnlyList<Track> regions)
    {
        Size = size;
        Fps = fps;
        FrameCount = frameCount;
        Review = review;
        Regions = regions;
    }

    internal ReviewPlan(IReviewSource source)
        : this(new PixelSize(source.Width, source.Height), source.Fps, source.FrameCount, source.Review,
            source.Regions.Select(r => new Track(r.Name, r.X, r.Y, r.Width, r.Height, r.StartFrame, r.EndFrame, r.ChangedFrames)).ToArray())
    {
    }

    /// <summary>
    /// Prepare an in-memory take for a custom reader or an additional sheet.
    /// </summary>
    public static ReviewPlan FromTake(Take take)
    {
        ArgumentNullException.ThrowIfNull(take);
        return new ReviewPlan(take);
    }

    /// <summary>
    /// Read a .reel.json timeline, skipping per-frame timings and raw captures. Timelines
    /// predating motion review use the first and final images plus available cues, marked NotChecked.
    /// </summary>
    public static async Task<ReviewPlan> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        Timeline? data;
        try
        {
            data = await JsonSerializer.DeserializeAsync<Timeline>(file, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid review timeline at {error.Path}.", error);
        }
        if (data == null) throw new InvalidDataException("Expected a Reel timeline.");
        cancellationToken.ThrowIfCancellationRequested();
        return ReadPlan(data);
    }

    /// <summary>
    /// Render a new PNG using a caller-supplied frame reader. Requires an initialized
    /// Avalonia renderer. The destination must not exist. Returns the full output path.
    /// </summary>
    public async Task<string> SaveContactSheetAsync(
        string outputPath, ReviewFrameReader read, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(read);
        cancellationToken.ThrowIfCancellationRequested();
        using var sheet = new ContactSheet(this, Path.GetFullPath(outputPath));
        var indices = Array.AsReadOnly(Review.KeyFrames.Select(frame => frame.Index).ToArray());
        var next = 0;
        await read(indices, image =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (next >= indices.Count || image.Index != indices[next] || image.Size != Size)
            {
                throw new InvalidDataException($"Unexpected review image #{image.Index} ({image.Size}) at slot {next}.");
            }
            sheet.DrawVideoFrame(image.Pixels);
            next++;
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return sheet.Save();
    }

    private static ReviewPlan ReadPlan(Timeline data)
    {
        if (data.ReviewVersion is not (null or CurrentVersion))
        {
            throw new InvalidDataException($"Unsupported review version {data.ReviewVersion}.");
        }
        if (data.Width < 1 || data.Height < 1 || (long)data.Width * data.Height > Array.MaxLength / 4 ||
            data.Fps < 1 || data.FrameCount < 1)
        {
            throw new InvalidDataException("Expected positive frame count, frame rate and valid RGBA dimensions.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var regions = data.Regions ?? [];
        foreach (var region in regions)
        {
            if (region == null || string.IsNullOrWhiteSpace(region.Name) || !names.Add(region.Name) ||
                region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
                region.X > data.Width - region.Width || region.Y > data.Height - region.Height ||
                region.StartFrame < 0 || region.EndFrame > data.FrameCount || region.StartFrame >= region.EndFrame ||
                region.ChangedFrames == null)
            {
                throw new InvalidDataException("Invalid or duplicate review region.");
            }
            var last = Math.Max(0, region.StartFrame - 1);
            foreach (var index in region.ChangedFrames)
            {
                if (index <= last || index >= region.EndFrame) throw new InvalidDataException($"Invalid change in '{region.Name}'.");
                last = index;
            }
        }

        var review = data.Review;
        if (review == null && data.ReviewVersion == null && data.Markers != null)
        {
            review = LegacySelection(data.Markers, data.FrameCount);
        }
        if (review?.Status is not { } status || !Enum.IsDefined(status) ||
            review.KeyFrames is not { Length: > 0 and <= 9 } || review.Findings == null ||
            (status == ReviewStatus.NeedsReview) != (review.Findings.Length > 0))
        {
            throw new InvalidDataException("Missing or inconsistent review selection.");
        }
        var previous = -1;
        foreach (var frame in review.KeyFrames)
        {
            if (frame.Index <= previous || frame.Index >= data.FrameCount || string.IsNullOrWhiteSpace(frame.Caption) ||
                (frame.Region != null && !names.Contains(frame.Region)))
            {
                throw new InvalidDataException($"Invalid selected frame #{frame.Index}.");
            }
            previous = frame.Index;
        }
        foreach (var finding in review.Findings)
        {
            if (!Enum.IsDefined(finding.Kind) || !names.Contains(finding.Region) || finding.StartFrame < 0 ||
                finding.EndFrame > data.FrameCount || finding.StartFrame >= finding.EndFrame ||
                finding.ObservedFrames < 0 || finding.LimitFrames < 0)
            {
                throw new InvalidDataException($"Invalid finding for '{finding.Region}'.");
            }
        }

        var selection = new TakeReview(status, review.Findings, review.KeyFrames);
        return new ReviewPlan(new PixelSize(data.Width, data.Height), data.Fps, data.FrameCount, selection, regions);
    }

    private static Selection LegacySelection(ShotMarker[] markers, int count)
    {
        var frames = new SortedDictionary<int, ReviewFrame> { [count - 1] = new(count - 1, "Final frame", null) };
        frames.TryAdd(0, new ReviewFrame(0, "First frame", null));
        foreach (var marker in markers)
        {
            if (marker.Frame < 0 || marker.Frame > count || string.IsNullOrWhiteSpace(marker.Name))
            {
                throw new InvalidDataException("Invalid timeline marker.");
            }
            if (marker.Frame < count && frames.Count < 9)
            {
                frames.TryAdd(marker.Frame, new ReviewFrame(marker.Frame, marker.Name, null));
            }
        }
        return new Selection(ReviewStatus.NotChecked, [], [.. frames.Values]);
    }

    // Deserialize the subset the sheet consumes. Reconstructing Take would also invent
    // capture provenance (notably Stopwatch.Frequency) on a different host.
    private sealed record Timeline(
        int? ReviewVersion, int Width, int Height, int Fps, int FrameCount,
        Track[]? Regions, Selection? Review, ShotMarker[]? Markers);

    private sealed record Selection(ReviewStatus? Status, ReviewFinding[] Findings, ReviewFrame[] KeyFrames);

    internal sealed record Track(
        string Name, int X, int Y, int Width, int Height, int StartFrame, int EndFrame,
        IReadOnlyList<int> ChangedFrames)
    {
        public int? LastChangedFrame => ChangedFrames.Count == 0 ? null : ChangedFrames[^1];
        public int TailFrames => EndFrame - (LastChangedFrame + 1 ?? Math.Max(1, StartFrame));
    }
}
