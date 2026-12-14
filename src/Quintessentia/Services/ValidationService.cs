using Quintessentia.Models;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Services
{
    public class ValidationService : IValidationService
    {
        private readonly IUrlValidator _urlValidator;

        public ValidationService(IUrlValidator urlValidator)
        {
            _urlValidator = urlValidator;
        }

        public bool IsValidUrl(string url) => _urlValidator.ValidateUrl(url, out _);

        public bool IsValidAudioUrl(string audioUrl) => ValidateAudioUrl(audioUrl).isValid;

        public (bool isValid, string? message) ValidateAudioUrl(string audioUrl)
        {
            if (string.IsNullOrWhiteSpace(audioUrl))
            {
                return (false, "MP3 URL is required.");
            }

            audioUrl = audioUrl.Trim();
            if (!_urlValidator.IsValidHttpUrl(audioUrl))
            {
                return (false, "Invalid URL format. Please provide a valid HTTP or HTTPS URL.");
            }

            var valid = _urlValidator.ValidateUrl(audioUrl, out var message);
            return (valid, message);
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
            return AzureOpenAISettings.CreateFromParameters(settingsEndpoint, settingsKey,
                settingsWhisperDeployment, settingsGptDeployment, settingsTtsDeployment,
                settingsTtsSpeedRatio, settingsTtsResponseFormat, settingsEnableAutoplay);
        }
    }
}