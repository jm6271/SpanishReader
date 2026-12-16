using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using Whisper.net;

namespace SpanishReader.Core.Tests;

public class WhisperTranscriptionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsPcmSamplesAfterPaddedRiffChunks(bool extensibleFormat)
    {
        using var wave = CreateWaveWithPaddedChunks(extensibleFormat);

        await using var windows = WhisperTranscriptionService.ReadWaveWindowsAsync(wave, CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(0, windows.Current.StartSample);
        Assert.Equal(new[] { -1f, -0.5f, 0f, 0.5f, short.MaxValue / 32768f }, windows.Current.Samples.ToArray());
        Assert.False(await windows.MoveNextAsync());
        Assert.True(wave.CanRead);
    }

    [Fact]
    public async Task InferenceUsesAudioFromBothSidesOfTheBoundaryWithAReusedDecoderBuffer()
    {
        await using var windows = WhisperAudioWindow.WithContextAsync(ReuseAudioBufferAsync(), CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(new[] { 1f, 2f, 3f, 4f }, windows.Current.Samples.ToArray());
        Assert.Equal(TimeSpan.Zero, windows.Current.OwnedStart);
        var boundary = TimeSpan.FromTicks(2 * PodcastAudioWindow.TicksPerSample);
        Assert.Equal(boundary, windows.Current.OwnedEnd);

        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(new[] { 1f, 2f, 3f, 4f }, windows.Current.Samples.ToArray());
        Assert.Equal(TimeSpan.Zero, windows.Current.Start);
        Assert.Equal(boundary, windows.Current.OwnedStart);
        Assert.Equal(boundary + boundary, windows.Current.OwnedEnd);
        Assert.False(await windows.MoveNextAsync());
    }

    [Theory]
    [InlineData(0, 480_000)]
    [InlineData(480_000, 0)]
    public async Task RejectsOverlappingOrBackwardWindowsBeforeLoadingTheModel(long firstStart, long nextStart)
    {
        var service = new WhisperTranscriptionService();
        await using var segments = service.TranscribeAsync("missing-whisper-model.bin",
            TwoWindowsAsync(firstStart, nextStart)).GetAsyncEnumerator();

        var error = await Assert.ThrowsAsync<InvalidDataException>(async () => await segments.MoveNextAsync());

        Assert.Contains("must not overlap", error.Message);
    }

    [Fact]
    public async Task KeepsForwardGapsOnTheOriginalTimeline()
    {
        long nextStart = PodcastAudioWindow.MaxSamples + PodcastAudioWindow.SampleRate;
        await using var windows = WhisperAudioWindow.WithContextAsync(TwoWindowsAsync(0, nextStart), CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(TimeSpan.FromSeconds(60), windows.Current.End);
        Assert.Null(windows.Current.NextWindowStart);
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(TimeSpan.FromSeconds(61), windows.Current.Start);
        Assert.False(await windows.MoveNextAsync());
    }

    private static async IAsyncEnumerable<PodcastAudioWindow> TwoWindowsAsync(long firstStart, long nextStart)
    {
        var samples = new float[PodcastAudioWindow.MaxSamples];
        yield return new PodcastAudioWindow(firstStart, samples);
        await Task.Yield();
        yield return new PodcastAudioWindow(nextStart, samples);
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.002f)]
    public async Task InferenceMovesTheCutIntoNearbySilence(float amplitude)
    {
        await using var windows = WhisperAudioWindow.WithContextAsync(AudioWithPauseAsync(amplitude), CancellationToken.None)
            .GetAsyncEnumerator();
        var cut = TimeSpan.FromMilliseconds(2350);
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(cut, windows.Current.End);
        Assert.Equal(cut, windows.Current.OwnedEnd);
        Assert.Null(windows.Current.NextWindowStart);
        Assert.Equal(0f, windows.Current.Samples.Span[^1]);

        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(cut, windows.Current.Start);
        Assert.Equal(cut, windows.Current.OwnedStart);
        Assert.Equal(0f, windows.Current.Samples.Span[0]);
        Assert.Equal(TimeSpan.FromSeconds(4), windows.Current.End);
        Assert.False(await windows.MoveNextAsync());
    }

    [Theory]
    [InlineData(3, 6, 6)]
    [InlineData(3, 8, 3)]
    [InlineData(1, 8, 4)]
    public void PrefersACompleteSegmentWithinTheSharedAudio(int start, int end, int expectedBoundary)
    {
        var window = new WhisperAudioWindow(TimeSpan.Zero, new float[8 * PodcastAudioWindow.SampleRate],
            TimeSpan.Zero, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1));
        var segment = new SegmentData(" Había una vez.", TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end),
            0, 0, 0, 0, "es", []);

        var result = WhisperSegmentWindow.KeepCompleteSegment(segment, window);

        Assert.Equal(TimeSpan.FromSeconds(expectedBoundary), result.OwnedEnd);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWordAcrossTheBoundaryBelongsToOneWindow(bool tokenTimestamps)
    {
        WhisperToken[] tokens = tokenTimestamps
            ? [
                new() { Text = " Fue", Start = 10, End = 35 },
                new() { Text = " extra", Start = 80, End = 100 },
                new() { Text = "ordinariamente", Start = 100, End = 130 },
                new() { Text = " bien.", Start = 150, End = 185 }
            ]
            : [];
        var segment = new SegmentData(" Fue extraordinariamente bien.", TimeSpan.Zero, TimeSpan.FromSeconds(2),
            0, 0, 0, 0, "es", tokens);
        // With no token timestamps, character positions approximate the same seam.
        var boundary = TimeSpan.FromMilliseconds(tokenTimestamps ? 1000 : 900);
        var left = new WhisperAudioWindow(TimeSpan.Zero, new float[2 * PodcastAudioWindow.SampleRate],
            TimeSpan.Zero, boundary);
        var right = left with { OwnedStart = boundary, OwnedEnd = TimeSpan.FromSeconds(2) };

        var before = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(segment, left));
        var after = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(segment, right));
        Assert.Equal(" Fue", before.Text);
        Assert.Equal(" extraordinariamente bien.", after.Text);
        Assert.True(before.End <= boundary);
        Assert.True(after.Start >= boundary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovesATimestampShiftedRepeatAndKeepsASpokenRepetition(bool spokenRepetition)
    {
        var before = new TranscriptionSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), " También fabricamos ropa.");
        var window = new WhisperAudioWindow(TimeSpan.Zero, new float[2 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        var tokens = new List<WhisperToken> { new() { Text = " fabricamos", Start = 20, End = 65 } };
        if (spokenRepetition)
            tokens.Add(new() { Text = " ropa,", Start = 65, End = 90 });
        tokens.Add(new() { Text = " ropa.", Start = 104, End = 130 });
        var segment = new SegmentData(string.Concat(tokens.Select(token => token.Text)),
            TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(1.3), 0, 0, 0, 0, "es", tokens.ToArray());

        var result = WhisperSegmentWindow.Reconcile([segment], window, before, []).SingleOrDefault();

        Assert.Equal(spokenRepetition ? " ropa." : null, result?.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovesAShiftedFinalWordWhenThePrecedingWordDiffers(bool splitSegments)
    {
        var seam = TimeSpan.FromSeconds(60);
        var window = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            seam, TimeSpan.FromSeconds(66));
        var previous = new TranscriptionSegment(TimeSpan.FromSeconds(59), seam, " muy bien.");
        SegmentData[] segments = splitSegments
            ? [TimedSegment((" todo", 560, 600)), TimedSegment((" bien", 600, 620), (" hoy", 620, 650))]
            : [TimedSegment((" todo", 560, 600), (" bien", 600, 620), (" hoy", 620, 650))];

        var result = Assert.Single(WhisperSegmentWindow.Reconcile(segments, window, previous, []));

        Assert.Equal(" hoy", result.Text);
        Assert.Equal(TimeSpan.FromMilliseconds(60200), result.Start);
    }

    [Fact]
    public void KeepsATailConfirmedRepetitionWhenThePrecedingWordDiffers()
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" muy", 560, 580), (" bien", 580, 600), (" bien", 600, 620));
        var rightSegment = TimedSegment((" todo", 560, 600), (" bien", 600, 620));
        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);

        var result = Assert.Single(WhisperSegmentWindow.Reconcile([rightSegment], right, previous, tail));

        Assert.Equal(" bien", result.Text);
        Assert.Equal(seam, result.Start);
    }

    [Fact]
    public void KeepsTheSecondOccurrenceWhenTheFirstEndsBeforeTheSeam()
    {
        var window = new WhisperAudioWindow(TimeSpan.Zero, new float[2 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        var previous = new TranscriptionSegment(TimeSpan.Zero, window.OwnedStart, " Sí");
        var segment = TimedSegment((" Sí", 65, 85), (" sí.", 100, 110));

        var result = Assert.Single(WhisperSegmentWindow.Reconcile([segment], window, previous, []));

        Assert.Equal(" sí.", result.Text);
    }

    [Theory]
    [InlineData(" muy bien", 60, 95, 145, " bien")]
    [InlineData(" bien", 60, 95, 145, " bien")]
    [InlineData(" muy bien", 100, 110, 110, " todo bien")]
    [InlineData(" bien", 100, 110, 110, " todo bien")]
    public void KeepsAnUnconfirmedRepetitionAfterAPauseOrNewSpeech(
        string prior, int start, int end, int repeatedStart, string expected)
    {
        var window = new WhisperAudioWindow(TimeSpan.Zero, new float[2 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        var previous = new TranscriptionSegment(TimeSpan.Zero, window.OwnedStart, prior);
        var segment = TimedSegment((" todo", start, end), (" bien", repeatedStart, repeatedStart + 20));

        var result = Assert.Single(WhisperSegmentWindow.Reconcile([segment], window, previous, []));

        Assert.Equal(expected, result.Text);
    }

    [Theory]
    [InlineData(595, 610)]
    [InlineData(585, 600)]
    public void UsesThePreviousTailToKeepARepeatedSingleWord(int secondStart, int secondEnd)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Sí", 580, 600), (" sí.", 602, 620));
        var rightSegments = new[] { TimedSegment((" Sí", 560, 570)), TimedSegment((" sí.", secondStart, secondEnd)) };
        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(" Sí", previous.Text);
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);

        var repeated = Assert.Single(WhisperSegmentWindow.Reconcile(rightSegments, right, previous, tail));

        Assert.Equal(" sí.", repeated.Text);
        Assert.Equal(seam, repeated.Start);
        Assert.True(repeated.End > repeated.Start);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void DoesNotReplayCommittedSegmentsWhenTheTailRepeatsAnEarlierWord(bool splitRightSegments, bool keepArticle)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var article = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(TimedSegment((" la", 560, 575)), left));
        var noun = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(TimedSegment((" casa", 575, 600)), left));
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(TimedSegment((" la", 600, 615), (" playa", 615, 650)), left, tail);
        // With full context the article can still be identified when its end
        // drifts into the time previously assigned to "casa".
        int articleEnd = keepArticle ? 580 : 575;
        SegmentData[] segments = splitRightSegments
            ? [TimedSegment((" la", 560, articleEnd)), TimedSegment((" casa", articleEnd, 600), (" playa", 615, 650))]
            : [TimedSegment((" la", 560, articleEnd), (" casa", articleEnd, 600), (" playa", 615, 650))];

        var committed = WhisperSegmentWindow.AppendCommitted(keepArticle ? article : null, noun);
        var result = Assert.Single(WhisperSegmentWindow.Reconcile(segments, right, committed, tail));

        Assert.Equal(" la casa playa", article.Text + noun.Text + result.Text);
        Assert.Equal(TimeSpan.FromMilliseconds(60150), result.Start);
    }

    [Fact]
    public void KeepsConfirmedTailBeforeARepeatedAnchor()
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Sí", 580, 600), (" no", 600, 620));
        var rightSegment = TimedSegment((" no", 600, 620), (" sí", 620, 650));
        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(" Sí", previous.Text);
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);

        var recovered = Assert.Single(WhisperSegmentWindow.Reconcile([rightSegment], right, previous, tail));

        Assert.Equal(" no sí", recovered.Text);
        Assert.Equal(seam, recovered.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(60500), recovered.End);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoversAWordTimestampedOnOppositeSidesOfTheSeam(bool splitRightSegments)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Fue", 525, 543), (" muy", 544, 565), (" bien", 600, 620));
        SegmentData[] rightSegments = splitRightSegments
            ? [TimedSegment((" Fue", 522, 541)), TimedSegment((" muy", 542, 565), (" bien", 580, 600)), TimedSegment((" hoy.", 623, 650))]
            : [TimedSegment((" Fue", 522, 541), (" muy", 542, 565), (" bien", 580, 600), (" hoy.", 623, 650))];

        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(" Fue muy", previous.Text);
        Assert.Equal(" hoy.", string.Concat(rightSegments.Select(segment => WhisperSegmentWindow.Clip(segment, right)?.Text)));

        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);
        var recovered = Assert.Single(WhisperSegmentWindow.Reconcile(rightSegments, right, previous, tail));

        Assert.Equal(" bien hoy.", recovered.Text);
        Assert.Equal(seam, recovered.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(60500), recovered.End);
    }

    [Fact]
    public void RecoversAShiftedWordWithNoPrecedingTextToMatch()
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Hola.", 600, 620));
        var rightSegment = TimedSegment((" Hola.", 580, 600));
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);
        Assert.Null(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Null(WhisperSegmentWindow.Clip(rightSegment, right));

        var recovered = Assert.Single(WhisperSegmentWindow.Reconcile([rightSegment], right, null, tail));

        Assert.Equal(" Hola.", recovered.Text);
        Assert.Equal(seam, recovered.Start);
        Assert.True(recovered.End > recovered.Start);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoversARepeatedWordWithoutAnAnchor(bool splitRightSegments)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" sí", 600, 620), (" sí.", 630, 650));
        SegmentData[] rightSegments = splitRightSegments
            ? [TimedSegment((" sí", 580, 600)), TimedSegment((" sí.", 630, 650))]
            : [TimedSegment((" sí", 580, 600), (" sí.", 630, 650))];
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);
        Assert.Null(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(2, tail.Count);

        var recovered = Assert.Single(WhisperSegmentWindow.Reconcile(rightSegments, right, null, tail));
        Assert.Equal(" sí sí.", recovered.Text);
        Assert.Equal(seam, recovered.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(60500), recovered.End);

        // A single tail occurrence aligns with the closer, already-owned word.
        var single = Assert.Single(WhisperSegmentWindow.Reconcile(rightSegments, right, null, [tail[1]]));
        Assert.Equal(" sí.", single.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DistinguishesARepeatedWordWhenTheRightPassHearsOnlyOneOccurrence(bool hearsSecond)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Sí", 580, 600), (" sí.", 620, 640));
        var rightSegment = hearsSecond ? TimedSegment((" sí.", 620, 640)) : TimedSegment((" Sí", 580, 600));
        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(" Sí", previous.Text);
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);

        var segments = WhisperSegmentWindow.Reconcile([rightSegment], right, previous, tail);

        if (hearsSecond)
        {
            var repeated = Assert.Single(segments);
            Assert.Equal(" sí.", repeated.Text);
            Assert.Equal(TimeSpan.FromMilliseconds(60200), repeated.Start);
            Assert.Equal(TimeSpan.FromMilliseconds(60400), repeated.End);
        }
        else
        {
            Assert.Empty(segments);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DistinguishesARepeatedPhraseWhenTheRightPassHearsOnlyOneOccurrence(bool hearsSecond)
    {
        var seam = TimeSpan.FromSeconds(60);
        var left = new WhisperAudioWindow(TimeSpan.FromSeconds(54), new float[12 * PodcastAudioWindow.SampleRate],
            TimeSpan.FromSeconds(54), seam, TimeSpan.FromSeconds(54));
        var right = left with { OwnedStart = seam, OwnedEnd = left.End, NextWindowStart = null };
        var leftSegment = TimedSegment((" Muy", 560, 580), (" bien", 580, 600), (" muy", 610, 620), (" bien.", 620, 640));
        var rightSegment = hearsSecond
            ? TimedSegment((" muy", 610, 620), (" bien.", 620, 640))
            : TimedSegment((" Muy", 574, 594), (" bien", 594, 606));
        var previous = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(leftSegment, left));
        Assert.Equal(" Muy bien", previous.Text);
        var tail = new List<WhisperSegmentWindow.TimedWord>();
        WhisperSegmentWindow.CaptureTail(leftSegment, left, tail);
        Assert.Equal(2, tail.Count);

        var segments = WhisperSegmentWindow.Reconcile([rightSegment], right, previous, tail);

        if (hearsSecond)
        {
            var repeated = Assert.Single(segments);
            Assert.Equal(" muy bien.", repeated.Text);
            Assert.Equal(TimeSpan.FromMilliseconds(60100), repeated.Start);
            Assert.Equal(TimeSpan.FromMilliseconds(60400), repeated.End);
        }
        else
        {
            Assert.Empty(segments);
        }
    }

    private static SegmentData TimedSegment(params (string Text, long Start, long End)[] words) =>
        new(string.Concat(words.Select(word => word.Text)),
            TimeSpan.FromMilliseconds(words[0].Start * 10), TimeSpan.FromMilliseconds(words[^1].End * 10),
            0, 0, 0, 0, "es",
            words.Select(word => new WhisperToken { Text = word.Text, Start = word.Start, End = word.End }).ToArray());

    [Fact]
    public async Task ReadsOnlyOneWindowAtATimeAndKeepsTheSampleOffset()
    {
        const int windowSize = PodcastAudioWindow.MaxSamples;
        using var wave = CreateWaveWithPaddedChunks(extensibleFormat: false, totalSamples: windowSize + 1);

        await using var windows = WhisperTranscriptionService.ReadWaveWindowsAsync(wave, CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(0, windows.Current.StartSample);
        Assert.Equal(windowSize, windows.Current.Samples.Length);
        Assert.Equal(wave.Length - sizeof(short), wave.Position);
        Assert.True(await windows.MoveNextAsync());
        Assert.Equal(windowSize, windows.Current.StartSample);
        Assert.Equal(new[] { short.MaxValue / 32768f }, windows.Current.Samples.ToArray());
        Assert.False(await windows.MoveNextAsync());
    }

    [Fact]
    public async Task RejectsForwardOnlyWaveBeforeLoadingTheModel()
    {
        using var wave = CreateWaveWithPaddedChunks(extensibleFormat: false);
        using var forwardOnly = new ForwardOnlyWaveStream(wave.ToArray());
        var service = new WhisperTranscriptionService();
        await using var segments = service.TranscribeAsync("missing-whisper-model.bin", forwardOnly).GetAsyncEnumerator();

        var exception = await Assert.ThrowsAsync<ArgumentException>(async () => await segments.MoveNextAsync());

        Assert.Equal("normalizedWave", exception.ParamName);
    }

    private static MemoryStream CreateWaveWithPaddedChunks(bool extensibleFormat, int totalSamples = 5)
    {
        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(0); // Fill in the RIFF size after writing the chunks.
        writer.Write("WAVE"u8);
        WritePaddedChunk(writer);
        writer.Write("fmt "u8);
        writer.Write(extensibleFormat ? 40 : 16);
        writer.Write((ushort)(extensibleFormat ? 0xfffe : 1));
        writer.Write((ushort)1);
        writer.Write(16_000);
        writer.Write(32_000);
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        if (extensibleFormat)
        {
            writer.Write((ushort)22);
            writer.Write((ushort)16);
            writer.Write(4u); // Front-center channel mask.
            writer.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());
        }
        WritePaddedChunk(writer);
        writer.Write("data"u8);
        short[] pcm = [short.MinValue, -16_384, 0, 16_384, short.MaxValue];
        writer.Write(totalSamples * sizeof(short));
        foreach (short sample in pcm)
            writer.Write(sample);

        if (totalSamples > pcm.Length)
        {
            wave.Position += (totalSamples - pcm.Length - 1) * sizeof(short);
            writer.Write(short.MaxValue);
        }

        wave.Position = 4;
        writer.Write((int)wave.Length - 8);
        wave.Position = 0;
        return wave;
    }

    private static async IAsyncEnumerable<PodcastAudioWindow> ReuseAudioBufferAsync()
    {
        float[] buffer = [1, 2];
        yield return new PodcastAudioWindow(0, buffer);
        await Task.Yield();
        buffer[0] = 3;
        buffer[1] = 4;
        yield return new PodcastAudioWindow(2, buffer);
    }

    private static async IAsyncEnumerable<PodcastAudioWindow> AudioWithPauseAsync(float amplitude)
    {
        const int length = 2 * PodcastAudioWindow.SampleRate;
        var buffer = new float[length];
        Array.Fill(buffer, amplitude);
        yield return new PodcastAudioWindow(0, buffer);
        await Task.Yield();
        Array.Clear(buffer, 0, PodcastAudioWindow.SampleRate / 2);
        yield return new PodcastAudioWindow(length, buffer);
    }

    private static void WritePaddedChunk(BinaryWriter writer)
    {
        writer.Write("JUNK"u8);
        writer.Write(3);
        writer.Write("abc"u8);
        writer.Write((byte)0);
    }

    private sealed class ForwardOnlyWaveStream(byte[] wav) : MemoryStream(wav)
    {
        public override bool CanSeek => false;
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
