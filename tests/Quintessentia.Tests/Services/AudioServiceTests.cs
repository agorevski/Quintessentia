using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Quintessentia.Constants;
using Quintessentia.Models;
using Quintessentia.Services;
using Quintessentia.Services.Contracts;
using System.Net;

namespace Quintessentia.Tests.Services
{
    public class AudioServiceTests : IDisposable
    {
        private readonly Mock<ILogger<AudioService>> _loggerMock;
        private readonly Mock<IHttpClientFactory> _httpClientFactoryMock;
        private readonly Mock<IAzureOpenAIService> _azureOpenAIServiceMock;
        private readonly Mock<IStorageService> _storageServiceMock;
        private readonly Mock<IMetadataService> _metadataServiceMock;
        private readonly Mock<IStorageConfiguration> _storageConfigurationMock;
        private readonly Mock<ICacheKeyService> _cacheKeyServiceMock;
        private readonly AudioService _audioService;
        private readonly Mock<HttpMessageHandler> _httpHandler = new();
        private readonly HttpClient _httpClient;

        public AudioServiceTests()
        {
            _loggerMock = new Mock<ILogger<AudioService>>();
            _httpClientFactoryMock = new Mock<IHttpClientFactory>();
            _azureOpenAIServiceMock = new Mock<IAzureOpenAIService>();
            _storageServiceMock = new Mock<IStorageService>();
            _metadataServiceMock = new Mock<IMetadataService>();
            _storageConfigurationMock = new Mock<IStorageConfiguration>();
            _cacheKeyServiceMock = new Mock<ICacheKeyService>();

            // Setup storage configuration
            _storageConfigurationMock.Setup(c => c.GetContainerName("Episodes")).Returns("episodes");
            _storageConfigurationMock.Setup(c => c.GetContainerName("Transcripts")).Returns("transcripts");
            _storageConfigurationMock.Setup(c => c.GetContainerName("Summaries")).Returns("summaries");

            // Setup cache key service to return predictable keys
            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(It.IsAny<string>()))
                .Returns<string>(url => "testcachekey");

            _httpClient = new HttpClient(_httpHandler.Object);
            _httpClientFactoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

            _audioService = new AudioService(
                _loggerMock.Object,
                _httpClientFactoryMock.Object,
                _azureOpenAIServiceMock.Object,
                _storageServiceMock.Object,
                _metadataServiceMock.Object,
                _storageConfigurationMock.Object,
                _cacheKeyServiceMock.Object
            );
        }

        public void Dispose()
        {
            _httpClient.Dispose();
            File.Delete(_audioService.GetCachedEpisodePath("testcachekey"));
        }

        private void SetupResponse(string url, string contentType, byte[] data, HttpStatusCode status = HttpStatusCode.OK)
        {
            _httpHandler.Protected().Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(r => r.RequestUri!.OriginalString == url),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(status)
                {
                    Content = new ByteArrayContent(data)
                    {
                        Headers = { ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType) }
                    }
                });
        }

        #region TC-F-001: Valid MP3 URL download
        [Fact]
        public async Task GetOrDownloadEpisodeAsync_WithValidUrl_DownloadsSuccessfully()
        {
            // Arrange
            var testUrl = "https://example.com/test.mp3";
            var audioContent = new byte[1024]; // Create a fake audio file with some content
            for (int i = 0; i < audioContent.Length; i++)
            {
                audioContent[i] = (byte)(i % 256);
            }

            SetupResponse(testUrl, "audio/mpeg", audioContent);
            
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
            _storageServiceMock.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _metadataServiceMock.Setup(m => m.SaveEpisodeMetadataAsync(It.IsAny<AudioEpisode>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            var result = await _audioService.GetOrDownloadEpisodeAsync(testUrl);

            // Assert
            result.Should().NotBeNullOrEmpty();
            result.Should().EndWith(".mp3");
            _storageServiceMock.Verify(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
            _metadataServiceMock.Verify(m => m.SaveEpisodeMetadataAsync(It.IsAny<AudioEpisode>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        #endregion

        #region TC-F-002: Cache hit scenario
        [Fact]
        public async Task GetOrDownloadEpisodeAsync_WithCachedEpisode_RetrievesFromCache()
        {
            // Arrange
            var testUrl = "https://example.com/cached.mp3";
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _storageServiceMock.Setup(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            var result = await _audioService.GetOrDownloadEpisodeAsync(testUrl);

            // Assert
            result.Should().NotBeNullOrEmpty();
            _storageServiceMock.Verify(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
            _storageServiceMock.Verify(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        #endregion

        #region TC-F-003: Invalid URL format
        [Fact]
        public async Task GetOrDownloadEpisodeAsync_WithNullUrl_ThrowsArgumentException()
        {
            // Act & Assert
            await Assert.ThrowsAsync<ArgumentException>(() => _audioService.GetOrDownloadEpisodeAsync(null!));
        }

        [Fact]
        public async Task GetOrDownloadEpisodeAsync_WithEmptyUrl_ThrowsArgumentException()
        {
            // Act & Assert
            await Assert.ThrowsAsync<ArgumentException>(() => _audioService.GetOrDownloadEpisodeAsync(""));
        }
        #endregion

        #region TC-F-004: Non-existent URL (404)
        [Fact]
        public async Task DownloadEpisodeAsync_WithNonExistentUrl_ThrowsHttpRequestException()
        {
            // Arrange
            var testUrl = "https://example.com/notfound.mp3";
            var cacheKey = "testcachekey";
            
            SetupResponse(testUrl, "text/html", [], HttpStatusCode.NotFound);

            // Act & Assert
            await Assert.ThrowsAsync<HttpRequestException>(() => _audioService.DownloadEpisodeAsync(testUrl, cacheKey));
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_OversizedResponse_IsRejectedBeforeCaching()
        {
            var content = new ByteArrayContent([1]);
            content.Headers.ContentLength = AudioProcessingConstants.MaxDownloadFileSizeBytes + 1;
            _httpHandler.Protected().Setup<Task<HttpResponseMessage>>(
                    "SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _audioService.ProcessAndSummarizeEpisodeAsync("https://example.com/large.mp3"));

            _storageServiceMock.VerifyNoOtherCalls();
            _azureOpenAIServiceMock.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("text/HTML; charset=utf-8", 100)]
        [InlineData("application/xhtml+xml", 100)]
        [InlineData("audio/mpeg", 0)]
        public async Task ProcessAndSummarizeEpisodeAsync_InvalidResponse_IsNotCachedOrTranscribed(string type, int size)
        {
            const string url = "https://example.com/episode";
            SetupResponse(url, type, new byte[size]);

            await Assert.ThrowsAsync<InvalidDataException>(() => _audioService.ProcessAndSummarizeEpisodeAsync(url));

            _storageServiceMock.VerifyNoOtherCalls();
            _metadataServiceMock.Verify(m => m.SaveEpisodeMetadataAsync(It.IsAny<AudioEpisode>(), It.IsAny<CancellationToken>()), Times.Never);
            _azureOpenAIServiceMock.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_MissingCacheKey_IsNeverUsedAsUrl()
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => _audioService.ProcessAndSummarizeEpisodeAsync("testcachekey"));
            _httpHandler.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_EmptyCachedFile_IsNotTranscribed()
        {
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync("testcachekey", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _storageServiceMock.Setup(s => s.DownloadToFileAsync("episodes", "testcachekey.mp3", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string container, string blob, string path, CancellationToken token) => File.WriteAllBytesAsync(path, [], token));

            await Assert.ThrowsAsync<InvalidDataException>(() => _audioService.ProcessAndSummarizeEpisodeAsync("testcachekey"));

            _azureOpenAIServiceMock.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_SignedBinaryUrl_DownloadsOnceAndUsesOriginalUrl()
        {
            const string url = "https://example.com/audio?signature=abc%2Bdef";
            SetupResponse(url, "application/octet-stream", [1, 2, 3]);
            _azureOpenAIServiceMock.Setup(a => a.TranscribeAudioAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync("An example\ntranscript");
            _azureOpenAIServiceMock.Setup(a => a.SummarizeTranscriptAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync("A summary.");

            var result = await _audioService.ProcessAndSummarizeEpisodeAsync(url);

            result.EpisodeId.Should().Be("testcachekey");
            result.WasCached.Should().BeFalse();
            result.TranscriptWordCount.Should().Be(3);
            result.SummaryWordCount.Should().Be(2);
            result.SummaryText.Should().Be("A summary.");
            _httpHandler.Protected().Verify("SendAsync", Times.Once(), ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
            _cacheKeyServiceMock.Verify(m => m.GenerateFromUrl(url), Times.Once);
            _cacheKeyServiceMock.VerifyNoOtherCalls();
            _metadataServiceMock.Verify(m => m.EpisodeExistsAsync("testcachekey", It.IsAny<CancellationToken>()), Times.Once);
            _metadataServiceMock.Verify(m => m.SaveEpisodeMetadataAsync(
                It.Is<AudioEpisode>(e => e.OriginalUrl == url && e.CacheKey == "testcachekey"), It.IsAny<CancellationToken>()), Times.Once);
            _storageServiceMock.Verify(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        #endregion

        #region TC-F-007: Cache key generation
        [Fact]
        public async Task IsEpisodeCachedAsync_GeneratesSameKeyForSameUrl()
        {
            // Arrange
            var testUrl = "https://example.com/test.mp3";
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

            // Act
            var result1 = await _audioService.IsEpisodeCachedAsync(testUrl);
            var result2 = await _audioService.IsEpisodeCachedAsync(testUrl);

            // Assert
            result1.Should().BeTrue();
            result2.Should().BeTrue();
        }
        #endregion

        #region TC-F-008: Full pipeline execution
        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_FullPipeline_CompletesSuccessfully()
        {
            // Arrange
            var episodeId = "testcachekey";
            var transcript = "This is a test transcript with many words.";
            var summary = "This is a summary.";
            var settings = new AzureOpenAISettings { GptDeployment = "custom" };
            using var cts = new CancellationTokenSource();
            string? episodePath = null;
            string? summaryPath = null;

            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _storageServiceMock.Setup(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, string, CancellationToken>((container, blob, localPath, ct) => {
                    episodePath = localPath;
                    File.WriteAllText(localPath, "fake audio data");
                })
                .Returns(Task.CompletedTask);
            _azureOpenAIServiceMock.Setup(a => a.TranscribeAudioAsync(It.IsAny<string>(), settings, cts.Token))
                .ReturnsAsync(transcript);
            _azureOpenAIServiceMock.Setup(a => a.SummarizeTranscriptAsync(transcript, settings, cts.Token))
                .ReturnsAsync(summary);
            _azureOpenAIServiceMock.Setup(a => a.GenerateSpeechAsync(summary, It.IsAny<string>(), settings, cts.Token))
                .Returns(async (string text, string path, AzureOpenAISettings? overrides, CancellationToken token) =>
                {
                    summaryPath = path;
                    await File.WriteAllTextAsync(path, "fake speech", token);
                    return path;
                });
            _storageServiceMock.Setup(s => s.UploadStreamAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _storageServiceMock.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _metadataServiceMock.Setup(m => m.SaveSummaryMetadataAsync(It.IsAny<string>(), It.IsAny<AudioSummary>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            var result = await _audioService.ProcessAndSummarizeEpisodeAsync(episodeId, settings: settings, cancellationToken: cts.Token);

            // Assert
            result.Success.Should().BeTrue();
            result.WasCached.Should().BeTrue();
            result.SummaryWasCached.Should().BeFalse();
            result.SummaryText.Should().Be(summary);
            _storageServiceMock.Verify(s => s.DownloadToFileAsync("episodes", "testcachekey.mp3", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
            _azureOpenAIServiceMock.Verify(a => a.TranscribeAudioAsync(episodePath!, settings, cts.Token), Times.Once);
            _azureOpenAIServiceMock.Verify(a => a.SummarizeTranscriptAsync(transcript, settings, cts.Token), Times.Once);
            _azureOpenAIServiceMock.Verify(a => a.GenerateSpeechAsync(summary, summaryPath!, settings, cts.Token), Times.Once);
            _metadataServiceMock.Verify(m => m.SaveSummaryMetadataAsync(It.IsAny<string>(), It.IsAny<AudioSummary>(), It.IsAny<CancellationToken>()), Times.Once);
            File.Exists(episodePath).Should().BeFalse();
            File.Exists(summaryPath).Should().BeFalse();
        }
        #endregion

        #region TC-F-012: Summary cache hit
        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_WithCachedSummary_RetrievesFromCache()
        {
            // Arrange
            var episodeId = "testcachekey";
            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            // Act
            var result = await _audioService.ProcessAndSummarizeEpisodeAsync(episodeId);

            // Assert
            result.Success.Should().BeTrue();
            result.SummaryWasCached.Should().BeTrue();
            result.EpisodeId.Should().Be(episodeId);
            _metadataServiceMock.Verify(m => m.SummaryExistsAsync(episodeId, It.IsAny<CancellationToken>()), Times.Once);
            _metadataServiceMock.VerifyNoOtherCalls();
            _storageServiceMock.VerifyNoOtherCalls();
            _azureOpenAIServiceMock.VerifyNoOtherCalls();
            _httpHandler.VerifyNoOtherCalls();
        }
        #endregion

        #region TC-F-021: Real-time progress updates
        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_WithProgressCallback_SendsUpdates()
        {
            // Arrange
            var episodeId = "testcachekey";
            var progressUpdates = new List<ProcessingStatus>();
            var transcript = "Test transcript";
            var summary = "Test summary";

            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _storageServiceMock.Setup(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, string, CancellationToken>((container, blob, localPath, ct) => {
                    File.WriteAllText(localPath, "fake audio data");
                })
                .Returns(Task.CompletedTask);
            _azureOpenAIServiceMock.Setup(a => a.TranscribeAudioAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(transcript);
            _azureOpenAIServiceMock.Setup(a => a.SummarizeTranscriptAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(summary);
            _azureOpenAIServiceMock.Setup(a => a.GenerateSpeechAsync(It.IsAny<string>(), It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _storageServiceMock.Setup(s => s.UploadStreamAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _storageServiceMock.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(string.Empty);
            _metadataServiceMock.Setup(m => m.SaveSummaryMetadataAsync(It.IsAny<string>(), It.IsAny<AudioSummary>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pipeline = _audioService.ProcessAndSummarizeEpisodeAsync(episodeId, async status =>
            {
                progressUpdates.Add(status);
                await release.Task;
            });
            progressUpdates.Should().ContainSingle(s => s.Stage == "downloading");
            _storageServiceMock.VerifyNoOtherCalls();
            release.SetResult();
            await pipeline;

            // Assert
            progressUpdates.Select(s => s.Stage).Should().Equal("downloading", "downloaded", "transcribing",
                "transcribed", "summarizing", "summarized", "generating-speech");
            progressUpdates.Select(s => s.Progress).Should().BeInAscendingOrder();
            progressUpdates.Should().OnlyContain(s => s.FilePath == null && s.SummaryAudioPath == null);
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_DisconnectDuringProgress_StopsBeforeDownload()
        {
            using var cts = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _audioService.ProcessAndSummarizeEpisodeAsync("https://example.com/test.mp3", status =>
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                }, cancellationToken: cts.Token));

            _httpHandler.VerifyNoOtherCalls();
            _storageServiceMock.VerifyNoOtherCalls();
            _azureOpenAIServiceMock.VerifyNoOtherCalls();
        }
        #endregion

        #region TC-F-013: Azure OpenAI API failure
        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_WhenTranscriptionFails_ThrowsException()
        {
            // Arrange
            var episodeId = "testcachekey";
            string? episodePath = null;
            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _storageServiceMock.Setup(s => s.DownloadToFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, string, CancellationToken>((container, blob, localPath, ct) => {
                    episodePath = localPath;
                    File.WriteAllText(localPath, "fake audio data");
                })
                .Returns(Task.CompletedTask);
            _azureOpenAIServiceMock.Setup(a => a.TranscribeAudioAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("API Error"));

            // Act & Assert
            await Assert.ThrowsAsync<Exception>(() => _audioService.ProcessAndSummarizeEpisodeAsync(episodeId));
            File.Exists(episodePath).Should().BeFalse();
        }
        #endregion

        #region TC-F-019: IsSummaryCachedAsync
        [Fact]
        public async Task IsSummaryCachedAsync_WithCachedSummary_ReturnsTrue()
        {
            // Arrange
            var episodeId = "testcachekey";
            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

            // Act
            var result = await _audioService.IsSummaryCachedAsync(episodeId);

            // Assert
            result.Should().BeTrue();
        }

        [Fact]
        public async Task IsSummaryCachedAsync_WithoutCachedSummary_ReturnsFalse()
        {
            // Arrange
            var episodeId = "testcachekey";
            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

            // Act
            var result = await _audioService.IsSummaryCachedAsync(episodeId);

            // Assert
            result.Should().BeFalse();
        }
        #endregion

        #region TC-F-022: Cancellation Token Support
        [Fact]
        public async Task GetOrDownloadEpisodeAsync_WhenCancelled_ThrowsOperationCanceledException()
        {
            // Arrange
            var testUrl = "https://example.com/test.mp3";
            var cts = new CancellationTokenSource();
            cts.Cancel(); // Cancel immediately

            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            // Act & Assert
            await Assert.ThrowsAsync<OperationCanceledException>(() => 
                _audioService.GetOrDownloadEpisodeAsync(testUrl, cts.Token));
        }

        [Fact]
        public async Task ProcessAndSummarizeEpisodeAsync_WhenCancelled_ThrowsOperationCanceledException()
        {
            // Arrange
            var episodeId = "testcachekey";
            var cts = new CancellationTokenSource();
            
            _metadataServiceMock.Setup(m => m.SummaryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);
            _metadataServiceMock.Setup(m => m.EpisodeExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            // Act & Assert
            await Assert.ThrowsAsync<OperationCanceledException>(() => 
                _audioService.ProcessAndSummarizeEpisodeAsync(episodeId, cancellationToken: cts.Token));
        }
        #endregion

        #region GetCachedEpisodePath Tests

        [Fact]
        public void GetCachedEpisodePath_ReturnsCorrectTempPath()
        {
            // Arrange
            var episodeId = "https://example.com/test.mp3";
            var expectedCacheKey = "test-cache-key";

            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(episodeId)).Returns(expectedCacheKey);

            // Act
            var result = _audioService.GetCachedEpisodePath(episodeId);

            // Assert
            result.Should().NotBeNullOrEmpty();
            result.Should().Contain(expectedCacheKey);
            result.Should().EndWith(".mp3");
            result.Should().Contain("audio_");
        }

        [Fact]
        public void GetCachedEpisodePath_WithDifferentUrls_ReturnsDifferentPaths()
        {
            // Arrange
            var url1 = "https://example.com/episode1.mp3";
            var url2 = "https://example.com/episode2.mp3";

            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(url1)).Returns("cache-key-1");
            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(url2)).Returns("cache-key-2");

            // Act
            var path1 = _audioService.GetCachedEpisodePath(url1);
            var path2 = _audioService.GetCachedEpisodePath(url2);

            // Assert
            path1.Should().NotBe(path2);
        }

        #endregion

        #region GetSummaryPath Tests

        [Fact]
        public void GetSummaryPath_ReturnsCorrectTempPath()
        {
            // Arrange
            var episodeId = "https://example.com/test.mp3";
            var expectedCacheKey = "test-cache-key";

            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(episodeId)).Returns(expectedCacheKey);

            // Act
            var result = _audioService.GetSummaryPath(episodeId);

            // Assert
            result.Should().NotBeNullOrEmpty();
            result.Should().Contain(expectedCacheKey);
            result.Should().EndWith("_summary.mp3");
            result.Should().Contain("audio_");
        }

        [Fact]
        public void GetSummaryPath_WithDifferentUrls_ReturnsDifferentPaths()
        {
            // Arrange
            var url1 = "https://example.com/episode1.mp3";
            var url2 = "https://example.com/episode2.mp3";

            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(url1)).Returns("cache-key-1");
            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(url2)).Returns("cache-key-2");

            // Act
            var path1 = _audioService.GetSummaryPath(url1);
            var path2 = _audioService.GetSummaryPath(url2);

            // Assert
            path1.Should().NotBe(path2);
        }

        [Fact]
        public void GetSummaryPath_DifferentFromEpisodePath()
        {
            // Arrange
            var episodeId = "https://example.com/test.mp3";
            var cacheKey = "test-cache-key";

            _cacheKeyServiceMock.Setup(c => c.GenerateFromUrl(episodeId)).Returns(cacheKey);

            // Act
            var episodePath = _audioService.GetCachedEpisodePath(episodeId);
            var summaryPath = _audioService.GetSummaryPath(episodeId);

            // Assert
            episodePath.Should().NotBe(summaryPath);
            episodePath.Should().EndWith(".mp3");
            summaryPath.Should().EndWith("_summary.mp3");
        }

        #endregion
    }
}
