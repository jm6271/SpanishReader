# Podcast stage 8 verification

Run from the repository root in PowerShell. Use the same Spanish speech encoded as PCM WAV, MP3, and AAC in M4A and the same Whisper Small Q5 model. [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures)

```powershell
$fixtures = (Resolve-Path artifacts/podcast-stage1/fixtures).Path
$report = (New-Item -ItemType Directory -Force artifacts/podcast-stage8).FullName
$model = "$fixtures/ggml-small-q5_1.bin"
$env:SPANISHREADER_PODCAST_AUDIO_FIXTURES = $fixtures

dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers
dotnet publish SpanishReader/SpanishReader.csproj -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 -p:PublishProfile=win-x64 -p:EnableWhisperSmokeTest=true `
    -m:1 -p:UseSharedCompilation=false -o "$report/x64-smoke"

ffmpeg -y -i "$fixtures/spanish.wav" -af 'adelay=55000:all=1' -c:a pcm_s16le "$report/boundary.wav"
ffmpeg -hide_banner -i "$fixtures/spanish.wav" -af 'silencedetect=noise=-40dB:d=0.5' -f null -

function Invoke-SentenceCheck {
    param([string]$Audio, [string]$Label)
    $run = Start-Process -FilePath "$report/x64-smoke/SpanishReader.exe" `
        -WorkingDirectory "$report/x64-smoke" `
        -ArgumentList "--verify-podcast-audio `"$Audio`" `"$model`" --sentences" -WindowStyle Hidden -PassThru -Wait `
        -RedirectStandardOutput "$report/$Label.stdout.log" -RedirectStandardError "$report/$Label.stderr.log"
    Get-Content "$report/$Label.stdout.log", "$report/$Label.stderr.log"
    if ($run.ExitCode -ne 0) { throw "$Label returned exit $($run.ExitCode)." }
}

foreach ($format in 'wav', 'mp3', 'm4a') {
    Invoke-SentenceCheck "$fixtures/spanish.$format" $format
}
Invoke-SentenceCheck "$report/boundary.wav" 'boundary'
```

The [fixed-input tests](../SpanishReader.Core.Tests/PodcastSentenceTimingTests.cs) cover two sentences in a segment, a sentence spanning segments and an inference cut, missing and invalid token times, repeated text, and bounds with overlapping segment times. The lookup checks sample positions before and after forward and backward seeks and at the ends of intervals and in silence. The fallback divides untimed text by character position and uses the episode-relative timestamps of the nearest available anchors.

Each short recording should produce five sentences. Check the first sentence about the rescue team, the next three about plants, and the final one about European history. Look for no active sentence at 0:09, within the quiet portion reported by FFmpeg. On the padded WAV, the rescue sentence should appear once across 1:00 and the standalone music cues in the silent lead-in should leave that lead-in clear. The final sentence should keep its full text across the two raw segments.

## Results

On December 14, 2026, all 255 Core tests passed on Windows 11 x64 build 26320.10137. The x64 Debug build and trimmed x64 Release verification publish succeeded. The real-audio checks below used the trimmed publish and Whisper Small Q5.

| Fixture | Decoded duration | Observed result |
| --- | ---: | --- |
| Short WAV | 33.200 s | Five sentences and 85 token timings |
| Short MP3 | 33.242 s | Five sentences and 85 token timings |
| Short M4A | 33.280 s | Five sentences and 88 token timings |
| WAV padded by 55 seconds | 88.200 s | Five sentences across two windows. The rescue sentence appeared once at 0:56–1:02. The final sentence joined the two raw segments at 1:19.645–1:25.645. The silent lead-in stayed clear despite the raw `[MÚSICA]` segments. |

All sentence intervals were ordered and within the decoded duration. All three short encodings left 0:07–0:12 clear, including the quiet point at 0:09. FFmpeg detected quiet in the WAV from 0:06.904 to 0:10.795 and from 0:11.066 to 0:11.742. Whisper placed the first WAV sentence at 0:00.010, about 1.2 seconds ahead of the first sound above the detection threshold. Runtime verification for this stage covered x64.

## Review regression checks

The fixed-input tests verify that `Hola.` and `Adiós.` keep their 0:01–0:02 and 0:07–0:08 intervals when the periods have no token timing, including when the first period arrives in a separate segment. They also verify that removing a standalone `[MÚSICA]` cue between `Buenos días` and `Bienvenidos.` preserves the two subtitles and clears the interval from 0:02 to 0:12. All 258 Core tests passed after the fixes.

The x64 Debug build and trimmed x64 Release publish passed again. The release run produced five ordered sentences in each of the four fixtures. The short WAV now ends its first subtitle at 0:06.910, close to the quiet detected at 0:06.904. All three short encodings still had no subtitle at 0:09. The padded WAV still showed the rescue sentence once across 1:00.
