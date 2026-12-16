using System.Text;
using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

public static class PodcastSentenceTiming
{
    private static readonly HashSet<string> NonSpeechCues = new(StringComparer.OrdinalIgnoreCase)
    {
        "música", "music", "música de fondo", "background music", "aplausos", "applause",
        "risas", "laughter", "silencio", "silence", "inaudible", "blank_audio"
    };

    /// <summary>Maps transcription segments in speech order to non-overlapping sentence intervals.</summary>
    public static IReadOnlyList<TimedSpanishSentence> Create(IEnumerable<TranscriptionSegment> segments,
        TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();

        var transcript = new StringBuilder();
        var timings = new List<SegmentTiming>();
        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(segment.Text))
                continue;
            if (IsStandaloneCue(segment.Text))
            {
                // The splitter treats a paragraph break as a sentence boundary
                // even when the speech before the cue has no terminal punctuation.
                if (transcript.Length > 0)
                    transcript.Append('\n', 2);
                continue;
            }

            if (transcript.Length > 0 && NeedsSpace(transcript, segment.Text[0]))
                transcript.Append(' ');
            timings.Add(new SegmentTiming(segment, transcript.Length));
            transcript.Append(segment.Text);
        }

        string text = transcript.ToString();
        var slices = SpanishSentenceSplitter.Split(text);
        if (duration.Ticks < slices.Count)
            throw new ArgumentException("The audio duration is too short for the transcript.", nameof(duration));

        // The splitter returns lossless slices. Their lengths give us the exact text
        // positions even when a phrase repeats or a sentence crosses a segment.
        var sentences = new List<TimedSpanishSentence>(slices.Count);
        int offset = 0;
        int segmentIndex = 0;
        long previousEnd = 0;
        foreach (string slice in slices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int first = offset + slice.Length - slice.AsSpan().TrimStart().Length;
            int last = offset + slice.AsSpan().TrimEnd().Length - 1;
            offset += slice.Length;

            int lastSpoken = last;
            while (lastSpoken > first && (char.IsPunctuation(text[lastSpoken]) || char.IsWhiteSpace(text[lastSpoken])))
                lastSpoken--;

            long start = SegmentAt(first).GetTime(first, after: false, out bool timedStart);
            if (!timedStart)
            {
                // An untimed opener can span the silence before speech. Keep the
                // original interpolation if the first word is also untimed.
                int firstSpoken = first;
                while (firstSpoken < lastSpoken && (char.IsPunctuation(text[firstSpoken]) || char.IsWhiteSpace(text[firstSpoken])))
                    firstSpoken++;

                if (firstSpoken > first)
                {
                    long speechStart = SegmentAt(firstSpoken).GetTime(firstSpoken, after: false, out bool timedSpeechStart);
                    if (timedSpeechStart)
                        start = speechStart;
                }
            }

            // Walk forward across segments, keeping the last timed mark even if
            // an untimed quote follows it. Interpolate only if nothing is timed.
            long end = SegmentAt(lastSpoken).GetTime(lastSpoken, after: true, out bool hasTimedEnd);
            for (int i = lastSpoken + 1; i <= last; i++)
            {
                if (char.IsWhiteSpace(text[i]))
                    continue;

                long punctuationEnd = SegmentAt(i).GetTime(i, after: true, out bool timedPunctuationEnd);
                if (timedPunctuationEnd || !hasTimedEnd)
                    end = punctuationEnd;
                hasTimedEnd |= timedPunctuationEnd;
            }

            // Whisper can timestamp neighboring text over the same audio or past
            // the episode end. Keep text in order and reserve a tick per sentence.
            long latestStart = duration.Ticks - (slices.Count - sentences.Count);
            start = Math.Clamp(start, previousEnd, latestStart);
            end = Math.Clamp(end, start + 1, latestStart + 1);
            sentences.Add(new(slice.Trim(), TimeSpan.FromTicks(start), TimeSpan.FromTicks(end)));
            previousEnd = end;
        }
        return sentences;

        SegmentTiming SegmentAt(int position)
        {
            while (timings[segmentIndex].EndOffset <= position)
                segmentIndex++;
            return timings[segmentIndex];
        }
    }

    private static bool NeedsSpace(StringBuilder transcript, char right)
    {
        char left = transcript[^1];
        // Whisper can split a number immediately after its decimal separator.
        if (left is '.' or ',' && transcript.Length >= 2 && char.IsDigit(transcript[^2]) && char.IsDigit(right))
            return false;

        return !char.IsWhiteSpace(left) && !char.IsWhiteSpace(right) &&
            !"¿¡«“‘([".Contains(left) && !".,!?;:…»”’)]".Contains(right);
    }

    private static bool IsStandaloneCue(string text)
    {
        // Whisper can describe silent audio with labels such as [MÚSICA].
        // Exclude these before splitting so they cannot extend the next sentence.
        var trimmed = text.AsSpan().Trim().TrimEnd('.').TrimEnd();
        return trimmed.Length > 2 && (trimmed[0], trimmed[^1]) is ('[', ']') or ('(', ')') &&
            NonSpeechCues.GetAlternateLookup<ReadOnlySpan<char>>().Contains(trimmed[1..^1].Trim());
    }

    private sealed class SegmentTiming
    {
        private readonly TranscriptionSegment segment;
        private readonly int offset;
        private readonly int first;
        private readonly int end;

        public SegmentTiming(TranscriptionSegment segment, int offset)
        {
            this.segment = segment;
            this.offset = offset;
            first = segment.Text.Length - segment.Text.AsSpan().TrimStart().Length;
            end = segment.Text.AsSpan().TrimEnd().Length;
        }

        public int EndOffset => offset + end;

        public long GetTime(int character, bool after, out bool tokenTimed)
        {
            int index = character - offset;
            int boundary = index + (after ? 1 : 0);
            int previous = first;
            long endTime = Math.Max(segment.Start.Ticks, segment.End.Ticks);
            long previousTime = segment.Start.Ticks;
            tokenTimed = false;
            foreach (var token in segment.TextTimings)
            {
                if (token.Offset < 0 || token.Length <= 0 || token.Offset > segment.Text.Length - token.Length)
                    continue;

                int left = token.Offset;
                int right = token.Offset + token.Length;
                while (left < right && char.IsWhiteSpace(segment.Text[left]))
                    left++;
                while (right > left && char.IsWhiteSpace(segment.Text[right - 1]))
                    right--;

                long start = Math.Max(previousTime, token.Start.Ticks);
                long finish = Math.Min(endTime, token.End.Ticks);
                if (left < previous || right <= left || finish <= start)
                    continue;

                // An untimed stretch is interpolated between the closest usable
                // anchors, including the segment bounds at its edges.
                if (index < left)
                    return InterpolateUntimed(previousTime, start, previous, left, boundary, after);
                if (index < right)
                {
                    tokenTimed = true;
                    return Interpolate(start, finish, boundary - left, right - left);
                }
                previous = right;
                previousTime = finish;
            }

            return InterpolateUntimed(previousTime, endTime, previous, end, boundary, after);
        }

        private long InterpolateUntimed(long startTime, long endTime, int start, int end, int boundary, bool after)
        {
            // In untimed text, inter-sentence spaces belong to the previous
            // interval. Whitespace alone gives us no evidence of a pause.
            if (after)
                while (boundary < end && char.IsWhiteSpace(segment.Text[boundary]))
                    boundary++;
            return Interpolate(startTime, endTime, boundary - start, end - start);
        }

        private static long Interpolate(long start, long end, int position, int length) =>
            (long)(start + ((Int128)end - start) * position / length);
    }
}
