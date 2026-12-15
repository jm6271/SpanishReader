using System.Runtime.CompilerServices;
using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

internal readonly record struct WhisperAudioWindow(TimeSpan Start, ReadOnlyMemory<float> Samples,
    TimeSpan OwnedStart, TimeSpan OwnedEnd, TimeSpan? NextWindowStart = null)
{
    // Share speech across the decode boundary when there is no nearby pause.
    // The non-overlapping owned intervals determine which output to keep.
    private const int ContextSamples = 6 * PodcastAudioWindow.SampleRate;
    private const int HalfPauseSamples = 3 * PodcastAudioWindow.SampleRate / 20;
    private const float MaxQuietPeak = 0.012f;

    public TimeSpan End => Start + TimeSpan.FromTicks((long)Samples.Length * PodcastAudioWindow.TicksPerSample);

    public static async IAsyncEnumerable<WhisperAudioWindow> WithContextAsync(IAsyncEnumerable<PodcastAudioWindow> audio,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var windows = audio.GetAsyncEnumerator(cancellationToken);
        if (!await windows.MoveNextAsync().ConfigureAwait(false))
            yield break;
        ValidateWindow(windows.Current);

        var samples = new float[PodcastAudioWindow.MaxSamples + 2 * ContextSamples];
        int before = 0;
        int? previousPause = null;
        bool hasNext;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = windows.Current;
            long start = current.StartSample;
            int length = current.Samples.Length;
            // Copy before advancing because the source can reuse its window buffer.
            current.Samples.CopyTo(samples.AsMemory(before));
            hasNext = await windows.MoveNextAsync().ConfigureAwait(false);
            int after = 0;
            if (hasNext)
            {
                var next = windows.Current;
                ValidateWindow(next);
                long end = start + length;
                if (next.StartSample < end)
                    throw new InvalidDataException("Podcast audio windows must be ordered and must not overlap.");
                if (next.StartSample == end)
                {
                    after = Math.Min(ContextSamples, next.Samples.Length);
                    next.Samples[..after].CopyTo(samples.AsMemory(before + length));
                }
            }

            int boundary = before + length;
            int ownedStart = previousPause ?? before;
            int inputStart = previousPause ?? 0;
            int available = boundary + after;
            int? pause = after == 0 ? null : FindPause(samples.AsSpan(0, available), ownedStart, boundary);
            int inputEnd = pause ?? available;

            int nextBefore = after == 0 ? 0 : Math.Min(ContextSamples, before + length);
            long origin = start - before;
            TimeSpan? nextStart = nextBefore == 0 || pause.HasValue ? null : SampleTime(start + length - nextBefore);
            yield return new WhisperAudioWindow(SampleTime(origin + inputStart),
                samples.AsMemory(inputStart, inputEnd - inputStart),
                SampleTime(origin + ownedStart), SampleTime(origin + (pause ?? boundary)), nextStart);

            // Rebase the chosen cut to the next inference buffer's origin.
            previousPause = pause - (boundary - nextBefore);
            samples.AsSpan(boundary - nextBefore, nextBefore).CopyTo(samples);
            before = nextBefore;
        }
        while (hasNext);
    }

    private static void ValidateWindow(PodcastAudioWindow window)
    {
        int length = window.Samples.Length;
        if (window.StartSample < 0 || length is 0 or > PodcastAudioWindow.MaxSamples ||
            window.StartSample > TimeSpan.MaxValue.Ticks / PodcastAudioWindow.TicksPerSample - length)
        {
            throw new InvalidDataException("The podcast audio decoder returned an invalid sample window.");
        }
    }

    private static int? FindPause(ReadOnlySpan<float> samples, int ownedStart, int boundary)
    {
        // Look for at least 300 ms of quiet. Leave half that pause on each side
        // of the cut so a nearby word does not touch either inference edge.
        int searchStart = Math.Max(ownedStart, boundary - ContextSamples);
        float peak = 0;
        foreach (float sample in samples[searchStart..])
            peak = Math.Max(peak, Math.Abs(sample));
        float quietPeak = Math.Min(MaxQuietPeak, peak / 10);

        int run = 0;
        int? best = null;
        int distance = int.MaxValue;
        for (int index = searchStart; index <= samples.Length; index++)
        {
            if (index < samples.Length && Math.Abs(samples[index]) <= quietPeak)
            {
                run++;
                continue;
            }
            if (run >= 2 * HalfPauseSamples)
            {
                int candidate = Math.Clamp(boundary, index - run + HalfPauseSamples, index - HalfPauseSamples);
                int candidateDistance = Math.Abs(candidate - boundary);
                if (candidateDistance < distance)
                {
                    // End close to the next speech when it is visible in the lookahead.
                    // A long lead-in can make Whisper report the next phrase too early.
                    best = index < samples.Length ? index - HalfPauseSamples : candidate;
                    distance = candidateDistance;
                }
            }
            run = 0;
        }
        return best;
    }

    private static TimeSpan SampleTime(long sample) => TimeSpan.FromTicks(sample * PodcastAudioWindow.TicksPerSample);
}
