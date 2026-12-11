# Podcast stage 1 verification

SpanishReader uses Whisper.NET 1.9.1 with the matching CPU runtime. The opt-in verification command runs the Core Spanish transcription service from the WinUI executable and prints timestamps, Spanish text, and native loader diagnostics. It takes explicit model and WAV paths and runs before the app opens its Library.

## Publish the verification build

Run from the repository root in PowerShell. The commands use the same profiles, trimming, and ReadyToRun settings as the installer workflow. Use fresh output directories for verification and ordinary Release builds.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 -m:1 -p:UseSharedCompilation=false

dotnet publish SpanishReader/SpanishReader.csproj -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 -p:PublishProfile=win-x64 -p:EnableWhisperSmokeTest=true `
    -m:1 -p:UseSharedCompilation=false -o artifacts/podcast-stage1/x64-smoke

dotnet publish SpanishReader/SpanishReader.csproj -c Release -r win-arm64 --self-contained true `
    -p:Platform=ARM64 -p:PublishProfile=win-arm64 -p:EnableWhisperSmokeTest=true `
    -m:1 -p:UseSharedCompilation=false -o artifacts/podcast-stage1/arm64-smoke
```

Omit `-p:EnableWhisperSmokeTest=true` for an ordinary Release publish. Each publish should contain `whisper.dll`, `ggml-whisper.dll`, `ggml-base-whisper.dll`, and `ggml-cpu-whisper.dll` under its matching `runtimes/win-<architecture>` directory. The PE machine type should match the target. Run `./tools/Test-TrimmedLlama.ps1 -PublishDirectory <publish-dir>` against each publish to check the existing LLamaSharp trim rules.

## Prepare the fixtures

Use the multilingual Small Q5 model and verify the downloaded file against its published SHA-256. [Small Q5 model](https://huggingface.co/ggerganov/whisper.cpp/blob/0b364b566045a405be7225ee1e415a073e04da77/ggml-small-q5_1.bin)

The audio combines three Spanish recordings from the FLEURS `es_419` test split, prepared by the podscripter project from A. Conneau et al., *FLEURS: Few-shot Learning Evaluation of Universal Representations of Speech*. The fixture adds two seconds of silence after the first clip and encodes the same speech to PCM WAV, MP3, and AAC in M4A. Use the WAV for stage 1. [Fixture dataset](https://huggingface.co/datasets/podscripter-project/test-fixtures/tree/6e1c1ec/es) · [FLEURS](https://huggingface.co/datasets/google/fleurs) · [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)

```powershell
$fixtures = (New-Item -ItemType Directory -Force artifacts/podcast-stage1/fixtures).FullName
$model = Join-Path $fixtures 'ggml-small-q5_1.bin'
curl.exe --fail --location --output $model 'https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-small-q5_1.bin?download=true'
if ($LASTEXITCODE) { throw 'Model download failed.' }
if ((Get-FileHash -LiteralPath $model).Hash -ne 'AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB') {
    throw 'Small Q5 model hash mismatch.'
}

$base = 'https://huggingface.co/datasets/podscripter-project/test-fixtures/resolve/6e1c1ec/es'
$clips = '10931675615482490825', '4963359825952343829', '5047945814639237534'
foreach ($clip in $clips) {
    curl.exe --fail --location --output "$fixtures/$clip.wav" "$base/fleurs_es_419_test_$clip.wav?download=true"
    if ($LASTEXITCODE) { throw "Speech fixture download failed for $clip." }
}

ffmpeg -i "$fixtures/$($clips[0]).wav" -f lavfi -t 2 -i 'anullsrc=r=16000:cl=mono' `
    -i "$fixtures/$($clips[1]).wav" -i "$fixtures/$($clips[2]).wav" `
    -filter_complex 'concat=n=4:v=0:a=1' -ac 1 -ar 16000 -c:a pcm_s16le "$fixtures/spanish.wav"
ffmpeg -i "$fixtures/spanish.wav" -c:a mp3_mf -ar 44100 -b:a 128k -write_xing 0 "$fixtures/spanish.mp3"
ffmpeg -i "$fixtures/spanish.wav" -c:a aac "$fixtures/spanish.m4a"
```

The MP3 command uses a Windows FFmpeg build with `mp3_mf`. The tested WAV was 33.20 seconds of 16 kHz mono 16-bit PCM. Its SHA-256 was `E18580B9F26079CC02416CBC023D909E9EF91FDE4D5F8AD28288FECECF686712`. FFmpeg versions can produce different WAV headers.

## Run the smoke test

Copy the matching publish directory and fixtures to a clean Windows 11 test machine for each architecture. Use a Visual C++ v14 Redistributable that supports the OS under test and matches the process architecture. For x64, the CPU or VM must expose AVX, AVX2, FMA, and F16C. [Whisper.NET 1.9.1 prerequisites](https://github.com/sandrohanea/whisper.net/tree/1.9.1#runtimes-description) · [Microsoft Visual C++ Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist)

```powershell
$publish = (Resolve-Path artifacts/podcast-stage1/x64-smoke).Path  # Use arm64-smoke on ARM64.
$fixtures = (Resolve-Path artifacts/podcast-stage1/fixtures).Path
$report = (Resolve-Path artifacts/podcast-stage1).Path
$run = Start-Process -FilePath "$publish/SpanishReader.exe" -WorkingDirectory $publish `
    -ArgumentList "--verify-whisper `"$fixtures/ggml-small-q5_1.bin`" `"$fixtures/spanish.wav`"" `
    -RedirectStandardOutput "$report/whisper.stdout.log" -RedirectStandardError "$report/whisper.stderr.log" `
    -PassThru -Wait
Get-Content "$report/whisper.stdout.log", "$report/whisper.stderr.log"
"Exit code: $($run.ExitCode)"
```

- Expect exit 0 and ordered, timestamped Spanish text covering the fire rescue, the use of plants for clothing and food, and the role of the Catholic Church in European history. The pause after the first clip should be visible in the timestamps. Minor recognition differences are acceptable.
- Run with only `--verify-whisper` to check usage and exit 2. Pass a missing model path alongside the WAV to check the error and exit 1.
- Launch without arguments on a fresh profile with no Whisper model in app data. Open **La casa al final del camino** from the Library and check that the Reader shows the story.
- Record the Windows build and update revision, OS and process architecture, Visual C++ runtime version, both NuGet versions, loader path, and result. If a run fails, record whether the native files exist and whether the CPU and redistributable prerequisites are met before attributing the failure to Windows.

## Results

| Check | Result |
| --- | --- |
| Core suite and x64 app build | 176 tests passed. The x64 build reported zero warnings and errors. |
| Windows 11 x64 developer host | Version 26H2, build 26320.10137, x64 OS and process, .NET 11.0.1, Visual C++ runtime DLL version 14.52.37029.0. The trimmed Release app loaded `runtimes/win-x64/whisper.dll` from Whisper.NET Runtime 1.9.1 and returned five timed Spanish segments with exit 0. The usage and missing-model checks returned 2 and 1. |
| Model-free startup and Reader | The same publish opened the existing Library and **La casa al final del camino** on the developer host with no Whisper model installed. Library and Reader screenshots are in the local artifacts directory. |
| ARM64 cross-publish | Trimmed Release publish succeeded on x64. All four Whisper DLLs had ARM64 PE headers under `runtimes/win-arm64`. |
| Ordinary x64 Release publish | The smoke test type is absent from the app assembly metadata. All four Whisper native DLLs match the verification publish by SHA-256. |
| Existing trim checks | The LLamaSharp metadata check passed on both verification publishes and the ordinary x64 Release publish. |
| Clean Windows 11 targets | The December 11, 2026 review confirmed verification on clean Windows 11 x64 and ARM64 targets. [Stage 2 runtime verification](podcast-stage-2-verification.md#results) |

The stage 1 review dropped Windows 10 from the support and test matrix. Stage 2 sets and verifies the Windows 11 minimum. [Stage 2 plan](podcast-implementation-plan.md#2-require-windows-11)

## Review fixes

- All 179 Core tests passed, including rejection of forward-only WAV streams before model loading and sample decoding from padded PCM and extensible PCM WAV files.
- For the early-exit check, FFmpeg repeated the 33.20-second fixture four times (`-stream_loop 3`). On the Windows 11 x64 host, stopping after the first segment took 14.54 seconds before the fix and 0.03 seconds after it. Explicit caller cancellation also stopped enumeration.
- The trimmed x64 verification publish produced identical text and timestamps for all five segments with the original WAV and a copy with a three-byte `JUNK` chunk and its pad byte inserted before `fmt `. The LLamaSharp trim check passed.
