using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Services
{
    /// <summary>
    /// Service for querying episode and summary information.
    /// </summary>
    public class EpisodeQueryService : IEpisodeQueryService
    {
        private readonly IStorageService _storageService;
        private readonly IMetadataService _metadataService;
        private readonly IStorageConfiguration _storageConfiguration;
        private readonly ICacheKeyService _cacheKeyService;
        private readonly ILogger<EpisodeQueryService> _logger;

        public EpisodeQueryService(
            IStorageService storageService,
            IMetadataService metadataService,
            IStorageConfiguration storageConfiguration,
            ICacheKeyService cacheKeyService,
            ILogger<EpisodeQueryService> logger)
        {
            _storageService = storageService;
            _metadataService = metadataService;
            _storageConfiguration = storageConfiguration;
            _cacheKeyService = cacheKeyService;
            _logger = logger;
        }

        /// <inheritdoc/>
        public async Task<AudioProcessResult> GetResultAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                throw new ArgumentException("Episode ID is required.", nameof(episodeId));
            }

            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);

            cancellationToken.ThrowIfCancellationRequested();

            // Check if episode exists
            if (!await _metadataService.EpisodeExistsAsync(cacheKey, cancellationToken))
            {
                throw new FileNotFoundException($"Episode not found: {cacheKey}");
            }

            var hasAudio = await _metadataService.SummaryExistsAsync(cacheKey, cancellationToken);
            AudioSummary? metadata = null;

            if (hasAudio)
            {
                try
                {
                    metadata = await _metadataService.GetSummaryMetadataAsync(cacheKey, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not load summary metadata for episode: {CacheKey}", cacheKey);
                }
            }

            string? summaryText = null;
            try
            {
                var container = _storageConfiguration.GetContainerName("Transcripts");
                var blobName = $"{cacheKey}_summary.txt";

                // Text is saved before narration, so it can still be read if audio generation failed.
                if (hasAudio || await _storageService.ExistsAsync(container, blobName, cancellationToken))
                {
                    using var stream = new MemoryStream();
                    await _storageService.DownloadToStreamAsync(container, blobName, stream, cancellationToken);
                    stream.Position = 0;
                    using var reader = new StreamReader(stream);
                    summaryText = (await reader.ReadToEndAsync(cancellationToken)).Trim();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not load summary text for episode: {CacheKey}", cacheKey);
            }

            return new AudioProcessResult
            {
                Success = true,
                Message = "Episode processed successfully",
                EpisodeId = cacheKey,
                FilePath = "cached",
                WasCached = true,
                SummaryAudioPath = hasAudio ? "available" : null,
                SummaryWasCached = hasAudio,
                SummaryText = summaryText,
                TranscriptWordCount = metadata?.TranscriptWordCount,
                SummaryWordCount = metadata?.SummaryWordCount
            };
        }

        /// <summary>
        /// Gets a stream for downloading an episode audio file.
        /// <para>
        /// <b>Important:</b> The caller is responsible for disposing the returned stream.
        /// </para>
        /// </summary>
        /// <inheritdoc/>
        public async Task<Stream> GetEpisodeStreamAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                throw new ArgumentException("Episode ID is required.", nameof(episodeId));
            }

            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);

            cancellationToken.ThrowIfCancellationRequested();

            // Check if episode exists
            if (!await _metadataService.EpisodeExistsAsync(cacheKey, cancellationToken))
            {
                throw new FileNotFoundException($"Episode not found: {cacheKey}");
            }

            // Stream from blob storage - caller is responsible for disposing
            var containerName = _storageConfiguration.GetContainerName("Episodes");
            var blobName = $"{cacheKey}.mp3";

            return await _storageService.OpenReadAsync(containerName, blobName, cancellationToken);
        }

        /// <summary>
        /// Gets a stream for downloading a summary audio file.
        /// <para>
        /// <b>Important:</b> The caller is responsible for disposing the returned stream.
        /// </para>
        /// </summary>
        /// <inheritdoc/>
        public async Task<Stream> GetSummaryStreamAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                throw new ArgumentException("Episode ID is required.", nameof(episodeId));
            }

            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);

            cancellationToken.ThrowIfCancellationRequested();

            // Check if summary exists
            if (!await _metadataService.SummaryExistsAsync(cacheKey, cancellationToken))
            {
                throw new FileNotFoundException($"Summary not found: {cacheKey}");
            }

            // Stream from blob storage - caller is responsible for disposing
            var containerName = _storageConfiguration.GetContainerName("Summaries");
            var blobName = $"{cacheKey}_summary.mp3";

            return await _storageService.OpenReadAsync(containerName, blobName, cancellationToken);
        }
    }
}
