using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using Whisper.net;

namespace SpanishReader.Core.Tests;

public class PodcastSentenceTimingTests
{
    [Fact]
    public void UsesTokenTimesForTwoSentencesAndLeavesSilenceBetweenThem()
    {
        var segment = new TranscriptionSegment(At(0), At(10), " Hola mundo. ¿Qué tal?")
        {
            TextTimings = [new(0, 5, At(1), At(1.5)), new(5, 7, At(1.5), At(2)), new(12, 10, At(7), At(8))]
        };

        var sentences = PodcastSentenceTiming.Create([segment], At(10));

        Assert.Equal([Sentence("Hola mundo.", 1, 2), Sentence("¿Qué tal?", 7, 8)], sentences);
        // The same position lookup works on each side of a forward or backward seek.
        Assert.Same(sentences[0], Assert.Single(sentences, sentence => sentence.Contains(At(1))));
        Assert.Same(sentences[1], Assert.Single(sentences, sentence => sentence.Contains(At(7.5))));
        Assert.Same(sentences[0], Assert.Single(sentences, sentence => sentence.Contains(At(1.5))));
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(2)));
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(4)));
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(8)));
    }

    [Theory]
    [InlineData("¿Vienes?", false)]
    [InlineData("¡Vienes!", true)]
    public void UntimedOpeningPunctuationLeavesTheSilentLeadInClear(string text, bool separatePunctuation)
    {
        TranscriptionSegment[] segments = separatePunctuation
            ? [new(At(0), At(5), text[..1]) { TextTimings = [new(0, 1, At(0), At(0))] },
               new(At(5), At(10), text[1..]) { TextTimings = [new(0, 6, At(7), At(8))] }]
            : [new(At(0), At(10), text) { TextTimings = [new(1, 6, At(7), At(8))] }];

        var sentence = Assert.Single(PodcastSentenceTiming.Create(segments, At(10)));

        Assert.Equal(Sentence(text, 7, 8), sentence);
        Assert.False(sentence.Contains(At(4)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UntimedTrailingPunctuationDoesNotFillTheGapAfterTimedSpeech(bool separatePunctuation)
    {
        TranscriptionSegment[] segments = separatePunctuation
            ? [new(At(0), At(2), "Hola") { TextTimings = [new(0, 4, At(1), At(2))] },
               new(At(2), At(7), "."),
               new(At(7), At(10), "Adiós.") { TextTimings = [new(0, 5, At(7), At(8))] }]
            : [new(At(0), At(10), "Hola. Adiós.") { TextTimings = [new(0, 4, At(1), At(2)), new(6, 5, At(7), At(8))] }];

        var sentences = PodcastSentenceTiming.Create(segments, At(10));

        Assert.Equal([Sentence("Hola.", 1, 2), Sentence("Adiós.", 7, 8)], sentences);
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(4)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsTimedPeriodBeforeUntimedClosingQuote(bool separateQuote)
    {
        var segment = new TranscriptionSegment(At(0), At(4), separateQuote ? "«Hola." : "«Hola.»")
        {
            TextTimings = [new(1, 4, At(1), At(2)), new(5, 1, At(2), At(2.5))]
        };
        TranscriptionSegment[] segments = separateQuote ? [segment, new(At(4), At(5), "»")] : [segment];

        var sentence = Assert.Single(PodcastSentenceTiming.Create(segments, At(5)));

        Assert.Equal(Sentence("«Hola.»", 1, 2.5), sentence);
    }

    [Theory]
    [InlineData(".")]
    [InlineData(",")]
    public void PreservesDecimalsAcrossSegments(string separator)
    {
        var sentences = PodcastSentenceTiming.Create(
            [new(At(1), At(3), $"Cuesta 3{separator}"), new(At(3), At(5), "14 euros.")], At(5));

        Assert.Equal(Sentence($"Cuesta 3{separator}14 euros.", 1, 5), Assert.Single(sentences));
    }

    [Fact]
    public void SplitsTheWholeTranscriptAndPreservesAbbreviationsAndPunctuationAcrossSegments()
    {
        var sentences = PodcastSentenceTiming.Create(
            [new(At(1), At(3), "El Dr."), new(At(3), At(4), "Pérez llegó"),
             new(At(4), At(5), "."), new(At(9), At(10), "¿Vienes?")], At(11));

        Assert.Equal([Sentence("El Dr. Pérez llegó.", 1, 5), Sentence("¿Vienes?", 9, 10)], sentences);
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(7)));
    }

    [Fact]
    public void StandaloneNonSpeechCuesDoNotExtendTheNextSentenceIntoSilence()
    {
        var cue = new TranscriptionSegment(At(1), At(4), " [MÚSICA] ");
        var sentences = PodcastSentenceTiming.Create(
            [cue, new(At(7), At(9), "Escuchamos música (en vivo).")], At(10));

        Assert.Equal(Sentence("Escuchamos música (en vivo).", 7, 9), Assert.Single(sentences));
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(3)));
        Assert.Empty(PodcastSentenceTiming.Create([cue], At(10)));
    }

    [Fact]
    public void StandaloneNonSpeechCueSplitsUnpunctuatedSpeech()
    {
        var sentences = PodcastSentenceTiming.Create(
            [new(At(0), At(2), "Buenos días"), new(At(2), At(12), "[MÚSICA]"),
             new(At(12), At(14), "Bienvenidos.")], At(14));

        Assert.Equal([Sentence("Buenos días", 0, 2), Sentence("Bienvenidos.", 12, 14)], sentences);
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(7)));
    }

    [Fact]
    public void InterpolatesUsingTextPositionsWhenTokenTimesAreMissingOrInvalid()
    {
        var segment = new TranscriptionSegment(At(2), At(11), "  ¡Sí! ¡No!  ")
        {
            TextTimings = [new(2, 4, At(3), At(3)), new(7, 4, At(10), At(9))]
        };

        var sentences = PodcastSentenceTiming.Create([segment], At(12));

        Assert.Equal([Sentence("¡Sí!", 2, 7), Sentence("¡No!", 7, 11)], sentences);
    }

    [Fact]
    public void InterpolatesAnUntimedSentenceBetweenItsTimedNeighbors()
    {
        var segment = new TranscriptionSegment(At(0), At(15), "¡Sí! ¡No! ¡Sí!")
        {
            TextTimings = [new(0, 4, At(1), At(2)), new(10, 4, At(8), At(9))]
        };

        var sentences = PodcastSentenceTiming.Create([segment], At(15));

        Assert.Equal([Sentence("¡Sí!", 1, 2), Sentence("¡No!", 3, 8), Sentence("¡Sí!", 8, 9)], sentences);
    }

    [Fact]
    public void SplitsInsideOneTimedTokenWithoutUsingItsFullIntervalForBothSentences()
    {
        var segment = new TranscriptionSegment(At(0), At(12), "¡Sí!¡No!")
        {
            TextTimings = [new(0, 8, At(2), At(10))]
        };

        var sentences = PodcastSentenceTiming.Create([segment], At(12));

        Assert.Equal([Sentence("¡Sí!", 2, 6), Sentence("¡No!", 6, 10)], sentences);
        Assert.Same(sentences[1], Assert.Single(sentences, sentence => sentence.Contains(At(6))));
    }

    [Fact]
    public void KeepsSentenceAndTokenPositionsAcrossAnInferenceWindowCut()
    {
        var left = new WhisperAudioWindow(At(54), new float[12 * PodcastAudioWindow.SampleRate],
            At(54), At(60), At(54));
        var right = left with { OwnedStart = At(60), OwnedEnd = At(66), NextWindowStart = null };
        var raw = new SegmentData(" Ven conmigo. Adiós.", At(5), At(11), 0, 0, 0, 0, "es",
            [new WhisperToken { Text = " Ven", Start = 500, End = 570 },
             new WhisperToken { Text = " conmigo.", Start = 610, End = 700 },
             new WhisperToken { Text = " Adiós.", Start = 950, End = 1000 }]);

        var leftSegment = Assert.IsType<TranscriptionSegment>(WhisperSegmentWindow.Clip(raw, left));
        var rightSegment = Assert.Single(WhisperSegmentWindow.Reconcile([raw], right, leftSegment, []));
        var sentences = PodcastSentenceTiming.Create([leftSegment, rightSegment], At(66));

        Assert.Equal(" Ven", leftSegment.Text);
        Assert.Equal(" conmigo. Adiós.", rightSegment.Text);
        Assert.Equal([Sentence("Ven conmigo.", 59, 61), Sentence("Adiós.", 63.5, 64)], sentences);
        Assert.Same(sentences[0], Assert.Single(sentences, sentence => sentence.Contains(At(59.9))));
        Assert.Same(sentences[0], Assert.Single(sentences, sentence => sentence.Contains(At(60.2))));
        Assert.DoesNotContain(sentences, sentence => sentence.Contains(At(62)));
        Assert.Same(sentences[1], Assert.Single(sentences, sentence => sentence.Contains(At(63.8))));
    }

    [Fact]
    public void ClampsOverlappingAndOutOfRangeTimesWithoutLosingText()
    {
        var sentences = PodcastSentenceTiming.Create(
            [new(At(-2), At(2), "Primera."), new(At(1), At(4), "Segunda."), new(At(8), At(9), "Última.")], At(5));

        Assert.Equal([Sentence("Primera.", 0, 2), Sentence("Segunda.", 2, 4),
            new TimedSpanishSentence("Última.", At(5) - TimeSpan.FromTicks(1), At(5))], sentences);
    }

    [Fact]
    public void ReturnsAnEmptyTranscriptForWhitespaceAndHonorsCancellation()
    {
        Assert.Empty(PodcastSentenceTiming.Create([new(At(0), At(1), "  ")], At(1)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PodcastSentenceTiming.Create([], At(1), cancellation.Token));
    }

    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static TimedSpanishSentence Sentence(string text, double start, double end) => new(text, At(start), At(end));
}
