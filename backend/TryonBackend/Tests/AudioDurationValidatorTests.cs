using System.Text;
using TryonBackend.Services;
using Xunit;

namespace TryonBackend.Tests;

public sealed class AudioDurationValidatorTests
{
    [Fact]
    public void TryGetWaveDuration_ReturnsExactThirtySecondDuration()
    {
        using var stream = CreateWaveFile(30);

        Assert.Equal(
            TimeSpan.FromSeconds(30),
            AudioDurationValidator.TryGetWaveDuration(stream));
    }

    [Fact]
    public void TryGetWaveDuration_IdentifiesAudioLongerThanTheLimit()
    {
        using var stream = CreateWaveFile(31);

        Assert.True(
            AudioDurationValidator.TryGetWaveDuration(stream) >
            AudioDurationValidator.MaximumDuration);
    }

    [Fact]
    public void TryGetWaveDuration_ReturnsUnknownForOtherFormats()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("not a wav file"));

        Assert.Null(AudioDurationValidator.TryGetWaveDuration(stream));
    }

    private static MemoryStream CreateWaveFile(int durationSeconds)
    {
        const int sampleRate = 16000;
        const short channels = 1;
        const short bitsPerSample = 16;
        const int bytesPerSecond = sampleRate * channels * bitsPerSample / 8;
        var dataSize = durationSeconds * bytesPerSecond;
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(bytesPerSecond);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        stream.SetLength(stream.Position + dataSize);
        stream.Position = 0;
        return stream;
    }
}
