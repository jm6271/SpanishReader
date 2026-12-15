# Podcast stage 7 verification

The Windows Media Foundation Source Reader decodes the staged copy to mono 16 kHz PCM. The decoder reuses a buffer of at most 960,000 float samples (about 3.66 MiB). Each window carries its starting sample position on the episode timeline. Whisper processes one window at a time and offsets its timestamps by that position. The original encoded copy stays in staging for the eventual save. [Media Foundation formats](https://learn.microsoft.com/en-us/windows/win32/medfound/supported-media-formats-in-media-foundation) · [Source Reader format conversion](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsourcereader-setcurrentmediatype)

## Build and prepare the fixtures

Run from the repository root in PowerShell. Use the shared 33.20-second Spanish speech and Small Q5 model. [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures)

```powershell
$fixtures = (Resolve-Path artifacts/podcast-stage1/fixtures).Path
$report = (New-Item -ItemType Directory -Force artifacts/podcast-stage7).FullName
$extra = (New-Item -ItemType Directory -Force "$report/fixtures").FullName
$model = "$fixtures/ggml-small-q5_1.bin"
$env:SPANISHREADER_PODCAST_AUDIO_FIXTURES = $fixtures

dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers
dotnet publish SpanishReader/SpanishReader.csproj -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 -p:PublishProfile=win-x64 -p:EnableWhisperSmokeTest=true `
    -m:1 -p:UseSharedCompilation=false -o "$report/x64-smoke"

# Put speech in the right channel only to exercise downmixing as well as resampling.
ffmpeg -y -i "$fixtures/spanish.wav" -af 'pan=stereo|c0=0*c0|c1=c0' `
    -ar 48000 -c:a pcm_s16le "$extra/stereo-48k.wav"
ffmpeg -y -i "$fixtures/spanish.wav" -af 'pan=stereo|c0=0*c0|c1=c0' `
    -ar 48000 -c:a aac "$extra/stereo-48k.m4a"
ffmpeg -y -i "$fixtures/spanish.wav" -af "asetpts='PTS+if(gte(T,10),2/TB,0)'" `
    -c:a aac "$extra/timestamp-gap.m4a"

foreach ($length in @{ medium = 120; hour = 3600 }.GetEnumerator()) {
    ffmpeg -y -f lavfi -t $length.Value -i 'anullsrc=r=44100:cl=stereo' -i "$fixtures/spanish.wav" `
        -filter_complex '[1:a]aresample=44100,aformat=channel_layouts=stereo[s];[0:a][s]concat=n=2:v=0:a=1' `
        -c:a aac "$extra/$($length.Key).m4a"
}
Set-Content -LiteralPath "$extra/corrupt.mp3" -Value 'not audio' -NoNewline
```

## Run the checks

Each command runs in its own process and stages the source in disposable storage. Compare the reported sample counts, window size, decoded duration, temporary storage and process peak working set. The model cases include both decoding and native inference.

```powershell
function Invoke-PodcastAudioCheck {
    param([string]$File, [string]$Label, [string]$Mode, [int]$ExpectedExit = 0)
    $arguments = "--verify-podcast-audio `"$File`""
    if ($Mode) { $arguments += " `"$Mode`"" }
    $run = Start-Process -FilePath "$report/x64-smoke/SpanishReader.exe" `
        -WorkingDirectory "$report/x64-smoke" -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait `
        -RedirectStandardOutput "$report/$Label.stdout.log" -RedirectStandardError "$report/$Label.stderr.log"
    Get-Content "$report/$Label.stdout.log", "$report/$Label.stderr.log"
    if ($run.ExitCode -ne $ExpectedExit) { throw "$Label returned exit $($run.ExitCode)." }
}

foreach ($format in 'wav', 'mp3', 'm4a') {
    Invoke-PodcastAudioCheck "$fixtures/spanish.$format" "$format-decode"
    Invoke-PodcastAudioCheck "$fixtures/spanish.$format" "$format-inference" $model
}
Invoke-PodcastAudioCheck "$extra/stereo-48k.wav" 'stereo-wav' $model
Invoke-PodcastAudioCheck "$extra/stereo-48k.m4a" 'stereo-aac' $model
Invoke-PodcastAudioCheck "$extra/timestamp-gap.m4a" 'timestamp-gap'
Invoke-PodcastAudioCheck "$extra/corrupt.mp3" 'corrupt' -ExpectedExit 1
Invoke-PodcastAudioCheck "$extra/hour.m4a" 'cancel' '--cancel'
foreach ($length in 'medium', 'hour') {
    Invoke-PodcastAudioCheck "$extra/$length.m4a" "$length-decode"
    Invoke-PodcastAudioCheck "$extra/$length.m4a" "$length-inference" $model
}
```

| Check | Expected result |
| --- | --- |
| Short encodings and 48 kHz stereo input | The reported duration is within 0.1 seconds of the source. The model recognizes the same Spanish speech, with a timestamp gap between the first and second clips. The right-channel-only speech is still recognizable after downmixing. |
| AAC packet timestamp gap | A two-second jump in source packet timestamps adds two seconds to the normalized timeline compared with the continuous AAC fixture. |
| Corrupt input and cancellation | The invalid MP3 exits with a decoding error. The cancellation run reports cancellation before reaching the end. The staged file is released for cleanup. |
| Medium and hour-long input | The source durations are 2:33.20 and 1:00:33.20, with speech beginning at 2:00 and 1:00:00. Compare the speech timestamps after subtracting those offsets. Normalized data stays within 960,000 samples per window and uses zero temporary disk bytes. The Windows codec and native inference also contribute to the process peak working set. |

## Initial results

The December 14, 2026 checks ran on Windows 11 x64 build 26320.10137. All 206 Core tests passed. The x64 Debug build and trimmed x64 Release verification publish completed with zero warnings and errors. The existing Stage 1 WAV smoke test returned its five timed Spanish segments from the trimmed publish.

- The trimmed publish decoded the WAV, MP3, and M4A to 33.200, 33.242, and 33.280 seconds, respectively. Whisper Small Q5 recognized the same speech and reported the same segment times across all three. The 48 kHz stereo WAV and M4A retained the right-channel speech and decoded to 33.200 and 33.237 seconds.
- The AAC fixture with a timestamp discontinuity produced 564,480 samples, exactly 32,000 samples more than the equivalent continuous AAC. The corrupt MP3 returned exit 1. The cancellation case stopped after yielding one window and released the staged copy for removal.
- The medium and hour-long AAC files decoded to 2:33.229 and 1:00:33.226. Their five Spanish speech segments matched the short AAC timestamps after adding the 2:00 and 1:00:00 offsets. The final segment of the hour-long fixture ran from 1:00:25 to 1:00:32. Small Q5 also returned raw `[MÚSICA]` segments during the synthetic silence.

| AAC fixture | Windows | Largest window in samples | Decode peak working set | Decode and inference peak working set |
| --- | ---: | ---: | ---: | ---: |
| 33 seconds | 1 | 532,480 | 108.0 MiB | 635.9 MiB |
| 2 minutes 33 seconds | 3 | 960,000 | 110.9 MiB | 723.0 MiB |
| 1 hour 33 seconds | 61 | 960,000 | 148.6 MiB | 776.4 MiB |

The full hour-long inference run used the x64 Debug verification build. The other rows and the hour-long decode-only check used the trimmed x64 Release verification publish. Audio preparation used zero normalized temporary disk bytes throughout. The original staged copy for the hour-long fixture used 2,066,894 bytes. ARM64 runtime verification remains part of the release checks.

## Review regression checks

Core accounts for packet positions, ignores ordinary timestamp jitter, and reconciles overlaps and gaps. The decoder can synthesize up to 60 seconds of missing samples per episode. Silence already encoded in the audio has the same treatment as other recorded samples.

Whisper can move a cut into a nearby pause. When the audio carries through the cut, neighboring inference calls share up to six seconds on each side. Segment boundaries and word timestamps determine which text belongs to each call. Matching adjacent words resolve duplicates whose timestamps shifted across the cut. The decoding window remains capped at 60 seconds and the inference buffer at 72 seconds.

Use the same build commands, variables, and verification function above.

```powershell
ffmpeg -y -i "$fixtures/spanish.wav" -af 'adelay=55000:all=1' `
    -c:a pcm_s16le "$extra/boundary-speech.wav"
ffmpeg -y -i "$fixtures/spanish.wav" -af 'adelay=58800:all=1' `
    -c:a pcm_s16le "$extra/boundary-late.wav"
ffmpeg -y -t 5 -i "$fixtures/spanish.wav" -af "asetpts='PTS+if(gte(T,2),90/TB,0)'" `
    -c:a aac "$extra/jump-90s.m4a"
ffmpeg -y -stream_loop 3 -i "$fixtures/spanish.wav" `
    -af 'silenceremove=start_periods=1:start_duration=0.12:start_threshold=-38dB:stop_periods=-1:stop_duration=0.12:stop_threshold=-38dB:stop_silence=0.03:detection=peak:window=0.02' `
    -c:a pcm_s16le "$extra/continuous-speech.wav"
ffmpeg -y -ss 45 -i "$extra/continuous-speech.wav" -t 30 -c:a pcm_s16le "$extra/continuous-reference.wav"

Invoke-PodcastAudioCheck "$extra/timestamp-gap.m4a" 'review-valid-gap'
Invoke-PodcastAudioCheck "$extra/jump-90s.m4a" 'review-invalid-gap' -ExpectedExit 1
Invoke-PodcastAudioCheck "$extra/boundary-speech.wav" 'review-speech' $model
Invoke-PodcastAudioCheck "$extra/boundary-late.wav" 'review-late' $model
Invoke-PodcastAudioCheck "$extra/continuous-speech.wav" 'review-continuous' $model
Invoke-PodcastAudioCheck "$extra/continuous-reference.wav" 'review-reference' $model
```

- The valid jump adds exactly 32,000 samples. The malformed AAC has about five seconds of recorded audio. It fails the timeline check after presenting a 90-second jump, before emitting a window.
- The padded samples put the fire-rescue sentence across 1:00 at different points. Check that the sentence is recognizable once, including the words at the cut. Use the 30-second reference, offset by 45 seconds, to compare the same speech around 1:00 in the continuous fixture.

All 220 Core tests passed. The 90-second jump failed before emitting a window, and the valid AAC still decoded to 564,480 samples. The one-hour AAC still decoded in 61 windows, and the cancellation check released the staged copy after one window.

Both padded recordings retained the fire-rescue sentence across 1:00. With the continuous recording, Whisper Small Q5 emitted the sentence ending in “fabricamos ropa” once across 0:58.340–1:03.340, followed by the next sentence at 1:04.080. The 30-second reference contained the same speech around that boundary. Raw Whisper output can still include markers during silent lead-ins and recognition differences within an inference window.

The follow-up Core regression gives the same word independent midpoints of 1:00.100 and 0:59.900 in the two passes. The output retains it once, including when the right pass reports it in a separate segment before the handoff and when there is no earlier text to match.
