using System.Diagnostics;
using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Services
{
    /// <summary>
    /// Service for managing audio processing with real-time progress updates.
    /// </summary>
    public class ProcessingProgressService : IProcessingProgressService
    {
        private readonly IAudioService _audioService;
        private readonly IValidationService _validationService;
        private readonly ILogger<ProcessingProgressService> _logger;

        public ProcessingProgressService(
            IAudioService audioService,
            IValidationService validationService,
            ILogger<ProcessingProgressService> logger)
        {
            _audioService = audioService;
            _validationService = validationService;
            _logger = logger;
        }

        /// <inheritdoc/>
        public async Task<AudioProcessResult> ProcessWithProgressAsync(
            string audioUrl,
            AzureOpenAISettings? customSettings,
            Func<ProcessingStatus, Task> onProgress,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (isValid, message) = _validationService.ValidateAudioUrl(audioUrl);
            if (!isValid)
            {
                return new AudioProcessResult { Message = message! };
            }

            var stopwatch = Stopwatch.StartNew();
            var result = await _audioService.ProcessAndSummarizeEpisodeAsync(
                audioUrl.Trim(), onProgress, customSettings, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.SummaryText is { } summary)
            {
                // Remove surrounding emphasis without throwing away sentence punctuation.
                result.SummaryText = summary.Any(char.IsLetterOrDigit) ? summary.Trim().Trim('*').Trim() : string.Empty;
            }
            result.ProcessingDuration = stopwatch.Elapsed;
            _logger.LogInformation("Processed episode {CacheKey} in {Duration}", result.EpisodeId, result.ProcessingDuration);
            return result;
        }
    }
}
