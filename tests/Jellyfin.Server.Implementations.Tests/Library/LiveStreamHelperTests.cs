using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library
{
    public sealed class LiveStreamHelperTests : IDisposable
    {
        private const string CacheKey = "http://proxy/stream/1";

        private readonly string _cachePath;
        private readonly Mock<IMediaEncoder> _mediaEncoder = new();
        private readonly LiveStreamHelper _helper;

        public LiveStreamHelperTests()
        {
            _cachePath = Path.Combine(Path.GetTempPath(), "jellyfin-livestream-tests-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            var appPaths = new Mock<IApplicationPaths>();
            appPaths.SetupGet(p => p.CachePath).Returns(_cachePath);

            _mediaEncoder
                .Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateMediaInfo("aac"));

            _helper = new LiveStreamHelper(_mediaEncoder.Object, NullLogger.Instance, appPaths.Object);
        }

        private string CacheFilePath => Path.Combine(_cachePath, "mediainfo", CacheKey.GetMD5().ToString("N", CultureInfo.InvariantCulture) + ".json");

        public void Dispose()
        {
            if (Directory.Exists(_cachePath))
            {
                Directory.Delete(_cachePath, true);
            }
        }

        [Fact]
        public async Task AddMediaInfoWithProbe_RecentCache_UsesCachedInfo()
        {
            WriteCache(CreateMediaInfo("ac3"), DateTime.UtcNow.AddHours(-1));

            var mediaSource = new MediaSourceInfo();
            await _helper.AddMediaInfoWithProbe(mediaSource, false, CacheKey, false, TestContext.Current.CancellationToken);

            _mediaEncoder.Verify(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Equal("ac3", GetAudioCodec(mediaSource));
        }

        [Fact]
        public async Task AddMediaInfoWithProbe_OldCache_ProbesAgainAndRewritesCache()
        {
            // A long codec name makes the old file longer than the new one
            WriteCache(CreateMediaInfo("ac3-with-a-much-longer-codec-name"), DateTime.UtcNow - LiveStreamHelper.MediaInfoCacheMaxAge - TimeSpan.FromHours(1));

            var mediaSource = new MediaSourceInfo();
            await _helper.AddMediaInfoWithProbe(mediaSource, false, CacheKey, false, TestContext.Current.CancellationToken);

            _mediaEncoder.Verify(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal("aac", GetAudioCodec(mediaSource));

            // The rewritten cache is the new probe, whole, and is used on the next open
            var cached = JsonSerializer.Deserialize<MediaInfo>(await File.ReadAllTextAsync(CacheFilePath, TestContext.Current.CancellationToken), JsonDefaults.Options);
            Assert.Equal("aac", cached?.MediaStreams[1].Codec);

            var nextSource = new MediaSourceInfo();
            await _helper.AddMediaInfoWithProbe(nextSource, false, CacheKey, false, TestContext.Current.CancellationToken);
            _mediaEncoder.Verify(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal("aac", GetAudioCodec(nextSource));
        }

        [Fact]
        public async Task AddMediaInfoWithProbe_NoCache_ProbesAndWritesCache()
        {
            var mediaSource = new MediaSourceInfo();
            await _helper.AddMediaInfoWithProbe(mediaSource, false, CacheKey, false, TestContext.Current.CancellationToken);

            _mediaEncoder.Verify(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.True(File.Exists(CacheFilePath));
        }

        private static MediaInfo CreateMediaInfo(string audioCodec) => new()
        {
            Container = "ts",
            MediaStreams =
            [
                new MediaStream { Type = MediaStreamType.Video, Codec = "h264", Index = 0 },
                new MediaStream { Type = MediaStreamType.Audio, Codec = audioCodec, Index = 1 }
            ]
        };

        private static string? GetAudioCodec(MediaSourceInfo mediaSource)
            => mediaSource.MediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Audio)?.Codec;

        private void WriteCache(MediaInfo mediaInfo, DateTime writtenAt)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFilePath)!);
            File.WriteAllText(CacheFilePath, JsonSerializer.Serialize(mediaInfo, JsonDefaults.Options));
            File.SetLastWriteTimeUtc(CacheFilePath, writtenAt);
        }
    }
}
