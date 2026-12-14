using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Services
{
    public class ValidationService : IValidationService
    {
        private readonly ILogger<ValidationService> _logger;

        public ValidationService(ILogger<ValidationService> logger)
        {
            _logger = logger;
        }

        public bool IsValidUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return false;

            return true;
        }

        public bool IsValidAudioUrl(string audioUrl)
        {
            if (string.IsNullOrWhiteSpace(audioUrl))
                return false;

            return IsValidUrl(audioUrl);
        }

        public (bool isValid, string? message) ValidateAudioUrl(string audioUrl)
        {
            if (string.IsNullOrWhiteSpace(audioUrl))
            {
                return (false, "MP3 URL is required.");
            }

            if (!IsValidUrl(audioUrl))
            {
                return (false, "Invalid URL format. Please provide a valid HTTP or HTTPS URL.");
            }

            return (true, null);
        }

        public AzureOpenAISettings? CreateCustomSettings(
            string? settingsEndpoint, 
            string? settingsKey, 
            string? settingsWhisperDeployment,
            string? settingsGptDeployment, 
            string? settingsTtsDeployment,
            float? settingsTtsSpeedRatio, 
            string? settingsTtsResponseFormat,
            bool? settingsEnableAutoplay)
        {
            if (!string.IsNullOrWhiteSpace(settingsEndpoint) ||
                !string.IsNullOrWhiteSpace(settingsKey) ||
                !string.IsNullOrWhiteSpace(settingsWhisperDeployment) ||
                !string.IsNullOrWhiteSpace(settingsGptDeployment) ||
                !string.IsNullOrWhiteSpace(settingsTtsDeployment) ||
                settingsTtsSpeedRatio.HasValue ||
                !string.IsNullOrWhiteSpace(settingsTtsResponseFormat) ||
                settingsEnableAutoplay.HasValue)
            {
                return new AzureOpenAISettings
                {
                    Endpoint = settingsEndpoint,
                    Key = settingsKey,
                    WhisperDeployment = settingsWhisperDeployment,
                    GptDeployment = settingsGptDeployment,
                    TtsDeployment = settingsTtsDeployment,
                    TtsSpeedRatio = settingsTtsSpeedRatio,
                    TtsResponseFormat = settingsTtsResponseFormat,
                    EnableAutoplay = settingsEnableAutoplay
                };
            }
            return null;
        }
    }
}