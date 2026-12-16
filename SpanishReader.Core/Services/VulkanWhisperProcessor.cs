using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Whisper.net;

namespace SpanishReader.Core.Services;

/// <summary>Runs the checked whisper.cpp API in the Vulkan runtime shipped by Whisper.net.</summary>
internal sealed class VulkanWhisperProcessor : IDisposable
{
    private static readonly Lazy<NativeApi> Api = new();
    private nint _context;

    private VulkanWhisperProcessor(nint context) => _context = context;

    public static unsafe VulkanWhisperProcessor Open(string modelPath, int gpuDevice)
    {
        try
        {
            if (!WhisperVulkanRuntime.GetDevices().Any(device => device.Index == gpuDevice))
                throw new WhisperGpuException("The selected Vulkan device is unavailable.");

            var api = Api.Value;
            var options = api.ContextDefaults();
            options.UseGpu = 1;
            options.GpuDevice = gpuDevice;
            options.FlashAttention = 0; // Match the existing Whisper.net factory options.

            // This entry point checks both model and state allocation before returning.
            // Whisper.net 1.9.1 allocates the state later and can pass null into inference.
            fixed (byte* path = System.Text.Encoding.UTF8.GetBytes(modelPath + '\0'))
            {
                nint context = api.Open(path, options);
                return context != 0
                    ? new(context)
                    : throw new WhisperGpuException("Whisper could not initialize the model on the selected GPU.");
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            throw new WhisperGpuException("Whisper could not start the Vulkan runtime.", exception);
        }
    }

    public async IAsyncEnumerable<SegmentData> ProcessAsync(ReadOnlyMemory<float> samples,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Native results belong to the context. Copy the results for this bounded audio
        // window before reusing the context or returning its audio buffer to the decoder.
        var segments = await Task.Run(() => ProcessWindow(samples, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return segment;
        }
    }

    private unsafe List<SegmentData> ProcessWindow(ReadOnlyMemory<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var api = Api.Value;
        var options = api.FullDefaults(0); // WHISPER_SAMPLING_GREEDY, as used by the managed processor.
        options.NoContext = 1; // Each window gets its context from the shared audio in SpanishReader.
        options.PrintProgress = options.PrintRealtime = options.PrintTimestamps = 0;
        options.TokenTimestamps = 1;
        options.AbortCallback = (nint)(delegate* unmanaged[Cdecl]<nint, byte>)&ShouldAbort;
        var token = GCHandle.Alloc(cancellationToken);
        try
        {
            options.AbortData = GCHandle.ToIntPtr(token);
            fixed (byte* language = "es\0"u8)
            fixed (float* audio = samples.Span)
            {
                options.Language = (nint)language;
                int result = api.Full(_context, options, audio, samples.Length);
                cancellationToken.ThrowIfCancellationRequested();
                if (result != 0)
                    throw new WhisperGpuException($"Whisper GPU inference failed (code {result}).");
            }
        }
        catch (SEHException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WhisperGpuException("Whisper GPU inference failed.", exception);
        }
        finally
        {
            token.Free();
        }

        int count = api.SegmentCount(_context);
        List<SegmentData> segments = new(count);
        for (int segment = 0; segment < count; segment++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? text = Marshal.PtrToStringUTF8(api.SegmentText(_context, segment));
            if (string.IsNullOrEmpty(text))
                continue;

            var tokens = new WhisperToken[api.TokenCount(_context, segment)];
            for (int index = 0; index < tokens.Length; index++)
            {
                var native = api.GetToken(_context, segment, index);
                tokens[index] = new()
                {
                    Text = Marshal.PtrToStringUTF8(api.TokenText(_context, segment, index)) ?? "",
                    Id = native.Id,
                    TimestampId = native.TimestampId,
                    Start = native.Start,
                    End = native.End,
                    DtwTimestamp = native.DtwTimestamp,
                    Probability = native.Probability,
                    ProbabilityLog = native.ProbabilityLog,
                    TimestampProbability = native.TimestampProbability,
                    TimestampProbabilitySum = native.TimestampProbabilitySum,
                    VoiceLen = native.VoiceLength,
                };
            }

            segments.Add(new(text, TimeSpan.FromMilliseconds(api.SegmentStart(_context, segment) * 10),
                TimeSpan.FromMilliseconds(api.SegmentEnd(_context, segment) * 10), 0, 0, 0,
                api.NoSpeechProbability(_context, segment), "es", tokens));
        }
        return segments;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ShouldAbort(nint data) =>
        GCHandle.FromIntPtr(data).Target is CancellationToken { IsCancellationRequested: true } ? (byte)1 : (byte)0;

    public unsafe void Dispose()
    {
        nint context = Interlocked.Exchange(ref _context, 0);
        if (context != 0)
            Api.Value.Free(context);
    }

    // Match whisper.h in the whisper.cpp revision pinned by Whisper.net 1.9.1.
    // C++ bools are one byte. The native defaults fill the fields we do not change.
    [StructLayout(LayoutKind.Sequential)]
    private struct ContextOptions
    {
        public byte UseGpu, FlashAttention;
        public int GpuDevice;
        public byte Dtw;
        public int AlignmentHeadsPreset, TopMostHeads;
        public nuint HeadCount;
        public nint Heads;
        public nuint DtwMemorySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FullOptions
    {
        public int Strategy, Threads, TextContext, OffsetMs, DurationMs;
        public byte Translate, NoContext, NoTimestamps, SingleSegment, PrintSpecial, PrintProgress, PrintRealtime,
            PrintTimestamps, TokenTimestamps;
        public float TokenThreshold, TokenSumThreshold;
        public int MaxLength;
        public byte SplitOnWord;
        public int MaxTokens;
        public byte Debug;
        public int AudioContext;
        public byte Diarization;
        public nint SuppressRegex, InitialPrompt;
        public byte CarryInitialPrompt;
        public nint PromptTokens;
        public int PromptTokenCount;
        public nint Language;
        public byte DetectLanguage, SuppressBlank, SuppressNonSpeechTokens;
        public float Temperature, MaxInitialTimestamp, LengthPenalty, TemperatureIncrement, EntropyThreshold,
            LogProbabilityThreshold, NoSpeechThreshold;
        public int GreedyBestOf, BeamSize;
        public float BeamPatience;
        public nint SegmentCallback, SegmentData, ProgressCallback, ProgressData, EncoderCallback, EncoderData,
            AbortCallback, AbortData, LogitsFilterCallback, LogitsFilterData, GrammarRules;
        public nuint GrammarRuleCount, StartRule;
        public float GrammarPenalty;
        public byte UseVoiceActivityDetection;
        public nint VoiceActivityModelPath;
        public VoiceActivityOptions VoiceActivity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VoiceActivityOptions
    {
        public float Threshold;
        public int MinimumSpeechMs, MinimumSilenceMs;
        public float MaximumSpeechSeconds;
        public int PaddingMs;
        public float OverlapSeconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenData
    {
        public int Id, TimestampId;
        public float Probability, ProbabilityLog, TimestampProbability, TimestampProbabilitySum;
        public long Start, End, DtwTimestamp;
        public float VoiceLength;
    }

    private sealed unsafe class NativeApi
    {
        private static nint Export(string name) => WhisperVulkanRuntime.Export("whisper.dll", name);

        public readonly delegate* unmanaged[Cdecl]<ContextOptions> ContextDefaults =
            (delegate* unmanaged[Cdecl]<ContextOptions>)Export("whisper_context_default_params");
        public readonly delegate* unmanaged[Cdecl]<byte*, ContextOptions, nint> Open =
            (delegate* unmanaged[Cdecl]<byte*, ContextOptions, nint>)Export("whisper_init_from_file_with_params");
        public readonly delegate* unmanaged[Cdecl]<int, FullOptions> FullDefaults =
            (delegate* unmanaged[Cdecl]<int, FullOptions>)Export("whisper_full_default_params");
        public readonly delegate* unmanaged[Cdecl]<nint, FullOptions, float*, int, int> Full =
            (delegate* unmanaged[Cdecl]<nint, FullOptions, float*, int, int>)Export("whisper_full");
        public readonly delegate* unmanaged[Cdecl]<nint, void> Free =
            (delegate* unmanaged[Cdecl]<nint, void>)Export("whisper_free");
        public readonly delegate* unmanaged[Cdecl]<nint, int> SegmentCount =
            (delegate* unmanaged[Cdecl]<nint, int>)Export("whisper_full_n_segments");
        public readonly delegate* unmanaged[Cdecl]<nint, int, nint> SegmentText =
            (delegate* unmanaged[Cdecl]<nint, int, nint>)Export("whisper_full_get_segment_text");
        public readonly delegate* unmanaged[Cdecl]<nint, int, long> SegmentStart =
            (delegate* unmanaged[Cdecl]<nint, int, long>)Export("whisper_full_get_segment_t0");
        public readonly delegate* unmanaged[Cdecl]<nint, int, long> SegmentEnd =
            (delegate* unmanaged[Cdecl]<nint, int, long>)Export("whisper_full_get_segment_t1");
        public readonly delegate* unmanaged[Cdecl]<nint, int, float> NoSpeechProbability =
            (delegate* unmanaged[Cdecl]<nint, int, float>)Export("whisper_full_get_segment_no_speech_prob");
        public readonly delegate* unmanaged[Cdecl]<nint, int, int> TokenCount =
            (delegate* unmanaged[Cdecl]<nint, int, int>)Export("whisper_full_n_tokens");
        public readonly delegate* unmanaged[Cdecl]<nint, int, int, nint> TokenText =
            (delegate* unmanaged[Cdecl]<nint, int, int, nint>)Export("whisper_full_get_token_text");
        public readonly delegate* unmanaged[Cdecl]<nint, int, int, TokenData> GetToken =
            (delegate* unmanaged[Cdecl]<nint, int, int, TokenData>)Export("whisper_full_get_token_data");
    }
}

internal sealed class WhisperGpuException(string message, Exception? innerException = null)
    : Exception(message, innerException);
