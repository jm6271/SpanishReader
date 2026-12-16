using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using static Windows.Win32.PInvoke;
using static Windows.Win32.Media.MediaFoundation.MF_SOURCE_READER_CONSTANTS;
using static Windows.Win32.Media.MediaFoundation.MF_SOURCE_READER_FLAG;

namespace SpanishReader.Services;

internal sealed class MediaFoundationPodcastAudioDecoder : IPodcastAudioDecoder
{
    public async IAsyncEnumerable<PodcastAudioWindow> DecodeAsync(string stagedAudioPath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedAudioPath);
        string path = Path.GetFullPath(stagedAudioPath);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".mp3" or ".m4a" or ".wav"))
            throw new InvalidDataException("Choose an MP3, M4A, or WAV file.");

        // The synchronous Source Reader stays in the thread pool's COM multithreaded apartment.
        // Pull a window at a time so decoding stays off the UI thread and cannot outrun inference.
        var decoder = await Task.Run(() => AudioWindowReader.Open(path), cancellationToken).ConfigureAwait(false);
        try
        {
            var samples = new float[PodcastAudioWindow.MaxSamples];
            while (true)
            {
                long start = decoder.Position;
                int count = await Task.Run(() => decoder.Read(samples, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (count == 0)
                {
                    if (start == 0)
                        throw new InvalidDataException("The podcast audio contains no samples.");
                    yield break;
                }

                yield return new PodcastAudioWindow(start, samples.AsMemory(0, count));
            }
        }
        finally
        {
            // Release the file handle before the staging lease can save or delete the original.
            await Task.Run(decoder.Close).ConfigureAwait(false);
        }
    }

    // CsWin32 emits direct vtable calls so the trimmed app can keep built-in COM disabled.
    private sealed unsafe class AudioWindowReader(IMFSourceReader* reader, CO_MTA_USAGE_COOKIE apartment)
    {
        private const uint AudioStream = unchecked((uint)MF_SOURCE_READER_FIRST_AUDIO_STREAM);

        private readonly PodcastAudioTimeline _timeline = new();
        private bool _endOfStream;
        private bool _streamTick;

        public long Position => _timeline.Position;

        public static AudioWindowReader Open(string path)
        {
            IMFSourceReader* source = null;
            bool started = false;
            // Keep the process MTA alive across the separate thread pool reads.
            CO_MTA_USAGE_COOKIE cookie;
            CoIncrementMTAUsage(&cookie).ThrowOnFailure();
            try
            {
                MFStartup(MF_VERSION, 0).ThrowOnFailure();
                started = true;
                MFCreateSourceReaderFromURL(path, null, &source).ThrowOnFailure();
                source->SetStreamSelection(unchecked((uint)MF_SOURCE_READER_ALL_STREAMS), false);
                source->SetStreamSelection(AudioStream, true);
                SetOutputFormat(source);
                CheckOutputFormat(source);
                return new AudioWindowReader(source, cookie);
            }
            catch (Exception exception)
            {
                if (source != null)
                    source->Release();
                if (started)
                    MFShutdown();
                CoDecrementMTAUsage(cookie);
                if (exception is COMException)
                    throw new InvalidDataException("Windows could not open or decode this podcast audio file.", exception);
                throw;
            }
        }

        public void Close()
        {
            reader->Release();
            MFShutdown();
            CoDecrementMTAUsage(apartment);
        }

        private static void SetOutputFormat(IMFSourceReader* source)
        {
            IMFMediaType* format;
            MFCreateMediaType(&format).ThrowOnFailure();
            try
            {
                format->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                format->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
                format->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, PodcastAudioWindow.SampleRate);
                format->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 1);
                format->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                format->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, sizeof(short));
                format->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, PodcastAudioWindow.SampleRate * sizeof(short));
                source->SetCurrentMediaType(AudioStream, null, format);
            }
            finally { format->Release(); }
        }

        private static void CheckOutputFormat(IMFSourceReader* source)
        {
            IMFMediaType* format;
            source->GetCurrentMediaType(AudioStream, &format);
            try
            {
                format->GetGUID(MF_MT_SUBTYPE, out var subtype);
                format->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, out uint rate);
                format->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, out uint channels);
                format->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, out uint bits);
                format->GetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, out uint alignment);
                if (subtype != MFAudioFormat_PCM || rate != PodcastAudioWindow.SampleRate ||
                    channels != 1 || bits != 16 || alignment != sizeof(short))
                {
                    throw new InvalidDataException("Windows could not convert this podcast audio to 16 kHz mono PCM.");
                }
            }
            finally { format->Release(); }
        }

        public int Read(Span<float> destination, CancellationToken cancellationToken)
        {
            int written = 0;
            try
            {
                while (written < destination.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = _timeline.Read(destination[written..]);
                    written += count;
                    if (count != 0)
                        continue;
                    if (_endOfStream)
                        break;
                    ReadPacket();
                }
            }
            catch (COMException exception)
            {
                throw new InvalidDataException("Windows could not decode the rest of this podcast audio file.", exception);
            }
            return written;
        }

        private void ReadPacket()
        {
            IMFSample* sample = null;
            try
            {
                uint flags;
                long timestamp;
                reader->ReadSample(AudioStream, 0, null, &flags, &timestamp, &sample);
                var status = (MF_SOURCE_READER_FLAG)flags;
                if ((status & MF_SOURCE_READERF_ERROR) != 0)
                    throw new InvalidDataException("Windows reported an error while decoding podcast audio.");
                if ((status & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                    CheckOutputFormat(reader);

                _endOfStream = (status & MF_SOURCE_READERF_ENDOFSTREAM) != 0;
                _streamTick |= (status & MF_SOURCE_READERF_STREAMTICK) != 0;
                if (sample == null)
                    return;

                IMFMediaBuffer* buffer;
                sample->ConvertToContiguousBuffer(&buffer);
                try
                {
                    byte* pcm;
                    uint length;
                    buffer->Lock(&pcm, null, &length);
                    try
                    {
                        if (length % sizeof(short) != 0)
                            throw new InvalidDataException("Windows returned an incomplete PCM sample.");
                        if (length == 0)
                            return;

                        var samples = new ReadOnlySpan<short>(pcm, (int)(length / sizeof(short)));
                        _timeline.AppendPacket(samples, TimeSpan.FromTicks(timestamp), _streamTick);
                        _streamTick = false;
                    }
                    finally { buffer->Unlock(); }
                }
                finally { buffer->Release(); }
            }
            finally
            {
                if (sample != null)
                    sample->Release();
            }
        }
    }
}
