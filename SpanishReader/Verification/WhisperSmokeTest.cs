using System.Text;
using SpanishReader.Core.Verification;

namespace SpanishReader.Verification;

internal static class WhisperSmokeTest
{
    public static async Task<int> RunAsync(string[] paths)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (paths.Length != 2 && (paths.Length != 3 || paths[2] != "--compare-devices"))
        {
            Console.Error.WriteLine("Usage: SpanishReader.exe --verify-whisper <model.bin> <spanish-16k-mono.wav> [--compare-devices]");
            return 2;
        }

        try
        {
            await WhisperVerification.RunAsync(paths[0], paths[1], Console.Out, paths.Length == 3);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
}
