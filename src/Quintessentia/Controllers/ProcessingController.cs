using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Controllers
{
    /// <summary>
    /// Controller responsible for audio processing operations.
    /// </summary>
    public class ProcessingController : BaseController
    {
        private readonly IAudioService _audioService;
        private readonly ICacheKeyService _cacheKeyService;
        private readonly IValidationService _validationService;
        private readonly IProcessingProgressService _progressService;
        private readonly IEpisodeQueryService _episodeQueryService;
        private readonly ILogger<ProcessingController> _logger;

        public ProcessingController(
            IAudioService audioService,
            ICacheKeyService cacheKeyService,
            IValidationService validationService,
            IProcessingProgressService progressService,
            IEpisodeQueryService episodeQueryService,
            ILogger<ProcessingController> logger)
        {
            _audioService = audioService;
            _cacheKeyService = cacheKeyService;
            _validationService = validationService;
            _progressService = progressService;
            _episodeQueryService = episodeQueryService;
            _logger = logger;
        }

        [HttpPost]
        public async Task<IActionResult> Process(string audioUrl, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (isValid, message) = _validationService.ValidateAudioUrl(audioUrl);
                if (!isValid)
                {
                    return CreateErrorResult(message ?? "Invalid URL.");
                }

                audioUrl = audioUrl.Trim();
                var cacheKey = _cacheKeyService.GenerateFromUrl(audioUrl);
                var wasCached = await _audioService.IsEpisodeCachedAsync(audioUrl, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!wasCached)
                {
                    var path = await _audioService.DownloadEpisodeAsync(audioUrl, cacheKey, cancellationToken);
                    if (string.IsNullOrEmpty(path))
                    {
                        return CreateErrorResult("Failed to download or retrieve episode.");
                    }
                }

                var result = new AudioProcessResult
                {
                    Success = true,
                    Message = wasCached ? "Episode retrieved from cache" : "Episode downloaded successfully",
                    EpisodeId = cacheKey,
                    FilePath = "cached",
                    WasCached = wasCached
                };

                return View("Result", result);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error downloading episode");
                return CreateErrorResult(ProcessingError(ex));
            }
        }

        [HttpPost]
        [EnableRateLimiting("processing")]
        public async Task<IActionResult> ProcessAndSummarize(
            string audioUrl,
            string? settingsEndpoint = null,
            string? settingsKey = null,
            string? settingsWhisperDeployment = null,
            string? settingsGptDeployment = null,
            string? settingsTtsDeployment = null,
            float? settingsTtsSpeedRatio = null,
            string? settingsTtsResponseFormat = null,
            bool? settingsEnableAutoplay = null)
        {
            var cancellationToken = HttpContext.RequestAborted;

            try
            {
                var settings = AzureOpenAISettings.CreateFromParameters(
                    settingsEndpoint, settingsKey, settingsWhisperDeployment,
                    settingsGptDeployment, settingsTtsDeployment, settingsTtsSpeedRatio,
                    settingsTtsResponseFormat, settingsEnableAutoplay);

                var result = await _progressService.ProcessWithProgressAsync(
                    audioUrl, settings, _ => Task.CompletedTask, cancellationToken);
                if (!result.Success)
                {
                    return CreateErrorResult(result.Message);
                }

                if (result.SummaryWasCached)
                {
                    // Unlike streaming clients, the form renders the saved text and counts immediately.
                    var saved = await _episodeQueryService.GetResultAsync(result.EpisodeId, cancellationToken);
                    saved.Message = result.Message;
                    saved.ProcessingDuration = result.ProcessingDuration;
                    result = saved;
                }

                return View("Result", result);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in audio processing pipeline");
                return CreateErrorResult(ProcessingError(ex));
            }
        }
    }
}
