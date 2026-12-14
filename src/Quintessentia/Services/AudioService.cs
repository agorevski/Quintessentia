using Quintessentia.Constants;
using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Services
{
    /// <summary>
    /// Service for downloading, caching, and processing audio files.
    /// </summary>
    public class AudioService : IAudioService
    {
        private const int DefaultRequestTimeoutSeconds = 300;
        private readonly ILogger<AudioService> _logger;
        private readonly HttpClient _httpClient;
        private readonly IAzureOpenAIService _azureOpenAIService;
        private readonly IStorageService _storageService;
        private readonly IMetadataService _metadataService;
        private readonly IStorageConfiguration _storageConfiguration;
        private readonly ICacheKeyService _cacheKeyService;
        private readonly string _tempDirectory;

        public AudioService(
            ILogger<AudioService> logger,
            IHttpClientFactory httpClientFactory,
            IAzureOpenAIService azureOpenAIService,
            IStorageService storageService,
            IMetadataService metadataService,
            IStorageConfiguration storageConfiguration,
            ICacheKeyService cacheKeyService)
        {
            _logger = logger;
            _httpClient = httpClientFactory.CreateClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(DefaultRequestTimeoutSeconds);
            _azureOpenAIService = azureOpenAIService;
            _storageService = storageService;
            _metadataService = metadataService;
            _storageConfiguration = storageConfiguration;
            _cacheKeyService = cacheKeyService;

            // Use system temp directory for processing
            _tempDirectory = Path.GetTempPath();
            _logger.LogInformation("Using temp directory: {TempDirectory}", _tempDirectory);
        }

        public async Task<string> GetOrDownloadEpisodeAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                throw new ArgumentException("Episode ID/URL cannot be null or empty.", nameof(episodeId));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);
            var wasCached = await _metadataService.EpisodeExistsAsync(cacheKey, cancellationToken);
            var tempPath = GetTempFilePath(cacheKey, ".mp3");
            await FetchEpisodeAsync(episodeId, cacheKey, wasCached, tempPath, cancellationToken);
            return tempPath;
        }

        private async Task FetchEpisodeAsync(string episodeId, string cacheKey, bool wasCached, string tempPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (wasCached)
            {
                _logger.LogInformation("Episode found in cache: {CacheKey}", cacheKey);

                // Download to temp file for processing
                var containerName = _storageConfiguration.GetContainerName("Episodes");
                try
                {
                    await _storageService.DownloadToFileAsync(containerName, $"{cacheKey}.mp3", tempPath, cancellationToken);
                }
                catch
                {
                    CleanupFile(tempPath);
                    throw;
                }
                return;
            }

            if (!Uri.TryCreate(episodeId, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new FileNotFoundException("The episode is not cached and no source URL is available.");
            }

            _logger.LogInformation("Episode not in cache, downloading from URL...");
            await DownloadEpisodeToFileAsync(episodeId, cacheKey, tempPath, cancellationToken);
        }

        public async Task<bool> IsEpisodeCachedAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);
            return await _metadataService.EpisodeExistsAsync(cacheKey, cancellationToken);
        }

        public string GetCachedEpisodePath(string episodeId)
        {
            // Return a temp path where the file will be downloaded when needed
            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);
            return GetTempFilePath(cacheKey, ".mp3");
        }

        public Task<string> DownloadEpisodeAsync(string url, string cacheKey, CancellationToken cancellationToken = default)
            => DownloadEpisodeToFileAsync(url, cacheKey, GetTempFilePath(cacheKey, ".mp3"), cancellationToken);

        private async Task<string> DownloadEpisodeToFileAsync(string url, string cacheKey, string tempPath, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Download the actual MP3 file from the URL to temp location
                await DownloadMp3FileAsync(url, tempPath, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Upload to blob storage
                var containerName = _storageConfiguration.GetContainerName("Episodes");
                var blobPath = $"{cacheKey}.mp3";
                await _storageService.UploadFileAsync(containerName, blobPath, tempPath, cancellationToken);

                // Get file size
                var fileInfo = new FileInfo(tempPath);

                // Save metadata to blob storage
                var episode = new AudioEpisode
                {
                    CacheKey = cacheKey,
                    OriginalUrl = url,
                    BlobPath = $"{containerName}/{blobPath}",
                    FileSize = fileInfo.Length,
                    DownloadDate = DateTime.UtcNow
                };

                await _metadataService.SaveEpisodeMetadataAsync(episode, cancellationToken);

                _logger.LogInformation("Successfully downloaded and cached episode: {CacheKey}", cacheKey);
                return tempPath;
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Error downloading episode from URL");
                }

                CleanupFile(tempPath);
                throw;
            }
        }

        private async Task DownloadMp3FileAsync(string url, string filePath, CancellationToken cancellationToken = default)
        {
            // ResponseHeadersRead ends HttpClient's timeout before the body is streamed.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(DefaultRequestTimeoutSeconds));
            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();

            static void CheckDownloadSize(long bytes)
            {
                if (bytes > AudioProcessingConstants.MaxDownloadFileSizeBytes)
                {
                    throw new InvalidOperationException("File size exceeds maximum allowed download size.");
                }
            }

            if (response.Content.Headers.ContentLength is long contentLength)
            {
                CheckDownloadSize(contentLength);
            }

            // Signed links and binary downloads need not use an audio MIME type or .mp3 extension.
            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (string.Equals(contentType, "text/html", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(contentType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The audio URL returned a web page.");
            }
            if (contentType is not null && !contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Content type is {ContentType}, expected audio/*", contentType);
            }

            await using var contentStream = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);
            var buffer = new byte[81920];
            int bytesRead;
            while ((bytesRead = await contentStream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                CheckDownloadSize(fileStream.Position + bytesRead);
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), timeout.Token);
            }
            if (fileStream.Length == 0)
            {
                throw new InvalidDataException("The audio response was empty.");
            }

            _logger.LogInformation("Successfully downloaded {Bytes} bytes", fileStream.Length);
        }

        /// <inheritdoc/>
        public async Task<AudioProcessResult> ProcessAndSummarizeEpisodeAsync(
            string episodeId,
            Func<ProcessingStatus, Task>? progressCallback = null,
            AzureOpenAISettings? settings = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);

            async Task ReportAsync(ProcessingStatus status)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (progressCallback != null)
                {
                    await progressCallback(status);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            _logger.LogInformation(
                "Starting AI processing pipeline for episode: {CacheKey}",
                cacheKey);

            var summaryWasCached = await _metadataService.SummaryExistsAsync(cacheKey, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (summaryWasCached)
            {
                _logger.LogInformation("Summary found in cache: {CacheKey}", cacheKey);
                return new AudioProcessResult
                {
                    Success = true,
                    EpisodeId = cacheKey,
                    Message = "Summary retrieved from cache",
                    FilePath = "cached",
                    WasCached = true,
                    SummaryWasCached = true,
                    SummaryAudioPath = "available"
                };
            }

            var wasCached = await _metadataService.EpisodeExistsAsync(cacheKey, cancellationToken);
            await ReportAsync(new ProcessingStatus
            {
                StageEnum = ProcessingStage.Downloading,
                Message = wasCached ? "Retrieving episode from cache..." : "Downloading episode...",
                Progress = ProcessingProgress.Downloading,
                EpisodeId = cacheKey,
                WasCached = wasCached
            });

            // Concurrent requests for one episode must not delete each other's working files.
            var workId = $"{cacheKey}_{Guid.NewGuid():N}";
            var episodePath = GetTempFilePath(workId, ".mp3");
            var tempSummaryAudioPath = GetTempFilePath(workId, "_summary.mp3");
            await FetchEpisodeAsync(episodeId, cacheKey, wasCached, episodePath, cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(episodePath))
                {
                    throw new FileNotFoundException("Episode file not found.");
                }
                if (new FileInfo(episodePath).Length == 0)
                {
                    throw new InvalidDataException("The cached episode was empty.");
                }

                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Downloaded,
                    Message = wasCached ? "Episode retrieved from cache" : "Episode downloaded",
                    Progress = ProcessingProgress.Downloaded,
                    EpisodeId = cacheKey,
                    WasCached = wasCached
                });

                // Step 1: Transcribe audio to text
                _logger.LogInformation("Step 1/3: Transcribing audio to text...");
                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Transcribing,
                    Message = "Transcribing audio...",
                    Progress = ProcessingProgress.Transcribing,
                    EpisodeId = cacheKey
                });

                var transcript = await _azureOpenAIService.TranscribeAudioAsync(episodePath, settings, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Save transcript to blob storage
                var transcriptsContainer = _storageConfiguration.GetContainerName("Transcripts");
                var transcriptBlobName = $"{cacheKey}_transcript.txt";
                using (var transcriptStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(transcript)))
                {
                    await _storageService.UploadStreamAsync(transcriptsContainer, transcriptBlobName, transcriptStream, cancellationToken);
                }

                var transcriptWordCount = transcript.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Transcribed,
                    Message = $"Transcription complete ({transcriptWordCount:N0} words)",
                    Progress = ProcessingProgress.Transcribed,
                    EpisodeId = cacheKey,
                    TranscriptWordCount = transcriptWordCount
                });

                // Step 2: Summarize transcript with GPT
                _logger.LogInformation("Step 2/3: Summarizing transcript with GPT...");
                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Summarizing,
                    Message = "Writing the summary...",
                    Progress = ProcessingProgress.Summarizing,
                    EpisodeId = cacheKey,
                    TranscriptWordCount = transcriptWordCount
                });

                var summary = await _azureOpenAIService.SummarizeTranscriptAsync(transcript, settings, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Save summary text to blob storage
                var summaryTextBlobName = $"{cacheKey}_summary.txt";
                using (var summaryTextStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(summary)))
                {
                    await _storageService.UploadStreamAsync(transcriptsContainer, summaryTextBlobName, summaryTextStream, cancellationToken);
                }

                var summaryWordCount = summary.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Summarized,
                    Message = $"Summary complete ({summaryWordCount:N0} words)",
                    Progress = ProcessingProgress.Summarized,
                    EpisodeId = cacheKey,
                    TranscriptWordCount = transcriptWordCount,
                    SummaryWordCount = summaryWordCount,
                    SummaryText = summary
                });

                // Step 3: Generate speech from summary
                _logger.LogInformation("Step 3/3: Generating speech from summary...");
                await ReportAsync(new ProcessingStatus
                {
                    StageEnum = ProcessingStage.GeneratingSpeech,
                    Message = "Creating the audio summary...",
                    Progress = ProcessingProgress.GeneratingSpeech,
                    EpisodeId = cacheKey,
                    TranscriptWordCount = transcriptWordCount,
                    SummaryWordCount = summaryWordCount
                });

                // Generate speech to temp file
                await _azureOpenAIService.GenerateSpeechAsync(summary, tempSummaryAudioPath, settings, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Upload summary audio to blob storage
                var summariesContainer = _storageConfiguration.GetContainerName("Summaries");
                var summaryAudioBlobName = $"{cacheKey}_summary.mp3";
                await _storageService.UploadFileAsync(summariesContainer, summaryAudioBlobName, tempSummaryAudioPath, cancellationToken);

                // Save summary metadata to blob storage
                var audioSummary = new AudioSummary
                {
                    CacheKey = cacheKey,
                    TranscriptBlobPath = $"{transcriptsContainer}/{transcriptBlobName}",
                    SummaryTextBlobPath = $"{transcriptsContainer}/{summaryTextBlobName}",
                    SummaryAudioBlobPath = $"{summariesContainer}/{summaryAudioBlobName}",
                    TranscriptWordCount = transcriptWordCount,
                    SummaryWordCount = summaryWordCount,
                    ProcessedDate = DateTime.UtcNow
                };

                await _metadataService.SaveSummaryMetadataAsync(cacheKey, audioSummary, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogInformation("Full AI processing pipeline completed successfully for episode: {CacheKey}", cacheKey);

                return new AudioProcessResult
                {
                    Success = true,
                    Message = "Episode processed and summarized successfully",
                    EpisodeId = cacheKey,
                    FilePath = "cached",
                    WasCached = wasCached,
                    TranscriptWordCount = transcriptWordCount,
                    SummaryWordCount = summaryWordCount,
                    SummaryText = summary,
                    SummaryAudioPath = "available"
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error in AI processing pipeline for episode: {CacheKey}", cacheKey);
                throw;
            }
            finally
            {
                CleanupFile(episodePath);
                CleanupFile(tempSummaryAudioPath);
            }
        }

        /// <inheritdoc/>
        public string GetSummaryPath(string episodeId)
        {
            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);
            return GetTempFilePath(cacheKey, "_summary.mp3");
        }

        /// <inheritdoc/>
        public async Task<bool> IsSummaryCachedAsync(string episodeId, CancellationToken cancellationToken = default)
        {
            var cacheKey = _cacheKeyService.GenerateFromUrl(episodeId);
            return await _metadataService.SummaryExistsAsync(cacheKey, cancellationToken);
        }

        private string GetTempFilePath(string cacheKey, string suffix)
        {
            return Path.Combine(_tempDirectory, $"audio_{cacheKey}{suffix}");
        }

        private void CleanupFile(string filePath)
        {
            try
            {
                File.Delete(filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Unable to remove temporary audio file");
            }
        }
    }
}
