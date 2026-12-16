using System.Runtime.InteropServices;
using SpanishReader.Core.Abstractions;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace SpanishReader.Services;

internal sealed partial class PodcastPlayback : IPodcastPlayback, IDisposable
{
    private FileStream? _file;
    private IRandomAccessStream? _stream;
    private MediaSource? _source;
    private MediaPlayer? _player;
    private TimeSpan? _seekingTo;
    private TimeSpan? _queuedSeek;
    private bool _ended;

    public TimeSpan Duration => _player?.PlaybackSession.NaturalDuration ?? TimeSpan.Zero;
    public TimeSpan Position => _queuedSeek ?? _seekingTo ??
        (_ended ? Duration : _player?.PlaybackSession.Position ?? TimeSpan.Zero);
    public bool CanSeek => _player?.PlaybackSession.CanSeek == true;
    public bool IsPlaying { get; private set; }
    public Exception? Failure { get; private set; }

    public async Task OpenAsync(string audioPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var contentType = Path.GetExtension(audioPath).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            _ => throw new InvalidDataException("Unsupported podcast audio format.")
        };
        _file = File.Open(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        _stream = _file.AsRandomAccessStream();
        _source = MediaSource.CreateFromStream(_stream, contentType);
        var player = _player = new MediaPlayer { AutoPlay = false };
        // Keep episode controls local to this viewer.
        player.CommandManager.IsEnabled = false;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult();
        player.MediaFailed += (_, args) =>
        {
            var error = new IOException($"Audio playback failed: {args.ErrorMessage}");
            Dispatch(player, () =>
            {
                if (!opened.TrySetException(error))
                    Failure = error;
            });
        };
        player.MediaEnded += (_, _) => Dispatch(player, () =>
        {
            if ((_queuedSeek ?? _seekingTo) is { } target && target < Duration)
                return;
            _ended = true;
            IsPlaying = false;
        });
        player.PlaybackSession.SeekCompleted += (_, _) => Dispatch(player, CompleteSeek);
        player.Source = _source;
        await opened.Task.WaitAsync(cancellationToken);
    }

    public void Play() => Control(player =>
    {
        if (_ended)
            Seek(TimeSpan.Zero);
        player.Play();
        IsPlaying = true;
    });

    public void Pause() => Control(player =>
    {
        player.Pause();
        IsPlaying = false;
    });

    public void Seek(TimeSpan position) => Control(player =>
    {
        // Hold the most recent request while a seek is in flight so rapid slider
        // movements cannot flash the subtitle from an older position.
        if (_seekingTo.HasValue)
        {
            _queuedSeek = position;
            return;
        }

        _ended = false;
        if (player.PlaybackSession.Position == position)
            return;
        _seekingTo = position;
        player.PlaybackSession.Position = position;
    });

    private void CompleteSeek()
    {
        var queued = _queuedSeek;
        _seekingTo = _queuedSeek = null;
        if (queued.HasValue)
            Seek(queued.Value);
    }

    private void Control(Action<MediaPlayer> action)
    {
        if (_player is not { } player || Failure is not null)
            return;
        try
        {
            action(player);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            Failure = exception;
        }
    }

    private void Dispatch(MediaPlayer player, Action action) => App.DispatcherQueue.TryEnqueue(() =>
    {
        // Native callbacks may already be queued when navigation closes a player.
        if (ReferenceEquals(_player, player))
            action();
    });

    public void Close()
    {
        var player = _player;
        _player = null;
        _seekingTo = _queuedSeek = null;
        _ended = IsPlaying = false;
        Failure = null;
        player?.Dispose();
        _source?.Dispose();
        _stream?.Dispose();
        _file?.Dispose();
        _source = null;
        _stream = null;
        _file = null;
    }

    public void Dispose() => Close();
}
