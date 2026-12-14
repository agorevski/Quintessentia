using Quintessentia.Models;

namespace Quintessentia.Services.Contracts
{
    public interface IAudioService
    {
        Task<string> GetOrDownloadEpisodeAsync(string episodeId, CancellationToken cancellationToken = default);
        Task<bool> IsEpisodeCachedAsync(string episodeId, CancellationToken cancellationToken = default);
        Task<string> DownloadEpisodeAsync(string url, string cacheKey, CancellationToken cancellationToken = default);
        string GetCachedEpisodePath(string episodeId);

        /// <summary>
        /// Returns a cached summary or processes the episode once, using the original URL on a cache miss.
        /// </summary>
        /// <param name="episodeId">An HTTP(S) URL or an existing cache key.</param>
        /// <param name="progressCallback">Awaited once per intermediate stage, in order.</param>
        /// <param name="cancellationToken">Cancellation token</param>
        Task<AudioProcessResult> ProcessAndSummarizeEpisodeAsync(
            string episodeId, Func<ProcessingStatus, Task>? progressCallback = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets the path to a cached summary MP3 file
        /// </summary>
        /// <param name="episodeId">The episode ID or cache key</param>
        /// <returns>Path to the summary MP3 file</returns>
        string GetSummaryPath(string episodeId);

        /// <summary>
        /// Checks if a summary MP3 exists in cache
        /// </summary>
        /// <param name="episodeId">The episode ID or cache key</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>True if summary exists, false otherwise</returns>
        Task<bool> IsSummaryCachedAsync(string episodeId, CancellationToken cancellationToken = default);
    }
}
