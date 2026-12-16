namespace SpanishReader.Core.Services;

/// <summary>The episode deletion committed before audio cleanup failed.</summary>
public sealed class PodcastAudioCleanupException(Exception innerException)
    : IOException("The podcast episode was deleted. Audio cleanup could not finish.", innerException);
