using SpanishReader.Core.Services;

namespace SpanishReader.Core.Tests;

public class WhisperTranscriptionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsPcmSamplesAfterPaddedRiffChunks(bool extensibleFormat)
    {
        using var wave = CreateWaveWithPaddedChunks(extensibleFormat);

        var samples = await WhisperTranscriptionService.ReadNormalizedSamplesAsync(wave, CancellationToken.None);

        Assert.Equal(new[] { -1f, -0.5f, 0f, 0.5f, short.MaxValue / 32768f }, samples);
        Assert.True(wave.CanRead);
    }

    [Fact]
    public async Task RejectsForwardOnlyWaveBeforeLoadingTheModel()
    {
        using var wave = CreateWaveWithPaddedChunks(extensibleFormat: false);
        using var forwardOnly = new ForwardOnlyWaveStream(wave.ToArray());
        var service = new WhisperTranscriptionService();
        await using var segments = service.TranscribeAsync("missing-whisper-model.bin", forwardOnly).GetAsyncEnumerator();

        var exception = await Assert.ThrowsAsync<ArgumentException>(async () => await segments.MoveNextAsync());

        Assert.Equal("normalizedWave", exception.ParamName);
    }

    private static MemoryStream CreateWaveWithPaddedChunks(bool extensibleFormat)
    {
        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(0); // Fill in the RIFF size after writing the chunks.
        writer.Write("WAVE"u8);
        WritePaddedChunk(writer);
        writer.Write("fmt "u8);
        writer.Write(extensibleFormat ? 40 : 16);
        writer.Write((ushort)(extensibleFormat ? 0xfffe : 1));
        writer.Write((ushort)1);
        writer.Write(16_000);
        writer.Write(32_000);
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        if (extensibleFormat)
        {
            writer.Write((ushort)22);
            writer.Write((ushort)16);
            writer.Write(4u); // Front-center channel mask.
            writer.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());
        }
        WritePaddedChunk(writer);
        writer.Write("data"u8);
        short[] pcm = [short.MinValue, -16_384, 0, 16_384, short.MaxValue];
        writer.Write(pcm.Length * sizeof(short));
        foreach (short sample in pcm)
            writer.Write(sample);

        wave.Position = 4;
        writer.Write((int)wave.Length - 8);
        wave.Position = 0;
        return wave;
    }

    private static void WritePaddedChunk(BinaryWriter writer)
    {
        writer.Write("JUNK"u8);
        writer.Write(3);
        writer.Write("abc"u8);
        writer.Write((byte)0);
    }

    private sealed class ForwardOnlyWaveStream(byte[] wav) : MemoryStream(wav)
    {
        public override bool CanSeek => false;
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
