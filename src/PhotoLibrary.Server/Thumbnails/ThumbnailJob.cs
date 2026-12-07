namespace PhotoLibrary.Server.Thumbnails;

/// <summary>
/// Runs thumbnail batches one after the other until no photo is waiting any more.
/// </summary>
public sealed class ThumbnailJob(IServiceScopeFactory scopeFactory)
{
    /// <summary>
    /// Runs batches until there is nothing left to do, then returns.
    /// It stops in two cases:
    /// <list type="bullet">
    /// <item>No waiting photo or video was found. (Without FFmpeg, waiting VIDEOS are not counted: they
    /// stay Pending until a server start that finds FFmpeg.)</item>
    /// <item>A batch made no progress: every photo in it had a problem that may pass (for example,
    /// disk full). Trying again at once would only repeat the same error, so we wait for the next timer tick.</item>
    /// </list>
    /// </summary>
    /// <returns>All batches added together.</returns>
    public async Task<ThumbnailBatchResult> RunUntilDoneAsync(CancellationToken cancellationToken)
    {
        var total = new ThumbnailBatchResult(0, 0, 0);

        while (true)
        {
            // A new scope (and so a new database context) for each batch, so the context does not
            // keep thousands of finished rows in memory during a big backup.
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<ThumbnailService>();

            var batch = await service.ProcessBatchAsync(cancellationToken);
            total = total.Plus(batch);

            var madeProgress = batch.Ready + batch.Failed > 0;
            if (batch.Total == 0 || !madeProgress)
            {
                return total;
            }
        }
    }
}
