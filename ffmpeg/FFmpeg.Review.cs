namespace Reel.Avalonia;

public static partial class FFmpeg
{
    /// <summary>
    /// Decode the take's selected frames and save a sibling .review.png.
    /// Requires an initialized Avalonia renderer. Returns the new file's full path.
    /// </summary>
    public static Task<string> SaveContactSheetAsync(
        Take take,
        string videoPath,
        string executable = "ffmpeg",
        CancellationToken cancellationToken = default) =>
        SaveContactSheetAsync(ReviewPlan.FromTake(take), videoPath, executable: executable, cancellationToken: cancellationToken);

    /// <summary>
    /// Decode the selected review frames with an explicit input decoder profile.
    /// </summary>
    public static Task<string> SaveContactSheetAsync(
        Take take,
        string videoPath,
        FFmpegDecoder decoder,
        string executable = "ffmpeg",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        return SaveContactSheetAsync(
            ReviewPlan.FromTake(take), videoPath, decoder, executable: executable, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Render a review from a saved or in-memory plan and a completed local video.
    /// Requires an initialized Avalonia renderer. Defaults to a sibling .review.png.
    /// </summary>
    public static Task<string> SaveContactSheetAsync(
        ReviewPlan plan,
        string videoPath,
        FFmpegDecoder? decoder = null,
        string? outputPath = null,
        string executable = "ffmpeg",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        return plan.SaveContactSheetAsync(
            outputPath ?? Path.ChangeExtension(videoPath, ".review.png"),
            (indices, consume, token) => ReadFramesAsync(videoPath, indices, consume, plan, decoder, executable, token),
            cancellationToken);
    }

    /// <summary>
    /// Read distinct, ascending, zero-based display indices in one pass without an Avalonia
    /// renderer. Pixels are borrowed until consume returns. A plan verifies dimensions and
    /// removes encoder padding; without one, the full decoded image is returned.
    /// </summary>
    public static Task ReadFramesAsync(
        string videoPath,
        IReadOnlyList<int> indices,
        Action<ReviewImage> consume,
        ReviewPlan? plan = null,
        FFmpegDecoder? decoder = null,
        string executable = "ffmpeg",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        var selected = ReviewDecoder.SelectIndices(videoPath, indices, consume, plan, cancellationToken);
        return ReviewDecoder.ReadImagesAsync(videoPath, executable, plan?.Size, selected, consume, cancellationToken, decoder);
    }
}
