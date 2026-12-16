using System.Runtime.InteropServices;
using SpanishReader.Core.Services;
using Whisper.net;
using Whisper.net.Logger;

namespace SpanishReader.Core.Verification;

public static class WhisperVerification
{
    public static async Task RunAsync(string modelPath, string wavePath, TextWriter output)
    {
        output.WriteLine($"OS: {Environment.OSVersion.Version}, {RuntimeInformation.OSArchitecture}");
        output.WriteLine($"Process: {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
        output.WriteLine($"Whisper.NET: {typeof(WhisperFactory).Assembly.GetName().Version}");
        // The loader logs its candidate paths, prerequisite failures, and the resolved library.
        using var logging = LogProvider.AddConsoleLogging(WhisperLogLevel.Debug);

        if (!File.Exists(modelPath))
            throw new FileNotFoundException("Whisper model file was not found.", modelPath);

        using var wave = File.OpenRead(wavePath);
        var transcription = new WhisperTranscriptionService();
        int segments = 0;
        await foreach (var segment in transcription.TranscribeAsync(modelPath, wave))
        {
            if (string.IsNullOrWhiteSpace(segment.Text))
                continue;

            output.WriteLine($"{segment.Start:c} --> {segment.End:c}  {segment.Text.Trim()}");
            segments++;
        }

        if (segments == 0)
            throw new InvalidDataException("Whisper returned no usable transcription segments.");

        output.WriteLine($"Whisper verification passed with {segments} segments.");
    }
}
