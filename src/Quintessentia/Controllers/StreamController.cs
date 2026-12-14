using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Quintessentia.Constants;
using Quintessentia.Models;
using Quintessentia.Services.Contracts;
using System.Text;
using System.Text.Json;

namespace Quintessentia.Controllers
{
    /// <summary>
    /// Controller responsible for Server-Sent Events streaming operations.
    /// </summary>
    public class StreamController : BaseController
    {
        private readonly IProcessingProgressService _progressService;
        private readonly ILogger<StreamController> _logger;

        public StreamController(
            IProcessingProgressService progressService,
            ILogger<StreamController> logger)
        {
            _progressService = progressService;
            _logger = logger;
        }

        [HttpGet, HttpPost]
        [EnableRateLimiting("processing")]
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
                var settings = AzureOpenAISettings.CreateFromParameters(
                    settingsEndpoint, settingsKey, settingsWhisperDeployment,
                    settingsGptDeployment, settingsTtsDeployment, settingsTtsSpeedRatio,
                    settingsTtsResponseFormat, settingsEnableAutoplay);

                var result = await _progressService.ProcessWithProgressAsync(
                    audioUrl, settings, SendProgress, cancellationToken);
                terminal = result.Success ? new ProcessingStatus
                {
                    StageEnum = ProcessingStage.Complete,
                    Message = result.Message,
                    Progress = ProcessingProgress.Complete,
                    IsComplete = true,
                    EpisodeId = result.EpisodeId,
                    WasCached = result.WasCached,
                    SummaryAudioPath = result.SummaryAudioPath,
                    TranscriptWordCount = result.TranscriptWordCount,
                    SummaryWordCount = result.SummaryWordCount,
                    SummaryText = result.SummaryText,
                    ProcessingDuration = result.ProcessingDuration
                } : ProcessingStatus.CreateError(result.Message);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Streaming processing was cancelled by client disconnect");
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in streaming processing pipeline");
                terminal = ProcessingStatus.CreateError(ProcessingError(ex));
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

        // Only the final pipeline result determines the terminal event.
        private Task SendProgress(ProcessingStatus status) =>
            status.IsComplete || status.IsError || status.StageEnum is ProcessingStage.Complete or ProcessingStage.Error
                ? Task.CompletedTask
                : SendStatusUpdate(status);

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
