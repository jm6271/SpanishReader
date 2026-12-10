using System.Runtime.InteropServices;
using System.Text;
using SpanishReader.Core.Services;
using Whisper.net;
using Whisper.net.Logger;

namespace SpanishReader.Verification;

internal static class WhisperSmokeTest
{
    public static async Task<int> RunAsync(string[] paths)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (paths.Length != 2)
        {
            Console.Error.WriteLine("Usage: SpanishReader.exe --verify-whisper <model.bin> <spanish-16k-mono.wav>");
            return 2;
        }

        Console.WriteLine($"OS: {Environment.OSVersion.Version}, {RuntimeInformation.OSArchitecture}");
        Console.WriteLine($"Process: {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"Whisper.NET: {typeof(WhisperFactory).Assembly.GetName().Version}");
        // The loader logs its candidate paths, prerequisite failures, and the resolved library.
        using var logging = LogProvider.AddConsoleLogging(WhisperLogLevel.Debug);

        try
        {
            if (!File.Exists(paths[0]))
                throw new FileNotFoundException("Whisper model file was not found.", paths[0]);

            using var wave = File.OpenRead(paths[1]);
            var transcription = new WhisperTranscriptionService();
            int segments = 0;
            await foreach (var segment in transcription.TranscribeAsync(paths[0], wave))
            {
                if (string.IsNullOrWhiteSpace(segment.Text))
                    continue;

                Console.WriteLine($"{segment.Start:c} --> {segment.End:c}  {segment.Text.Trim()}");
                segments++;
            }

            if (segments == 0)
                throw new InvalidDataException("Whisper returned no usable transcription segments.");

            Console.WriteLine($"Whisper verification passed with {segments} segments.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
}
