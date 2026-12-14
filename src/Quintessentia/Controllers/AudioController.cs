using Microsoft.AspNetCore.Mvc;
using Quintessentia.Models;
using Quintessentia.Services.Contracts;
using System.Text;
using System.Text.Json;

namespace Quintessentia.Controllers
{
    public class AudioController : Controller
    {
        private readonly IAudioService _audioService;
        private readonly IEpisodeQueryService _episodeQueryService;
        private readonly IProcessingProgressService _progressService;
        private readonly ICacheKeyService _cacheKeyService;
        private readonly IValidationService _validationService;
        private readonly ILogger<AudioController> _logger;

        public AudioController(
            IAudioService audioService,
            IEpisodeQueryService episodeQueryService,
            IProcessingProgressService progressService,
            ICacheKeyService cacheKeyService,
            IValidationService validationService,
            ILogger<AudioController> logger)
        {
            _audioService = audioService;
            _episodeQueryService = episodeQueryService;
            _progressService = progressService;
            _cacheKeyService = cacheKeyService;
            _validationService = validationService;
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
                    return BadRequest(message);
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
                        return BadRequest("Failed to download or retrieve episode.");
                    }
                }

                return View("Result", new AudioProcessResult
                {
                    Success = true,
                    Message = wasCached ? "Episode retrieved from cache" : "Episode downloaded successfully",
                    EpisodeId = cacheKey,
                    FilePath = "cached",
                    WasCached = wasCached
                });
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return View("Error", new ErrorViewModel { Message = ProcessingError(ex) });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Download(string episodeId, CancellationToken cancellationToken)
        {
            try
            {
                var stream = await _episodeQueryService.GetEpisodeStreamAsync(episodeId, cancellationToken);
                return File(stream, "audio/mpeg", $"{episodeId}.mp3");
            }
            catch (FileNotFoundException)
            {
                return NotFound("Episode not found.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error downloading episode: {EpisodeId}", episodeId);
                return NotFound("Episode not found.");
            }
        }

        [HttpPost]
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
                var result = await RunPipelineAsync(audioUrl, _ => Task.CompletedTask,
                    settingsEndpoint, settingsKey, settingsWhisperDeployment, settingsGptDeployment,
                    settingsTtsDeployment, settingsTtsSpeedRatio, settingsTtsResponseFormat, settingsEnableAutoplay);
                if (!result.Success)
                {
                    return BadRequest(result.Message);
                }

                if (result.SummaryWasCached)
                {
                    // Unlike the streaming client, the regular form renders the result immediately.
                    var saved = await _episodeQueryService.GetResultAsync(result.EpisodeId, cancellationToken);
                    saved.Message = result.Message;
                    saved.ProcessingDuration = result.ProcessingDuration;
                    result = saved;
                }

                return View("Result", result);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return View("Error", new ErrorViewModel { Message = ProcessingError(ex) });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Result(string episodeId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _episodeQueryService.GetResultAsync(episodeId, cancellationToken);
                return View(result);
            }
            catch (FileNotFoundException)
            {
                return NotFound("Episode not found.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error loading result for episode: {EpisodeId}", episodeId);
                return View("Error", new ErrorViewModel { Message = "An error occurred while loading the result." });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadSummary(string episodeId, CancellationToken cancellationToken)
        {
            try
            {
                var stream = await _episodeQueryService.GetSummaryStreamAsync(episodeId, cancellationToken);
                return File(stream, "audio/mpeg", $"{episodeId}_summary.mp3", enableRangeProcessing: true);
            }
            catch (FileNotFoundException)
            {
                return NotFound("Summary not found.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error downloading summary: {EpisodeId}", episodeId);
                return NotFound("Summary not found.");
            }
        }

        [HttpGet, HttpPost]
        public async Task ProcessAndSummarizeStream(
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
            Response.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache";
            Response.Headers.Connection = "keep-alive";
            var cancellationToken = HttpContext.RequestAborted;

            ProcessingStatus terminal;
            try
            {
                var result = await RunPipelineAsync(audioUrl, SendStatusUpdate,
                    settingsEndpoint, settingsKey, settingsWhisperDeployment, settingsGptDeployment,
                    settingsTtsDeployment, settingsTtsSpeedRatio, settingsTtsResponseFormat, settingsEnableAutoplay);
                terminal = result.Success ? new ProcessingStatus
                {
                    Stage = "complete",
                    Message = result.Message,
                    Progress = 100,
                    IsComplete = true,
                    EpisodeId = result.EpisodeId,
                    WasCached = result.WasCached,
                    SummaryAudioPath = result.SummaryAudioPath,
                    TranscriptWordCount = result.TranscriptWordCount,
                    SummaryWordCount = result.SummaryWordCount,
                    SummaryText = result.SummaryText,
                    ProcessingDuration = result.ProcessingDuration
                } : ErrorStatus(result.Message);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Streaming processing was cancelled by client disconnect");
                return;
            }
            catch (Exception ex)
            {
                terminal = ErrorStatus(ProcessingError(ex));
            }

            try
            {
                await SendStatusUpdate(terminal);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Client disconnected before receiving the final update");
            }
        }

        private Task<AudioProcessResult> RunPipelineAsync(
            string audioUrl, Func<ProcessingStatus, Task> onProgress,
            string? endpoint, string? key, string? whisper, string? gpt, string? tts,
            float? speed, string? format, bool? autoplay)
        {
            var settings = _validationService.CreateCustomSettings(endpoint, key, whisper, gpt, tts, speed, format, autoplay);
            if (settings != null)
            {
                HttpContext.Items["AzureOpenAISettings"] = settings;
                _logger.LogInformation("Using custom Azure OpenAI settings for this request");
            }

            return _progressService.ProcessWithProgressAsync(audioUrl, settings, onProgress, HttpContext.RequestAborted);
        }

        private string ProcessingError(Exception ex)
        {
            _logger.LogError(ex, "Error in audio processing pipeline");
            return ex switch
            {
                InvalidDataException => "That link returned a web page or an empty file. Please use a direct MP3 link.",
                HttpRequestException => "Failed to download the audio. Please check the URL and try again.",
                OperationCanceledException => "Processing timed out. Please try again.",
                _ => "An error occurred while processing the audio. Please try again."
            };
        }

        private static ProcessingStatus ErrorStatus(string message) => new()
        {
            Stage = "error",
            Message = message,
            IsError = true,
            ErrorMessage = message
        };

        private async Task SendStatusUpdate(ProcessingStatus status)
        {
            var cancellationToken = HttpContext.RequestAborted;
            cancellationToken.ThrowIfCancellationRequested();
            var json = JsonSerializer.Serialize(status, JsonSerializerOptions.Web);
            await Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"), cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }
}
