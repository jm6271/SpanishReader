using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Verification;

internal static class PodcastAudioSmokeTest
{
    public static async Task<int> RunAsync(string[] args, IPodcastAudioDecoder decoder, ISpanishTranscriptionService transcription)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool sentences = args is [_, not "--cancel", "--sentences"];
        if (args.Length is < 1 || (args.Length > 2 && !sentences))
        {
            Console.Error.WriteLine("Usage: SpanishReader.exe --verify-podcast-audio <audio> [<model.bin> [--sentences] | --cancel]");
            return 2;
        }

        var directory = Directory.CreateTempSubdirectory("SpanishReader-podcast-audio-");
        try
        {
            var storage = new PodcastAudioStorage(directory.FullName,
                new SqliteStoryRepository(Path.Combine(directory.FullName, "stories.db")));
            var report = new AudioReport();
            using var cancellation = new CancellationTokenSource();
            bool cancel = args is [_, "--cancel"];
            string stagedPath;
            using (var staged = await storage.StageAsync(args[0]))
            {
                stagedPath = staged.AudioPath;
                Console.WriteLine($"Staged bytes = {new FileInfo(stagedPath).Length}");
                var audio = MeasureAsync(decoder.DecodeAsync(stagedPath, cancellation.Token), report,
                    cancel ? cancellation : null, cancellation.Token);
                try
                {
                    if (args.Length == 1 || cancel)
                    {
                        await foreach (var window in audio) { }
                        if (cancel)
                            throw new InvalidDataException("Decoding completed before cancellation.");
                    }
                    else
                    {
                        int segments = 0;
                        var transcript = sentences ? new List<TranscriptionSegment>() : null;
                        await foreach (var segment in transcription.TranscribeAsync(args[1], audio))
                        {
                            if (string.IsNullOrWhiteSpace(segment.Text))
                                continue;
                            Console.WriteLine($"{segment.Start:c} --> {segment.End:c}  {segment.Text.Trim()}");
                            segments++;
                            transcript?.Add(segment);
                        }
                        if (segments == 0)
                            throw new InvalidDataException("Whisper returned no usable transcription segments.");

                        if (transcript is not null)
                        {
                            var timed = PodcastSentenceTiming.Create(transcript, report.Duration);
                            Console.WriteLine($"Timed sentences = {timed.Count}, token timings = {transcript.Sum(segment => segment.TextTimings.Count)}");
                            foreach (var sentence in timed)
                                Console.WriteLine($"{sentence.Start:c} --> {sentence.End:c}  {sentence.Text}");
                        }
                    }
                }
                catch (OperationCanceledException) when (cancel && cancellation.IsCancellationRequested)
                {
                    Console.WriteLine("Decoding cancelled.");
                }

                if (!File.Exists(stagedPath))
                    throw new IOException("Decoding removed the staged original.");
                if (Directory.EnumerateFiles(directory.FullName, "*", SearchOption.AllDirectories)
                    .Any(path => path != stagedPath && Path.GetFileName(path) != ".storage.lock"))
                {
                    throw new IOException("Audio preparation created an unexpected temporary file.");
                }
            }

            if (File.Exists(stagedPath))
                throw new IOException("The staged copy could not be removed after decoding.");

            using var process = Process.GetCurrentProcess();
            Console.WriteLine($"Windows = {report.Windows}, samples = {report.Samples}, largest window = {report.MaxSamples}");
            Console.WriteLine($"Decoded duration = {report.Duration:c}");
            Console.WriteLine($"Normalized temporary bytes = 0, peak working set = {process.PeakWorkingSet64 / 1048576d:F1} MiB");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async IAsyncEnumerable<PodcastAudioWindow> MeasureAsync(IAsyncEnumerable<PodcastAudioWindow> audio,
        AudioReport report, CancellationTokenSource? cancel,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var window in audio.WithCancellation(cancellationToken))
        {
            if (window.StartSample != report.Samples || window.Samples.Length is 0 or > PodcastAudioWindow.MaxSamples)
                throw new InvalidDataException("Invalid normalized sample timeline.");

            report.Windows++;
            report.Samples += window.Samples.Length;
            report.MaxSamples = Math.Max(report.MaxSamples, window.Samples.Length);
            yield return window;

            // A long fixture gives the next read time to begin before the cancel signal.
            if (cancel is not null && report.Windows == 1)
                cancel.CancelAfter(TimeSpan.FromMilliseconds(10));
        }
    }

    private sealed class AudioReport
    {
        public int Windows { get; set; }
        public long Samples { get; set; }
        public int MaxSamples { get; set; }
        public TimeSpan Duration => TimeSpan.FromTicks(Samples * PodcastAudioWindow.TicksPerSample);
    }
}
