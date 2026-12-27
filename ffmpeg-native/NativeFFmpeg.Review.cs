namespace Reel.Avalonia;

public static partial class NativeFFmpeg
{
    /// <summary>
    /// Decode the completed video's selected display frames and return the path to a new
    /// sibling .review.png. Requires an initialized Avalonia renderer. The decoder defaults
    /// to automatic selection from the source stream, regardless of how it was encoded.
    /// </summary>
    public static Task<string> SaveContactSheetAsync(
        Take take,
        string videoPath,
        FFmpegDecoder? decoder = null,
        CancellationToken cancellationToken = default) =>
        SaveContactSheetAsync(ReviewPlan.FromTake(take), videoPath, decoder, cancellationToken: cancellationToken);

    /// <summary>
    /// Render a review from a saved or in-memory plan and a completed local video.
    /// Requires an initialized Avalonia renderer. Defaults to a sibling .review.png.
    /// </summary>
    public static Task<string> SaveContactSheetAsync(
        ReviewPlan plan,
        string videoPath,
        FFmpegDecoder? decoder = null,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        return plan.SaveContactSheetAsync(
            outputPath ?? Path.ChangeExtension(videoPath, ".review.png"),
            (indices, consume, token) => ReadFramesAsync(videoPath, indices, consume, plan, decoder, token),
            cancellationToken);
    }

    /// <summary>
    /// Read distinct, ascending, zero-based display indices in process without an Avalonia
    /// renderer. Pixels are borrowed until consume returns. A plan verifies dimensions and
    /// removes encoder padding; without one, the full decoded image is returned.
    /// </summary>
    public static Task ReadFramesAsync(
        string videoPath,
        IReadOnlyList<int> indices,
        Action<ReviewImage> consume,
        ReviewPlan? plan = null,
        FFmpegDecoder? decoder = null,
        CancellationToken cancellationToken = default)
    {
        var selected = ReviewDecoder.SelectIndices(videoPath, indices, consume, plan, cancellationToken);
        return NativeReviewDecoder.ReadImagesAsync(
            videoPath, decoder ?? new FFmpegDecoder(), plan?.Size, selected, consume, cancellationToken);
    }
}
