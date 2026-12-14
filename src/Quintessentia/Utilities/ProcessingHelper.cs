namespace Quintessentia.Utilities
{
    public static class ProcessingHelper
    {
        public static async Task<(string? summaryText, int? transcriptWordCount, int? summaryWordCount)> LoadProcessingResultsAsync(
            string episodePath, string cacheKey, CancellationToken cancellationToken = default)
        {
            var transcriptPath = Path.Combine(Path.GetDirectoryName(episodePath)!, $"{cacheKey}_transcript.txt");
            var summaryTextPath = Path.Combine(Path.GetDirectoryName(episodePath)!, $"{cacheKey}_summary.txt");

            string? summaryText = null;
            int? transcriptWordCount = null;
            int? summaryWordCount = null;

            if (File.Exists(summaryTextPath))
            {
                summaryText = TextHelper.TrimNonAlphanumeric(await File.ReadAllTextAsync(summaryTextPath, cancellationToken));
                summaryWordCount = summaryText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            if (File.Exists(transcriptPath))
            {
                var transcript = await File.ReadAllTextAsync(transcriptPath, cancellationToken);
                transcriptWordCount = transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            return (summaryText, transcriptWordCount, summaryWordCount);
        }
    }
}
