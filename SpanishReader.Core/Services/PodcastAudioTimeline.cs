using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

/// <summary>Reconciles timestamped 16 kHz PCM packets onto a contiguous episode timeline.</summary>
public sealed class PodcastAudioTimeline
{
    // Resamplers can round packet times or delay a small number of samples.
    private const int TimestampTolerance = PodcastAudioWindow.SampleRate / 50;

    // Container timestamps are untrusted, including the reported duration. Cap the total
    // silence generated from timestamps so repeated jumps cannot evade a per-gap limit.
    private const int SilenceBudget = 60 * PodcastAudioWindow.SampleRate;
    private short[] _packet = [];
    private int _packetLength;
    private int _packetOffset;
    private int _pendingSilence;
    private int _scheduledSilence;

    public long Position { get; private set; }

    /// <summary>Copies a decoded packet once the previous packet has been read.</summary>
    public void AppendPacket(ReadOnlySpan<short> samples, TimeSpan timestamp, bool discontinuity)
    {
        if (_pendingSilence != 0 || _packetOffset != _packetLength)
            throw new InvalidOperationException("Read the previous audio packet before appending another.");
        if (samples.IsEmpty)
            return;

        long delta = timestamp.Ticks / PodcastAudioWindow.TicksPerSample - Position;
        if (Position != 0 && !discontinuity && delta >= -TimestampTolerance && delta <= TimestampTolerance)
            delta = 0;
        if (delta > SilenceBudget - _scheduledSilence)
            throw new InvalidDataException("The podcast audio timestamps contain too much missing audio.");

        _pendingSilence = (int)Math.Max(0, delta);
        _scheduledSilence += _pendingSilence;
        _packetLength = samples.Length;
        _packetOffset = (int)Math.Clamp(-delta, 0, _packetLength);
        if (_packet.Length < _packetLength)
            _packet = new short[_packetLength];
        samples.CopyTo(_packet);
    }

    public int Read(Span<float> destination)
    {
        int silence = Math.Min(_pendingSilence, destination.Length);
        destination[..silence].Clear();
        _pendingSilence -= silence;

        int count = Math.Min(_packetLength - _packetOffset, destination.Length - silence);
        for (int index = 0; index < count; index++)
            destination[silence + index] = _packet[_packetOffset + index] / 32768f;
        _packetOffset += count;

        int written = silence + count;
        Position += written;
        return written;
    }
}
