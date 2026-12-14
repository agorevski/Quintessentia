using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quintessentia.Models;
using Quintessentia.Services;
using Quintessentia.Services.Contracts;

namespace Quintessentia.Tests.Services
{
    public class ProcessingProgressServiceTests
    {
        private const string AudioUrl = "https://example.com/audio.mp3";
        private readonly Mock<IAudioService> _audio = new();
        private readonly ProcessingProgressService _service;

        public ProcessingProgressServiceTests()
        {
            _service = new ProcessingProgressService(_audio.Object,
                new ValidationService(new UrlValidator(NullLogger<UrlValidator>.Instance)),
                NullLogger<ProcessingProgressService>.Instance);
        }

        [Theory]
        [InlineData(null, "MP3 URL is required")]
        [InlineData("", "MP3 URL is required")]
        [InlineData("   ", "MP3 URL is required")]
        [InlineData("not-a-valid-url", "Invalid URL format")]
        [InlineData("ftp://example.com/audio.mp3", "Invalid URL format")]
        [InlineData("http://localhost/audio.mp3", "not allowed")]
        public async Task InvalidUrls_ReturnValidationMessageWithoutStartingWork(string? url, string message)
        {
            var result = await _service.ProcessWithProgressAsync(url!, null, _ => throw new InvalidOperationException());

            result.Success.Should().BeFalse();
            result.Message.Should().Contain(message);
            _audio.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Progress_IsForwardedInOrder_WithNoExtraDownloadOrTerminalEvent()
        {
            var stages = new List<string>();
            using var cts = new CancellationTokenSource();
            var settings = new AzureOpenAISettings { TtsSpeedRatio = 1.2f };
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), settings, cts.Token))
                .Returns(async (string url, Func<ProcessingStatus, Task> progress, AzureOpenAISettings? overrides, CancellationToken token) =>
                {
                    await progress(new ProcessingStatus { Stage = "downloading", WasCached = true });
                    await progress(new ProcessingStatus { Stage = "transcribing" });
                    return new AudioProcessResult
                    {
                        Success = true, EpisodeId = "key", WasCached = true,
                        SummaryAudioPath = "available", SummaryText = "A summary.",
                        TranscriptWordCount = 10, SummaryWordCount = 2
                    };
                });

            var result = await _service.ProcessWithProgressAsync($"  {AudioUrl}  ", settings, async status =>
            {
                await Task.Yield();
                stages.Add(status.Stage);
            }, cts.Token);

            stages.Should().Equal("downloading", "transcribing");
            result.Success.Should().BeTrue();
            result.WasCached.Should().BeTrue();
            result.EpisodeId.Should().Be("key");
            result.SummaryAudioPath.Should().Be("available");
            result.SummaryText.Should().Be("A summary.");
            result.TranscriptWordCount.Should().Be(10);
            result.SummaryWordCount.Should().Be(2);
            result.ProcessingDuration.Should().NotBeNull();
            _audio.Verify(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), settings, cts.Token), Times.Once);
            _audio.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("   ***Hello World***   ", "Hello World")]
        [InlineData("!!!???***", "")]
        [InlineData("", "")]
        [InlineData(null, null)]
        public async Task SummaryText_IsTakenFromThePipelineWithoutRequiringTemporaryTextFiles(string? raw, string? expected)
        {
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AudioProcessResult { Success = true, SummaryText = raw });

            var result = await _service.ProcessWithProgressAsync(AudioUrl, null, _ => Task.CompletedTask);

            result.SummaryText.Should().Be(expected);
            result.TranscriptWordCount.Should().BeNull();
        }

        [Fact]
        public async Task DownloadFailure_PropagatesWithoutDuplicateErrorUpdates()
        {
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("Download failed"));

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                _service.ProcessWithProgressAsync(AudioUrl, null, _ => throw new InvalidOperationException()));
        }

        [Fact]
        public async Task CancelledRequest_SkipsProcessingAndDoesNotWriteToClient()
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _service.ProcessWithProgressAsync(AudioUrl, null, _ => throw new InvalidOperationException(), new CancellationToken(true)));
            _audio.VerifyNoOtherCalls();
        }
    }
}
