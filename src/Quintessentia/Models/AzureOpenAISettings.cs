namespace Quintessentia.Models
{
    public class AzureOpenAISettings
    {
        public string? Endpoint { get; set; }
        public string? Key { get; set; }
        public string? WhisperDeployment { get; set; }
        public string? GptDeployment { get; set; }
        public string? TtsDeployment { get; set; }
        
        // TTS specific settings
        public float? TtsSpeedRatio { get; set; }
        public string? TtsResponseFormat { get; set; }
        public bool? EnableAutoplay { get; set; }

        public bool HasAnyOverride()
        {
            return !string.IsNullOrWhiteSpace(Endpoint) ||
                   !string.IsNullOrWhiteSpace(Key) ||
                   !string.IsNullOrWhiteSpace(WhisperDeployment) ||
                   !string.IsNullOrWhiteSpace(GptDeployment) ||
                   !string.IsNullOrWhiteSpace(TtsDeployment) ||
                   TtsSpeedRatio.HasValue ||
                   !string.IsNullOrWhiteSpace(TtsResponseFormat) ||
                   EnableAutoplay.HasValue;
        }

        public static AzureOpenAISettings? CreateFromParameters(
            string? endpoint, string? key, string? whisperDeployment,
            string? gptDeployment, string? ttsDeployment, float? ttsSpeedRatio,
            string? ttsResponseFormat, bool? enableAutoplay)
        {
            if (!string.IsNullOrWhiteSpace(endpoint) ||
                !string.IsNullOrWhiteSpace(key) ||
                !string.IsNullOrWhiteSpace(whisperDeployment) ||
                !string.IsNullOrWhiteSpace(gptDeployment) ||
                !string.IsNullOrWhiteSpace(ttsDeployment) ||
                ttsSpeedRatio.HasValue ||
                !string.IsNullOrWhiteSpace(ttsResponseFormat) ||
                enableAutoplay.HasValue)
            {
                return new AzureOpenAISettings
                {
                    Endpoint = endpoint,
                    Key = key,
                    WhisperDeployment = whisperDeployment,
                    GptDeployment = gptDeployment,
                    TtsDeployment = ttsDeployment,
                    TtsSpeedRatio = ttsSpeedRatio,
                    TtsResponseFormat = ttsResponseFormat,
                    EnableAutoplay = enableAutoplay
                };
            }
            return null;
        }
    }
}
