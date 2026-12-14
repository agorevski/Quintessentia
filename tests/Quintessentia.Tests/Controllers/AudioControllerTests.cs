using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quintessentia.Controllers;
using Quintessentia.Models;
using Quintessentia.Services;
using Quintessentia.Services.Contracts;
using System.Text;
using System.Text.Json;

namespace Quintessentia.Tests.Controllers
{
    public class AudioControllerTests
    {
        private const string AudioUrl = "https://example.com/test.mp3";
        private const string EpisodeId = "testcachekey";
        private readonly Mock<IAudioService> _audio = new();
        private readonly Mock<IEpisodeQueryService> _query = new();
        private readonly Mock<ICacheKeyService> _keys = new();
        private readonly AudioController _controller;
        private readonly MemoryStream _body = new();

        public AudioControllerTests()
        {
            _keys.Setup(k => k.GenerateFromUrl(AudioUrl)).Returns(EpisodeId);
            var validation = new ValidationService(new UrlValidator(NullLogger<UrlValidator>.Instance));
            var progress = new ProcessingProgressService(_audio.Object, validation, NullLogger<ProcessingProgressService>.Instance);
            _controller = new AudioController(
                new ProcessingController(_audio.Object, _keys.Object, validation, progress, _query.Object,
                    NullLogger<ProcessingController>.Instance),
                new DownloadController(_query.Object, NullLogger<DownloadController>.Instance),
                new StreamController(progress, NullLogger<StreamController>.Instance),
                new ResultController(_query.Object, NullLogger<ResultController>.Instance))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            _controller.Response.Body = _body;
        }

        private static AudioProcessResult Summary(bool cached = false) => new()
        {
            Success = true,
            EpisodeId = EpisodeId,
            FilePath = "cached",
            WasCached = cached,
            SummaryWasCached = cached,
            SummaryAudioPath = "available",
            SummaryText = cached ? null : "A summary.",
            TranscriptWordCount = cached ? null : 100,
            SummaryWordCount = cached ? null : 2
        };

        private AzureOpenAISettings? _receivedSettings;

        private void SetupSummary(AudioProcessResult result) =>
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(),
                    It.IsAny<AzureOpenAISettings?>(), It.IsAny<CancellationToken>()))
                .Callback<string, Func<ProcessingStatus, Task>, AzureOpenAISettings?, CancellationToken>(
                    (_, _, settings, _) => _receivedSettings = settings)
                .ReturnsAsync(result);

        private static JsonElement[] ReadEvents(string body) =>
            body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(frame =>
            {
                frame.Should().StartWith("data: ").And.NotContain("\n");
                return JsonSerializer.Deserialize<JsonElement>(frame["data: ".Length..]);
            }).ToArray();

        private JsonElement[] Events() => ReadEvents(Encoding.UTF8.GetString(_body.ToArray()));

        [Theory]
        [InlineData(false, "downloaded")]
        [InlineData(true, "cache")]
        public async Task Process_DownloadsOnlyOnCacheMiss(bool cached, string message)
        {
            using var cts = new CancellationTokenSource();
            _audio.Setup(a => a.IsEpisodeCachedAsync(AudioUrl, cts.Token)).ReturnsAsync(cached);
            _audio.Setup(a => a.DownloadEpisodeAsync(AudioUrl, EpisodeId, cts.Token)).ReturnsAsync("private.mp3");

            var result = await _controller.Process(AudioUrl, cts.Token);

            var view = result.Should().BeOfType<ViewResult>().Subject;
            view.ViewName.Should().Be("Result");
            var model = view.Model.Should().BeOfType<AudioProcessResult>().Subject;
            model.Success.Should().BeTrue();
            model.Message.Should().Contain(message);
            model.WasCached.Should().Be(cached);
            model.EpisodeId.Should().Be(EpisodeId);
            model.FilePath.Should().Be("cached");
            _audio.Verify(a => a.IsEpisodeCachedAsync(AudioUrl, cts.Token), Times.Once);
            _audio.Verify(a => a.DownloadEpisodeAsync(AudioUrl, EpisodeId, cts.Token), cached ? Times.Never() : Times.Once());
            _audio.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(null, "MP3 URL is required")]
        [InlineData("", "MP3 URL is required")]
        [InlineData("invalid-url", "Invalid URL format")]
        [InlineData("ftp://example.com/file.mp3", "Invalid URL format")]
        [InlineData("http://localhost/file.mp3", "not allowed")]
        public async Task InvalidUrls_ReturnBadRequestOrSingleStreamError(string? url, string message)
        {
            var process = await _controller.Process(url!, CancellationToken.None);
            process.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<ErrorViewModel>().Subject.Message.Should().Contain(message);
            _controller.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            var summary = await _controller.ProcessAndSummarize(url!);
            summary.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<ErrorViewModel>().Subject.Message.Should().Contain(message);
            await _controller.ProcessAndSummarizeStream(url!);

            var error = Events().Should().ContainSingle().Subject;
            error.GetProperty("isError").GetBoolean().Should().BeTrue();
            error.GetProperty("message").GetString().Should().Contain(message);
            _audio.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(true, "Failed to download")]
        [InlineData(false, "error occurred")]
        public async Task Process_WhenDownloadFails_ReturnsFriendlyErrorView(bool httpError, string message)
        {
            _audio.Setup(a => a.DownloadEpisodeAsync(AudioUrl, EpisodeId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(httpError ? new HttpRequestException("private details") : new Exception("private details"));

            var result = await _controller.Process(AudioUrl, CancellationToken.None);

            var view = result.Should().BeOfType<ViewResult>().Subject;
            view.ViewName.Should().Be("Error");
            var error = view.Model.Should().BeOfType<ErrorViewModel>().Subject;
            error.Message.Should().Contain(message).And.NotContain("private details");
        }

        [Theory]
        [InlineData("***This is a summary!***", "This is a summary!")]
        [InlineData("***!!!???", "")]
        [InlineData("", "")]
        [InlineData("A summary.", "A summary.")]
        public async Task ProcessAndSummarize_ShowsGeneratedTextAndCountsWithoutRefetch(string raw, string expected)
        {
            var summary = Summary();
            summary.SummaryText = raw;
            SetupSummary(summary);

            var result = await _controller.ProcessAndSummarize(AudioUrl);

            var view = result.Should().BeOfType<ViewResult>().Subject;
            view.ViewName.Should().Be("Result");
            var model = view.Model.Should().BeOfType<AudioProcessResult>().Subject;
            model.Success.Should().BeTrue();
            model.SummaryAudioPath.Should().Be("available");
            model.SummaryText.Should().Be(expected);
            model.TranscriptWordCount.Should().Be(100);
            model.SummaryWordCount.Should().Be(2);
            _audio.Verify(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, It.IsAny<CancellationToken>()), Times.Once);
            _audio.VerifyNoOtherCalls();
            _query.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ProcessAndSummarize_CachedSummary_LoadsSavedTextForRegularForm()
        {
            var cached = Summary(cached: true);
            cached.Message = "Summary retrieved from cache";
            SetupSummary(cached);
            var saved = Summary(cached: true);
            saved.SummaryText = "Saved text.";
            _query.Setup(q => q.GetResultAsync(EpisodeId, It.IsAny<CancellationToken>())).ReturnsAsync(saved);

            var result = await _controller.ProcessAndSummarize(AudioUrl);

            var model = result.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<AudioProcessResult>().Subject;
            model.SummaryText.Should().Be("Saved text.");
            model.SummaryWasCached.Should().BeTrue();
            model.Message.Should().Be(cached.Message);
            model.ProcessingDuration.Should().NotBeNull();
            _query.Verify(q => q.GetResultAsync(EpisodeId, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task CustomSettings_ArePassedExplicitlyForBothEndpoints(bool stream)
        {
            SetupSummary(Summary());
            const string endpoint = "https://custom.openai.azure.com/";
            if (stream)
            {
                await _controller.ProcessAndSummarizeStream(AudioUrl, endpoint, "custom-key", "whisper", "gpt", "tts", 1.5f, "wav", true);
            }
            else
            {
                await _controller.ProcessAndSummarize(AudioUrl, endpoint, "custom-key", "whisper", "gpt", "tts", 1.5f, "wav", true);
            }

            _controller.HttpContext.Items.Should().NotContainKey("AzureOpenAISettings");
            var settings = _receivedSettings.Should().BeOfType<AzureOpenAISettings>().Subject;
            settings.Endpoint.Should().Be(endpoint);
            settings.Key.Should().Be("custom-key");
            settings.WhisperDeployment.Should().Be("whisper");
            settings.GptDeployment.Should().Be("gpt");
            settings.TtsDeployment.Should().Be("tts");
            settings.TtsSpeedRatio.Should().Be(1.5f);
            settings.TtsResponseFormat.Should().Be("wav");
            settings.EnableAutoplay.Should().BeTrue();
            Encoding.UTF8.GetString(_body.ToArray()).Should().NotContain("custom-key");
        }

        [Theory]
        [InlineData("https://custom.openai.azure.com/", null)]
        [InlineData(null, 1.5f)]
        public async Task ProcessAndSummarize_AppliesSingleSettingWithoutOtherOverrides(string? endpoint, float? speed)
        {
            SetupSummary(Summary());
            await _controller.ProcessAndSummarize(AudioUrl, settingsEndpoint: endpoint, settingsTtsSpeedRatio: speed);

            var settings = _receivedSettings.Should().BeOfType<AzureOpenAISettings>().Subject;
            settings.Endpoint.Should().Be(endpoint);
            settings.TtsSpeedRatio.Should().Be(speed);
        }

        [Fact]
        public async Task Process_MissingDownload_ReturnsBadRequest()
        {
            _audio.Setup(a => a.DownloadEpisodeAsync(AudioUrl, EpisodeId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((string)null!);
            var result = await _controller.Process(AudioUrl, CancellationToken.None);

            result.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<ErrorViewModel>().Subject.Message.Should().Contain("Failed to download");
            _controller.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Result_ReturnsSavedEpisodeWithOrWithoutSummary(bool hasSummary)
        {
            var saved = hasSummary ? Summary() : new AudioProcessResult { Success = true, EpisodeId = EpisodeId };
            _query.Setup(q => q.GetResultAsync(EpisodeId, It.IsAny<CancellationToken>())).ReturnsAsync(saved);

            var result = await _controller.Result(EpisodeId, CancellationToken.None);

            result.Should().BeOfType<ViewResult>().Subject.Model.Should().BeSameAs(saved);
        }

        [Fact]
        public async Task ResultAndDownloads_MissingFiles_ReturnNotFound()
        {
            _query.Setup(q => q.GetResultAsync(EpisodeId, It.IsAny<CancellationToken>())).ThrowsAsync(new FileNotFoundException());
            _query.Setup(q => q.GetEpisodeStreamAsync(EpisodeId, It.IsAny<CancellationToken>())).ThrowsAsync(new FileNotFoundException());
            _query.Setup(q => q.GetSummaryStreamAsync(EpisodeId, It.IsAny<CancellationToken>())).ThrowsAsync(new FileNotFoundException());

            (await _controller.Result(EpisodeId, CancellationToken.None)).Should().BeOfType<ViewResult>().Subject.ViewName.Should().Be("Error");
            _controller.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
            (await _controller.Download(EpisodeId, CancellationToken.None)).Should().BeOfType<NotFoundObjectResult>();
            _controller.Response.StatusCode = StatusCodes.Status200OK;
            (await _controller.DownloadSummary(EpisodeId, CancellationToken.None)).Should().BeOfType<ViewResult>().Subject.ViewName.Should().Be("Error");
            _controller.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        }

        [Fact]
        public async Task Downloads_PassCancellationTokenAndSupportSummaryPlaybackRanges()
        {
            using var cts = new CancellationTokenSource();
            using var episode = new MemoryStream([1, 2]);
            using var summary = new MemoryStream([3, 4]);
            _query.Setup(q => q.GetEpisodeStreamAsync(EpisodeId, cts.Token)).ReturnsAsync(episode);
            _query.Setup(q => q.GetSummaryStreamAsync(EpisodeId, cts.Token)).ReturnsAsync(summary);

            var download = (await _controller.Download(EpisodeId, cts.Token)).Should().BeOfType<FileStreamResult>().Subject;
            var playback = (await _controller.DownloadSummary(EpisodeId, cts.Token)).Should().BeOfType<FileStreamResult>().Subject;

            download.ContentType.Should().Be("audio/mpeg");
            download.FileStream.Should().BeSameAs(episode);
            download.FileStream.CanRead.Should().BeTrue();
            playback.ContentType.Should().Be("audio/mpeg");
            playback.FileDownloadName.Should().Be($"{EpisodeId}_summary.mp3");
            playback.FileStream.Should().BeSameAs(summary);
            playback.FileStream.CanRead.Should().BeTrue();
            playback.EnableRangeProcessing.Should().BeTrue();
        }

        [Theory]
        [InlineData("download", "Failed to download")]
        [InlineData("webpage", "direct MP3 link")]
        [InlineData("timeout", "timed out")]
        [InlineData("other", "error occurred")]
        public async Task PipelineFailure_ReturnsFriendlyViewOrSingleErrorEvent(string kind, string message)
        {
            const string detail = "private internal detail";
            Exception exception = kind switch
            {
                "download" => new HttpRequestException(detail),
                "webpage" => new InvalidDataException(detail),
                "timeout" => new TaskCanceledException(detail),
                _ => new Exception(detail)
            };
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(exception);

            var result = await _controller.ProcessAndSummarize(AudioUrl);
            await _controller.ProcessAndSummarizeStream(AudioUrl);

            var view = result.Should().BeOfType<ViewResult>().Subject;
            view.ViewName.Should().Be("Error");
            view.Model.Should().BeOfType<ErrorViewModel>().Subject.Message.Should().Contain(message).And.NotContain(detail);
            var error = Events().Should().ContainSingle().Subject;
            error.GetProperty("stage").GetString().Should().Be("error");
            error.GetProperty("isError").GetBoolean().Should().BeTrue();
            error.GetProperty("errorMessage").GetString().Should().Contain(message);
            error.GetRawText().Should().NotContain(detail);
        }

        [Fact]
        public async Task ProcessAndSummarizeStream_EmitsOrderedCamelCaseEventsAndOneCompletion()
        {
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, It.IsAny<CancellationToken>()))
                .Returns(async (string url, Func<ProcessingStatus, Task> progress, AzureOpenAISettings? settings, CancellationToken token) =>
                {
                    await progress(new ProcessingStatus { Stage = "downloading", Progress = 10 });
                    await progress(new ProcessingStatus { Stage = "transcribing", Progress = 25 });
                    await progress(new ProcessingStatus { Stage = "complete", IsComplete = true });
                    return Summary();
                });

            await _controller.ProcessAndSummarizeStream(AudioUrl);

            _controller.Response.ContentType.Should().Be("text/event-stream");
            _controller.Response.Headers.CacheControl.ToString().Should().Be("no-cache");
            _controller.Response.Headers.Connection.ToString().Should().Be("keep-alive");
            var events = Events();
            events.Select(e => e.GetProperty("stage").GetString()).Should().Equal("downloading", "transcribing", "complete");
            events.Should().ContainSingle(e => e.GetProperty("isComplete").GetBoolean());
            events.Last().GetProperty("episodeId").GetString().Should().Be(EpisodeId);
            events.Last().GetProperty("summaryText").GetString().Should().Be("A summary.");
            events.Last().GetProperty("summaryWordCount").GetInt32().Should().Be(2);
        }

        [Fact]
        public async Task ProcessAndSummarizeStream_DisconnectDoesNotSendTerminalEvent()
        {
            using var cts = new CancellationTokenSource();
            _controller.HttpContext.RequestAborted = cts.Token;
            _audio.Setup(a => a.ProcessAndSummarizeEpisodeAsync(AudioUrl, It.IsAny<Func<ProcessingStatus, Task>>(), null, cts.Token))
                .Returns(async (string url, Func<ProcessingStatus, Task> progress, AzureOpenAISettings? settings, CancellationToken token) =>
                {
                    await progress(new ProcessingStatus { Stage = "downloading" });
                    cts.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Summary();
                });

            await _controller.ProcessAndSummarizeStream(AudioUrl);

            Events().Should().ContainSingle().Subject.GetProperty("stage").GetString().Should().Be("downloading");
        }

        [Theory]
        [InlineData("GET", "Audio")]
        [InlineData("POST", "Audio")]
        [InlineData("GET", "Stream")]
        [InlineData("POST", "Stream")]
        public async Task ProcessAndSummarizeStream_BindsQueryOrFormAndImmediatelyCompletesCachedResult(string method, string controller)
        {
            SetupSummary(Summary(cached: true));
            using var server = new TestServer(new WebHostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddControllersWithViews().AddApplicationPart(typeof(AudioController).Assembly);
                    services.AddScoped<ProcessingController>();
                    services.AddScoped<DownloadController>();
                    services.AddScoped<StreamController>();
                    services.AddScoped<ResultController>();
                    services.AddSingleton(_audio.Object);
                    services.AddSingleton(_query.Object);
                    services.AddSingleton(_keys.Object);
                    services.AddSingleton<IUrlValidator, UrlValidator>();
                    services.AddSingleton<IValidationService, ValidationService>();
                    services.AddSingleton<IProcessingProgressService, ProcessingProgressService>();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(routes => routes.MapDefaultControllerRoute());
                }));
            using var client = server.CreateClient();
            var endpoint = $"/{controller}/ProcessAndSummarizeStream";
            using var form = new MultipartFormDataContent { { new StringContent(AudioUrl), "audioUrl" } };
            using var response = method == "POST" ? await client.PostAsync(endpoint, form)
                : await client.GetAsync($"{endpoint}?audioUrl={Uri.EscapeDataString(AudioUrl)}");

            response.EnsureSuccessStatusCode();
            var status = ReadEvents(await response.Content.ReadAsStringAsync()).Should().ContainSingle().Subject;
            status.GetProperty("stage").GetString().Should().Be("complete");
            status.GetProperty("wasCached").GetBoolean().Should().BeTrue();
            status.GetProperty("episodeId").GetString().Should().Be(EpisodeId);
            _query.VerifyNoOtherCalls();
        }
    }
}
