using System.Text.RegularExpressions;
using SpanishReader.Core.Models;
using Whisper.net;

namespace SpanishReader.Core.Services;

internal static partial class WhisperSegmentWindow
{
    private const long TokenTicks = 10 * TimeSpan.TicksPerMillisecond;
    private const int AnchorWords = 4;
    internal static readonly TimeSpan SeamTolerance = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SingleWordTolerance = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan StartTolerance = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan EdgeMargin = TimeSpan.FromSeconds(1);

    public static WhisperAudioWindow KeepCompleteSegment(SegmentData segment, WhisperAudioWindow window)
    {
        // A completed segment inside the shared audio is a better place to switch
        // hypotheses than an arbitrary cut through speech. Leave room after the
        // segment so Whisper's truncation at the inference edge cannot set the seam.
        TimeSpan boundary = window.OwnedEnd - window.Start;
        if (window.NextWindowStart is not { } nextStart || segment.Start >= boundary || segment.End <= boundary)
            return window;
        if (segment.End <= window.End - window.Start - EdgeMargin)
            return window with { OwnedEnd = window.Start + segment.End };

        // If this invocation only saw the start of the phrase, give the next one
        // the whole phrase when its input has enough audio leading up to it.
        if (segment.Start >= nextStart - window.Start + EdgeMargin && segment.Start > window.OwnedStart - window.Start)
            return window with { OwnedEnd = window.Start + segment.Start };
        return window;
    }

    public static TranscriptionSegment? Clip(SegmentData segment, WhisperAudioWindow window)
    {
        var (start, end) = SegmentTimes(segment, window);
        long ownedStart = window.OwnedStart.Ticks;
        long ownedEnd = window.OwnedEnd.Ticks;
        if (end <= start || end <= ownedStart || start >= ownedEnd)
            return null;
        if (start >= ownedStart && end <= ownedEnd)
            return CreateSegment(segment, window, start, end, 0, segment.Text.Length);

        // A seam can fall in the middle of a segment or a BPE token sequence.
        // Assign whole words by their midpoint so shared audio has one owner.
        var words = TimedWords(segment, window, start, end);
        int first = 0;
        while (first < words.Count && words[first].Midpoint < ownedStart)
            first++;
        return ClipWords(segment, words, first, window);
    }

    public static TranscriptionSegment AppendCommitted(TranscriptionSegment? previous, TranscriptionSegment segment)
    {
        // Keep the same amount of left context regardless of where Whisper
        // split the text. Only the original segments are sent to the caller.
        string text = segment.Text;
        var words = Words().Matches(text);
        if (words.Count < AnchorWords && previous is not null && segment.Start - previous.End <= SeamTolerance)
        {
            text = JoinText(previous.Text, text);
            words = Words().Matches(text);
        }

        if (words.Count > AnchorWords)
            text = text[words[words.Count - AnchorWords].Index..];
        // Keep the timing of the last emitted segment for the anchor check.
        return new TranscriptionSegment(segment.Start, segment.End, text);
    }

    public static IEnumerable<TranscriptionSegment> Reconcile(IReadOnlyList<SegmentData> segments,
        WhisperAudioWindow window, TranscriptionSegment? previous, IReadOnlyList<TimedWord> previousTail)
    {
        long seam = window.OwnedStart.Ticks;
        long tolerance = SeamTolerance.Ticks;
        var timed = new List<List<TimedWord>>(segments.Count);
        var overlap = new List<(int Segment, int Word, TimedWord Value)>();
        for (int index = 0; index < segments.Count; index++)
        {
            var (start, end) = SegmentTimes(segments[index], window);
            var words = TimedWords(segments[index], window, start, end);
            timed.Add(words);
            for (int word = 0; word < words.Count; word++)
                overlap.Add((index, word, words[word]));
        }

        // Match the end of the text already emitted to the raw overlap. Using one
        // cut in the shared text keeps words that the new pass has shifted backward.
        // Match across native segments because Whisper can split the same phrase differently.
        int anchor = -1;
        int bestContext = 0;
        int bestTail = 0;
        long bestDistance = long.MaxValue;
        var tailAlignments = AlignTail(overlap, previousTail);
        var alignment = tailAlignments[0];
        if (previous is not null && previous.End.Ticks >= seam - tolerance)
        {
            var prior = Words().Matches(previous.Text);
            // A word entirely before the last committed segment may be outside
            // the retained text. If its ending anchor agrees in time, search for
            // conflicting tail matches only from that segment onward.
            int committedStart = 0;
            while (committedStart < overlap.Count && overlap[committedStart].Value.End <= previous.Start.Ticks)
                committedStart++;

            for (int index = 0; index < overlap.Count; index++)
            {
                long distance = Math.Abs(overlap[index].Value.End - previous.End.Ticks);
                if (distance > tolerance)
                    continue;

                int context = 0;
                int limit = Math.Min(AnchorWords, Math.Min(index + 1, prior.Count));
                while (context < limit && SameWord(prior[prior.Count - 1 - context], overlap[index - context].Value.Text))
                    context++;
                if (context == 0)
                    continue;

                // When the preceding words disagree, only trust a nearby ending.
                // A pause or intervening speech in the new window is evidence
                // that the speaker said the word or phrase again.
                int phraseStart = index + 1 - context;
                if (context == 1 && prior.Count > 1 && index > 0 && distance > SingleWordTolerance.Ticks)
                    continue;
                if (overlap[phraseStart].Value.Start > previous.End.Ticks + StartTolerance.Ticks ||
                    (phraseStart > 0 && overlap[phraseStart - 1].Value.Midpoint >= seam))
                    continue;

                // A repeated phrase can follow speech confirmed by both passes.
                // Words within the phrase itself may belong to the committed text.
                var prefix = distance <= SingleWordTolerance.Ticks ? tailAlignments[committedStart] : alignment;
                if (prefix.Count > 0 && prefix.FirstWord < phraseStart)
                    continue;

                var includingAnchor = tailAlignments[index];
                int tail = tailAlignments[index + 1].Count;
                // Even a phrase match can be a repetition. Keep its ending word
                // if consuming it as the anchor would lose a closer tail match.
                if (includingAnchor.Count > tail && includingAnchor.FirstWord == index &&
                    Math.Abs(overlap[index].Value.End - previousTail[includingAnchor.FirstTailWord].End) < distance)
                    continue;

                // With equally strong evidence on either side of the seam, the
                // earlier occurrence explains the committed text. Keep the later
                // repetition even if its end is closer to the original timestamp.
                if (anchor >= 0 && context == bestContext && tail == bestTail &&
                    overlap[anchor].Value.Midpoint < seam && overlap[index].Value.Midpoint >= seam)
                    continue;

                if (context > bestContext ||
                    (context == bestContext && (tail > bestTail || (tail == bestTail && distance < bestDistance))))
                {
                    anchor = index;
                    bestContext = context;
                    bestTail = tail;
                    bestDistance = distance;
                }
            }
        }

        int resume = anchor + 1;
        if (anchor < 0)
        {
            // The overlap may begin with the missing word, with no preceding text
            // to anchor. Confirm it against the previous pass's uncommitted tail.
            resume = alignment.Count > 0 && overlap[alignment.FirstWord].Value.Midpoint < seam ? alignment.FirstWord : -1;
            if (resume < 0)
            {
                foreach (var segment in segments)
                    if (Clip(segment, window) is { } clipped)
                        yield return clipped;
                yield break;
            }
        }

        if (resume == overlap.Count)
            yield break;

        var (firstSegment, firstWord, _) = overlap[resume];
        string recoveredPrefix = "";
        long recoveredDuration = 0;
        for (int index = firstSegment; index < segments.Count; index++)
        {
            var words = timed[index];
            int first = index == firstSegment ? firstWord : 0;
            if (ClipWords(segments[index], words, first, window) is { } clipped)
            {
                if (recoveredPrefix.Length != 0)
                {
                    string text = JoinText(recoveredPrefix, clipped.Text);
                    int shift = text.Length - clipped.Text.Length;
                    clipped = clipped with
                    {
                        Start = window.OwnedStart,
                        Text = text,
                        // The recovered prefix has only seam timing. Keep the anchors
                        // of the following text at their new character positions.
                        TextTimings = clipped.TextTimings.Select(timing => timing with { Offset = timing.Offset + shift }).ToArray()
                    };
                    recoveredPrefix = "";
                    recoveredDuration = 0;
                }
                yield return clipped;
            }
            else if (first < words.Count && words[^1].End <= seam)
            {
                // A complete recovered segment can be timestamped before the seam.
                // Carry its text forward to the first segment with usable timing.
                recoveredPrefix = JoinText(recoveredPrefix, segments[index].Text[words[first].Text.Index..]);
                recoveredDuration = Math.Min(tolerance, recoveredDuration + words[^1].End - words[first].Start);
            }
        }
        if (recoveredPrefix.Length != 0)
        {
            long duration = Math.Min(window.OwnedEnd.Ticks - seam, Math.Max(1, recoveredDuration));
            yield return new TranscriptionSegment(window.OwnedStart, TimeSpan.FromTicks(seam + duration), recoveredPrefix);
        }
    }

    private static TailAlignment[] AlignTail(List<(int Segment, int Word, TimedWord Value)> overlap,
        IReadOnlyList<TimedWord> previousTail)
    {
        var remaining = new TailAlignment[overlap.Count + 1];
        if (previousTail.Count == 0 || overlap.Count == 0)
            return remaining;

        // Align the two word sequences in order. A match consumes one occurrence
        // from each pass. Keep the result for each possible start in the overlap.
        var current = new TailAlignment[remaining.Length];
        for (int leftIndex = previousTail.Count - 1; leftIndex >= 0; leftIndex--)
        {
            var left = previousTail[leftIndex];
            for (int rightIndex = overlap.Count - 1; rightIndex >= 0; rightIndex--)
            {
                // An unmatched word may be present in only one hypothesis.
                var best = current[rightIndex + 1];
                if (remaining[rightIndex].IsBetterThan(best))
                    best = remaining[rightIndex];

                var right = overlap[rightIndex].Value;
                long distance = Math.Abs(right.Midpoint - left.Midpoint);
                if (distance <= SeamTolerance.Ticks && SameWord(left.Text, right.Text))
                {
                    var rest = remaining[rightIndex + 1];
                    var match = new TailAlignment(rest.Count + 1, rest.Distance + distance, rightIndex, leftIndex);
                    if (match.IsBetterThan(best))
                        best = match;
                }
                current[rightIndex] = best;
            }
            (remaining, current) = (current, remaining);
        }

        return remaining;
    }

    private readonly record struct TailAlignment(int Count, long Distance, int FirstWord, int FirstTailWord)
    {
        // Prefer evidence for more occurrences, then the closest timing among
        // equally complete alignments. An exact tie leaves the later candidate.
        public bool IsBetterThan(TailAlignment other) =>
            Count > other.Count || (Count == other.Count &&
                (Distance < other.Distance || (Distance == other.Distance && FirstWord > other.FirstWord)));
    }

    public static void CaptureTail(SegmentData segment, WhisperAudioWindow window, List<TimedWord> tail)
    {
        if (window.NextWindowStart is null)
            return;

        var (start, end) = SegmentTimes(segment, window);
        long seam = window.OwnedEnd.Ticks;
        if (end <= seam || start - seam >= SeamTolerance.Ticks)
            return;

        foreach (var word in TimedWords(segment, window, start, end))
            if (word.Midpoint >= seam && word.Midpoint - seam < SeamTolerance.Ticks)
                tail.Add(word);
    }

    private static string JoinText(string first, string second) =>
        first.Length == 0 || char.IsWhiteSpace(first[^1]) || char.IsWhiteSpace(second[0])
            ? first + second
            : first + " " + second;

    private static TranscriptionSegment? ClipWords(SegmentData segment, List<TimedWord> words, int first, WhisperAudioWindow window)
    {
        int end = first;
        long lastTime = window.OwnedStart.Ticks;
        while (end < words.Count && words[end].Midpoint < window.OwnedEnd.Ticks)
        {
            lastTime = Math.Max(lastTime, words[end].End);
            end++;
        }
        if (end == first || lastTime <= window.OwnedStart.Ticks)
            return null;

        var last = words[end - 1].Text;
        return CreateSegment(segment, window, Math.Max(window.OwnedStart.Ticks, words[first].Start),
            Math.Min(window.OwnedEnd.Ticks, lastTime), words[first].Text.Index, last.Index + last.Length);
    }

    private static TranscriptionSegment CreateSegment(SegmentData segment, WhisperAudioWindow window, long start, long end,
        int textStart, int textEnd)
    {
        var (originalStart, originalEnd) = SegmentTimes(segment, window);
        var timings = new List<TranscriptionTextTiming>();
        foreach (var token in GetTokenTimings(segment, window.Start.Ticks, originalStart, originalEnd))
        {
            int left = Math.Max(textStart, token.Offset);
            int right = Math.Min(textEnd, token.Offset + token.Length);
            if (right <= left)
                continue;

            // Keep both the text range and its timing inside the part this window owns.
            long tokenStart = Math.Max(start, Interpolate(token.Start.Ticks, token.End.Ticks, left - token.Offset, token.Length));
            long tokenEnd = Math.Min(end, Interpolate(token.Start.Ticks, token.End.Ticks, right - token.Offset, token.Length));
            if (tokenEnd > tokenStart)
                timings.Add(new(left - textStart, right - left, TimeSpan.FromTicks(tokenStart), TimeSpan.FromTicks(tokenEnd)));
        }

        return new TranscriptionSegment(TimeSpan.FromTicks(start), TimeSpan.FromTicks(end), segment.Text[textStart..textEnd])
        {
            TextTimings = timings
        };
    }

    private static (long Start, long End) SegmentTimes(SegmentData segment, WhisperAudioWindow window)
    {
        long duration = window.End.Ticks - window.Start.Ticks;
        // Whisper can report a timestamp in the padding of its last analysis frame.
        long start = Math.Clamp(segment.Start.Ticks, 0, duration);
        long end = Math.Clamp(segment.End.Ticks, start, duration);
        return (window.Start.Ticks + start, window.Start.Ticks + end);
    }

    private static List<TimedWord> TimedWords(SegmentData segment, WhisperAudioWindow window, long start, long end)
    {
        var result = new List<TimedWord>();
        if (end <= start)
            return result;

        var tokenTimings = GetTokenTimings(segment, window.Start.Ticks, start, end);
        long previousMidpoint = start;
        foreach (Match word in Words().Matches(segment.Text))
        {
            var times = WordTimes(word, tokenTimings, start, end, segment.Text.Length);
            previousMidpoint = Math.Max(previousMidpoint, times.Start + (times.End - times.Start) / 2);
            result.Add(new TimedWord(word, times.Start, times.End, previousMidpoint));
        }
        return result;
    }

    internal readonly record struct TimedWord(Match Text, long Start, long End, long Midpoint);

    private static bool SameWord(Match first, Match second)
    {
        var left = WordContent(first.ValueSpan);
        return !left.IsEmpty && left.Equals(WordContent(second.ValueSpan), StringComparison.OrdinalIgnoreCase);
    }

    private static ReadOnlySpan<char> WordContent(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty && !char.IsLetterOrDigit(text[0]))
            text = text[1..];
        while (!text.IsEmpty && !char.IsLetterOrDigit(text[^1]))
            text = text[..^1];
        return text;
    }

    private static (long Start, long End) WordTimes(Match word, IReadOnlyList<TranscriptionTextTiming> tokenTimings,
        long start, long end, int textLength)
    {
        long tokenStart = end;
        long tokenEnd = start;
        foreach (var token in tokenTimings)
        {
            if (token.Offset >= word.Index + word.Length)
                break;
            if (token.Offset + token.Length <= word.Index)
                continue;
            tokenStart = Math.Min(tokenStart, token.Start.Ticks);
            tokenEnd = Math.Max(tokenEnd, token.End.Ticks);
        }
        if (tokenEnd > tokenStart)
            return (tokenStart, tokenEnd);

        return (Interpolate(start, end, word.Index, textLength),
            Interpolate(start, end, word.Index + word.Length, textLength));
    }

    private static IReadOnlyList<TranscriptionTextTiming> GetTokenTimings(SegmentData segment, long origin, long start, long end)
    {
        var timings = new List<TranscriptionTextTiming>();
        int offset = 0;
        foreach (var token in segment.Tokens)
        {
            string? text = token.Text;
            // Whisper includes control tokens. Only map text present in the segment.
            if (string.IsNullOrEmpty(text) || !segment.Text.AsSpan(offset).StartsWith(text, StringComparison.Ordinal))
                continue;

            if (token.Start >= 0 && token.End > token.Start && token.End <= (end - origin) / TokenTicks + 1)
            {
                long tokenStart = Math.Clamp(token.Start * TokenTicks, start - origin, end - origin) + origin;
                long tokenEnd = Math.Clamp(token.End * TokenTicks, start - origin, end - origin) + origin;
                if (tokenEnd > tokenStart)
                    timings.Add(new(offset, text.Length, TimeSpan.FromTicks(tokenStart), TimeSpan.FromTicks(tokenEnd)));
            }
            offset += text.Length;
        }
        // Token text can fail to reconstruct a multi-byte word. Use segment timing in that case.
        return offset == segment.Text.Length ? timings : [];
    }

    private static long Interpolate(long start, long end, int offset, int length) =>
        start + (end - start) * offset / length;

    [GeneratedRegex(@"\s*\S+")]
    private static partial Regex Words();
}
