using Quintessentia.Models;

namespace Quintessentia.Services.Contracts
{
    public interface IValidationService
    {
        bool IsValidUrl(string url);
        bool IsValidAudioUrl(string audioUrl);
        (bool isValid, string? message) ValidateAudioUrl(string audioUrl);
        AzureOpenAISettings? CreateCustomSettings(
            string? settingsEndpoint, 
            string? settingsKey, 
            string? settingsWhisperDeployment,
            string? settingsGptDeployment, 
            string? settingsTtsDeployment,
            float? settingsTtsSpeedRatio, 
            string? settingsTtsResponseFormat,
            bool? settingsEnableAutoplay);
    }
}