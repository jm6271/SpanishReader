namespace SpanishReader.Core.Abstractions;

/// <summary>Playback of one local episode. The viewer calls this on its UI thread.</summary>
public interface IPodcastPlayback
{
    Task OpenAsync(string audioPath, CancellationToken cancellationToken);
    TimeSpan Duration { get; }
    TimeSpan Position { get; }
    bool CanSeek { get; }
    bool IsPlaying { get; }
    Exception? Failure { get; }
    void Play();
    void Pause();
    void Seek(TimeSpan position);
    void Close();
}
