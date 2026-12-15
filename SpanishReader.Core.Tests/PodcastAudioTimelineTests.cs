using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.Tests;

public class PodcastAudioTimelineTests
{
    [Fact]
    public void PreservesGapAcrossReadsAndTrimsAnOverlappingPacket()
    {
        var timeline = new PodcastAudioTimeline();
        var buffer = new float[3];
        timeline.AppendPacket([16_384, 16_384], AtSample(2), discontinuity: false);
        Assert.Equal(3, timeline.Read(buffer));
        Assert.Equal(new[] { 0f, 0f, 0.5f }, buffer);
        Assert.Equal(1, timeline.Read(buffer));
        Assert.Equal(4, timeline.Position);

        timeline.AppendPacket([16_384, -16_384, short.MinValue], AtSample(3), discontinuity: true);
        Assert.Equal(2, timeline.Read(buffer));
        Assert.Equal(new[] { -0.5f, -1f }, buffer[..2]);
        Assert.Equal(6, timeline.Position);
    }

    [Fact]
    public void IgnoresSmallTimestampJitterUnlessMarkedDiscontinuous()
    {
        var timeline = new PodcastAudioTimeline();
        var buffer = new float[4];
        timeline.AppendPacket([16_384], AtSample(0), discontinuity: false);
        Assert.Equal(1, timeline.Read(buffer));
        timeline.AppendPacket([-16_384], AtSample(3), discontinuity: false);
        Assert.Equal(1, timeline.Read(buffer));
        Assert.Equal(-0.5f, buffer[0]);

        timeline.AppendPacket([-16_384], AtSample(4), discontinuity: true);
        Assert.Equal(3, timeline.Read(buffer));
        Assert.Equal(new[] { 0f, 0f, -0.5f }, buffer[..3]);
        Assert.Equal(5, timeline.Position);
    }

    [Fact]
    public void RejectsDayLongJumpBeforeSchedulingSilence()
    {
        var timeline = new PodcastAudioTimeline();
        Assert.Throws<InvalidDataException>(() => timeline.AppendPacket([1], TimeSpan.FromDays(1), discontinuity: true));
        Assert.Equal(0, timeline.Read(new float[1]));
        Assert.Equal(0, timeline.Position);
    }

    [Fact]
    public void RejectsRepeatedJumpsThatExceedTheTotalSilenceBudget()
    {
        const int gap = 30 * PodcastAudioWindow.SampleRate;
        var timeline = new PodcastAudioTimeline();
        var buffer = new float[gap + 1];
        for (int index = 0; index < 2; index++)
        {
            timeline.AppendPacket([1], AtSample(timeline.Position + gap), discontinuity: true);
            Assert.Equal(buffer.Length, timeline.Read(buffer));
        }
        Assert.Throws<InvalidDataException>(() =>
            timeline.AppendPacket([1], AtSample(timeline.Position + gap), discontinuity: true));
        Assert.Equal(0, timeline.Read(buffer));
    }

    private static TimeSpan AtSample(long sample) =>
        TimeSpan.FromTicks(sample * PodcastAudioWindow.TicksPerSample);
}
