using System.Runtime.CompilerServices;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

/// <summary>Imports local audio as a saved episode with a complete translated transcript.</summary>
public sealed class PodcastImportService(WhisperModelService models, PodcastAudioStorage storage,
    IPodcastAudioDecoder decoder, ISpanishTranscriptionService transcription, ITranslationService translation,
    WhisperDeviceSettings? devices = null)
{
    private int _importing;

    /// <summary>Returns the committed episode. Cancellation is accepted until the Saving stage starts.</summary>
    public async Task<PodcastEpisodeSummary> ImportAsync(string sourcePath, string title,
        IProgress<PodcastImportProgress>? progress = null, CancellationToken cancellationToken = default,
        string? podcastTitle = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _importing, 1, 0) != 0)
            throw new InvalidOperationException("A podcast import is already in progress.");

        try
        {
            // Keep synchronous file access, native setup, and sentence mapping off the UI thread.
            return await Task.Run(() => RunImportAsync(sourcePath, title, podcastTitle, progress, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally { Volatile.Write(ref _importing, 0); }
    }

    private async Task<PodcastEpisodeSummary> RunImportAsync(string sourcePath, string title, string? podcastTitle,
        IProgress<PodcastImportProgress>? progress, CancellationToken cancellationToken)
    {
        var stage = PodcastImportStage.CheckingModel;
        try
        {
            progress?.Report(new(stage));
            using var model = await models.AcquireSelectedModelAsync(cancellationToken).ConfigureAwait(false);
            var device = devices?.Resolve() ?? WhisperDeviceSelection.Cpu;

            stage = PodcastImportStage.PreparingAudio;
            progress?.Report(new(stage));
            if (string.IsNullOrWhiteSpace(title))
                throw new PodcastImportException(stage, "Enter an episode title.");
            using var staged = await storage.StageAsync(sourcePath, cancellationToken).ConfigureAwait(false);

            stage = PodcastImportStage.Transcribing;
            var segments = new List<TranscriptionSegment>();
            var duration = TimeSpan.Zero;
            try
            {
                await TranscribeAsync().ConfigureAwait(false);
            }
            catch (WhisperGpuException) when (device.GpuIndex.HasValue)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string failedDevice = device.Name;
                device = WhisperDeviceSelection.Cpu with
                {
                    Notice = $"Whisper could not use {failedDevice}. Transcribing on CPU."
                };
                // Restart from the staged source. Retaining any partial GPU results
                // would mix two passes and could duplicate text around audio windows.
                segments.Clear();
                duration = TimeSpan.Zero;
                await TranscribeAsync().ConfigureAwait(false);
            }

            var timed = PodcastSentenceTiming.Create(segments, duration, cancellationToken)
                .Where(sentence => sentence.Text.Any(char.IsLetterOrDigit)).ToArray();
            if (timed.Length == 0)
                throw new PodcastImportException(stage, "No usable Spanish speech was found. Choose audio with clear Spanish speech.");

            stage = PodcastImportStage.Translating;
            progress?.Report(new(stage, 0, timed.Length, TranscriptionNotice: device.Notice));
            var translated = new PodcastSentence[timed.Length];
            for (int index = 0; index < timed.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sentence = timed[index];
                string english = await translation.TranslateAsync(sentence.Text, cancellationToken).ConfigureAwait(false);
                // An active Bergamot call can finish after cancellation. Stop before reporting
                // its result or starting another sentence, even if this was the last sentence.
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(english))
                    throw new PodcastImportException(stage, "A sentence could not be translated. Try importing the podcast again.");
                translated[index] = new PodcastSentence(sentence.Text, english.Trim(), sentence.Start, sentence.End);
                progress?.Report(new(stage, index + 1, timed.Length, TranscriptionNotice: device.Notice));
            }

            // Once Saving is reported, finish publishing the audio and SQLite transaction
            // together. Return the committed summary even if cancellation arrives during save.
            cancellationToken.ThrowIfCancellationRequested();
            stage = PodcastImportStage.Saving;
            progress?.Report(new(stage, TranscriptionNotice: device.Notice));
            return await staged.SaveAsync(title.Trim(), translated, podcastTitle).ConfigureAwait(false);

            async Task TranscribeAsync()
            {
                progress?.Report(new(stage, TranscriptionDevice: device.Name, TranscriptionNotice: device.Notice));
                await foreach (var segment in transcription.TranscribeAsync(model.ModelPath, ReadAudioAsync(cancellationToken),
                    cancellationToken, device.GpuIndex).WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    segments.Add(segment);
                }
            }

            async IAsyncEnumerable<PodcastAudioWindow> ReadAudioAsync([EnumeratorCancellation] CancellationToken token)
            {
                // Whisper pulls decoded windows as needed. Measure the decoded timeline
                // here so the transcript stays bounded without decoding or buffering audio twice.
                await using var windows = decoder.DecodeAsync(staged.AudioPath, token).GetAsyncEnumerator(token);
                while (true)
                {
                    PodcastAudioWindow window;
                    try
                    {
                        if (!await windows.MoveNextAsync().ConfigureAwait(false))
                            yield break;

                        window = windows.Current;
                        duration = TimeSpan.FromTicks(checked((window.StartSample + window.Samples.Length) *
                            PodcastAudioWindow.TicksPerSample));
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        throw new PodcastImportException(PodcastImportStage.PreparingAudio,
                            "This audio could not be decoded. Choose a playable MP3, M4A, or WAV file.", exception);
                    }
                    yield return window;
                }
            }
        }
        catch (Exception exception)
        {
            if (stage != PodcastImportStage.Saving)
                cancellationToken.ThrowIfCancellationRequested();
            if (exception is PodcastImportException)
                throw;

            string message = stage switch
            {
                PodcastImportStage.CheckingModel =>
                    "Download and select a Whisper model in Settings, then try importing again.",
                PodcastImportStage.PreparingAudio when exception is ArgumentException =>
                    "Choose a readable MP3, M4A, or WAV file.",
                PodcastImportStage.PreparingAudio =>
                    "The audio could not be copied. Check the source file and available disk space, then try again.",
                PodcastImportStage.Transcribing =>
                    "The audio could not be transcribed. Check the Whisper model in Settings and try again.",
                PodcastImportStage.Translating =>
                    "A sentence could not be translated. Try importing the podcast again.",
                _ =>
                    "The podcast could not be saved. Check available disk space and try again."
            };
            throw new PodcastImportException(stage, message, exception);
        }
    }
}
