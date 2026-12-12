using TrackFerry.CoreBridge.Models;
using Xunit;

namespace TrackFerry.Desktop.Tests;

public sealed class SongTechTests
{
    [Theory]
    [InlineData("flac", 0, 96000, 24, "hires", "FLAC 24bit 96kHz", "FLAC 24/96")]
    [InlineData("flac", 0, 44100, 16, "lossless", "FLAC 16bit 44.1kHz", "FLAC 16/44.1")]
    [InlineData("mp3", 320, 44100, 16, "high", "MP3 320k", "MP3 320k")]
    [InlineData("mp3", 0, 0, 0, "", "MP3", "MP3")]
    public void ShortLabel_MatchesWebAndAndroid(string format, int kbps, int rate, int bits, string tier, string label, string want)
        => Assert.Equal(want, new SongTech(format, kbps, rate, bits, tier, label, true).ShortLabel);
}
