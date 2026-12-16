namespace SpanishReader.Core.Models;

public enum PodcastImportStage
{
    CheckingModel,
    PreparingAudio,
    Transcribing,
    Translating,
    Saving
}

/// <summary>Import progress. Sentence counts are available during translation.</summary>
public readonly record struct PodcastImportProgress(
    PodcastImportStage Stage, int? CompletedSentences = null, int? TotalSentences = null,
    string? TranscriptionDevice = null, string? TranscriptionNotice = null);
