# Podcast stage 14 verification

The release baseline is Windows 11 24H2, build 26100, on native x64 and ARM64. Use a clean account or VM for each target. Record the full build including its update revision, the OS and process architectures, and the installed Visual C++ runtime version. Use the [Stage 2 target setup](podcast-stage-2-verification.md#verify-on-windows-11-version-24h2) and [Stage 1 runtime prerequisites](podcast-stage-1-verification.md#run-the-smoke-test).

## Build the installers and verification publishes

Run from the repository root with the .NET 11 SDK and Inno Setup 6. Set `$compiler` to the local `ISCC.exe` path if Inno Setup is installed elsewhere. Use a fresh output directory for every candidate and retain the publish and compiler logs. The installers use the ordinary Release publishes. The separate verification publishes enable the existing native loader smoke command and disposable local profile.

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$stage = (New-Item -ItemType Directory -Path (
    'artifacts/podcast-stage14/' + [guid]::NewGuid().ToString('N')) -Force).FullName
$installerOutput = (New-Item -ItemType Directory -Path "$stage/installer").FullName
$compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
$version = '0.4.0-stage14'  # Use the candidate version for release sign-off.

dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers `
    --results-directory $stage --logger 'trx;LogFileName=core.trx'
if ($LASTEXITCODE) { throw 'Core tests failed.' }

$targets = @(
    @{ Arch = 'x64'; Platform = 'x64'; Allowed = 'x64compatible' }
    @{ Arch = 'arm64'; Platform = 'ARM64'; Allowed = 'arm64' }
)
foreach ($target in $targets) {
    $rid = "win-$($target.Arch)"
    foreach ($kind in 'release', 'verification') {
        $name = "$($target.Arch)-$kind"
        $publish = Join-Path $stage $name
        $flags = @()
        if ($kind -eq 'verification') {
            $flags = '-p:EnableWhisperSmokeTest=true', '-p:EnablePodcastViewerVerification=true'
        }
        dotnet publish SpanishReader/SpanishReader.csproj -c Release -r $rid --self-contained true `
            "-p:Platform=$($target.Platform)" "-p:PublishProfile=$rid" -m:1 `
            -p:UseSharedCompilation=false -o $publish @flags *> "$stage/$name.log"
        if ($LASTEXITCODE) { throw "Publish failed. See $stage/$name.log." }
        ./tools/Test-TrimmedLlama.ps1 -PublishDirectory $publish
    }

    $setupName = "spanishreader-stage14-$($target.Arch)"
    & $compiler "/DMyAppVersion=$version" "/DPublishDir=$stage/$($target.Arch)-release" `
        "/DAllowedArchitecture=$($target.Allowed)" "/O$installerOutput" "/F$setupName" `
        setup/setup.iss *> "$stage/$setupName.log"
    if ($LASTEXITCODE) { throw "Installer compilation failed. See $stage/$setupName.log." }
    Get-FileHash -LiteralPath "$installerOutput/$setupName.exe"
}
```

Confirm that the evaluated project minimum and both package manifest device family minimums are `10.0.26100.0` and the shared installer minimum is `10.0.26100`. For both publishes of each architecture, check the PE machine type of `SpanishReader.exe` and the four native Whisper DLLs in `runtimes/win-<architecture>`. Expect `0x8664` on x64 and `0xAA64` on ARM64. Compare SHA-256 for the four DLLs across the ordinary and verification publishes for each target. Record installer SHA-256, app version, and source revision with each run.

## Smoke-test the native runtime

Prepare the PCM WAV, MP3, and AAC in M4A from the [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures). Prepare an invalid WAV with plain text contents. The [Stage 7 fixture commands](podcast-stage-7-verification.md#build-and-prepare-the-fixtures) include an hour-long M4A for checking cancellation after progress becomes visible. Use the [app model catalog](../SpanishReader.Core/Models/WhisperModelDefinition.cs) to obtain and verify the pinned Small, Base, Medium, and Large V3 Turbo Q5 model files.

On each baseline target, copy the matching verification publish and run the [Stage 1 smoke command](podcast-stage-1-verification.md#run-the-smoke-test) once per model against the short WAV. Use distinct stdout and stderr paths for each model. Require exit code 0, a resolved loader path from the matching architecture directory, and timestamped Spanish covering all three subjects in the fixture. Check the text and timing even when the command exits successfully. Record the managed and native Whisper package versions and the segment count.

## Exercise the installed app

On each baseline target, install the matching ordinary Release installer and capture its exit code and setup log. Use the normal app start and the UI to run the scenarios below. Make copies of source fixtures for the checks that move a file. For upgrade testing, install the previous story-only release in a separate test account or snapshot, save a story with an English translation, and then run the candidate installer over that installation. Retain the pre-upgrade database or snapshot.

| Scenario | Required evidence |
| --- | --- |
| Fresh installation and Settings | Story is selected on a fresh Import page. Settings lists all four Whisper models, with Small selected and available for download. Language model and read-aloud settings show the expected clean-account states. |
| Model installation, selection, and deletion | Download Small and Base. Select Base and restart. Verify both files and the saved Base selection. Delete Base, confirm Small remains, and verify the cleared selection after another restart. Select Small for the subsequent imports. |
| MP3, AAC in M4A, and PCM WAV | Import each short file through the picker. Confirm visible progress, one correctly tagged episode per file, complete translated sentences, playback, and a saved copy matching each source by SHA-256. |
| Long import, cancellation, and retry | Record duration and resource use during the long import. Wait for transcription progress, cancel, and verify the draft survives, the app remains responsive, and no episode or staged audio remains. Retry the same source. Run a corrupt-file check and confirm the error keeps the draft and leaves no partial episode. |
| Subtitle timing and translation | Play across several sentences and into the known silent gap. Check that seeking updates or clears the subtitle. Select a subtitle during playback, confirm pause and a rewind of up to three seconds clamped to that sentence, and confirm the English text matches. Resume and confirm the translation clears. |
| Offline restart | Move the original fixture out of its selected folder. Delete the transcription model in Settings. Close the app, disconnect the test target from the network, relaunch, and play and translate from the saved episode. |
| Mixed Library | Check Story and Podcast tags, title search, all media filters, and interleaved date ordering. Reopen each media type. Cancel and then confirm a podcast deletion. Verify only its episode, sentences, and app audio copy are removed and the source still exists. |
| Upgrade and story regression | Open the previously saved story and reveal its English translation. Check the old story database migrated and retained its data. Import and read a new story. Open Settings and exercise the current language and read-aloud controls. |

Attach evidence per target. Include one check result per scenario, fixture details, the setup log, and supporting screenshots or recordings for progress, subtitle timing, and offline playback. Report cross-publish and developer-host runs separately from the two native baseline runs.

## Results

On December 16, 2026, the Release candidate was built from `ec7ddacc8607687150b1cd26bad37db4c9637e46` with .NET SDK 11.0.101. All 299 Core tests passed. The x64 and ARM64 ordinary and verification publishes completed with trimming and ReadyToRun enabled. The x64 publish reported `NU1900` because NuGet vulnerability data was unavailable during restore. The four publishes passed the LLamaSharp metadata check. Both evaluated project minimums, both package device family minimums, and the installer minimum matched build 26100.

Both app hosts and all four native Whisper libraries had the expected PE machine type. Each native library had the same SHA-256 in the ordinary and verification publishes for its architecture. The ordinary app assemblies omitted the opt-in verification types. The package references for Whisper.NET and its CPU runtime were both 1.9.1.

| Installer compiled with Inno Setup 6.7.4 | SHA-256 |
| --- | --- |
| `spanishreader-stage14-x64.exe` | `065D1B81EA9C0A835BE527C6A14C535B019C8164897AC9876F61391568E4CF37` |
| `spanishreader-stage14-arm64.exe` | `D8975E55A36C71E833D1EAF864DCC471126B4C8E376DFA7D816B766077D7478D` |

### x64 developer host

The host ran Windows 11 26H2 build 26320.10270 with an x64 OS and process, .NET 11.0.1, and Visual C++ runtime DLL version 14.52.37029.0. The Release verification build loaded its x64 `runtimes/win-x64/whisper.dll` for all four models. Every run returned exit code 0 and timestamped Spanish for all three subjects in the 33-second fixture. The segment counts were five for Small, six for Base, four for Medium, and four for Large V3 Turbo. Base made more recognition errors in the final clip than the other variants. Raw output, hashes, build logs, and installers are in the local `artifacts/podcast-stage14` directory.

The UI checks started the published verification build normally in disposable profiles. Windows Sandbox was disabled on the host. The ordinary x64 Release also started with a fresh isolated app-data directory and opened **La casa al final del camino** from its bundled Library.

| Scenario | x64 developer-host result |
| --- | --- |
| Fresh profile and optional settings | Story was selected on first opening Import. All four Whisper choices appeared, with Small selected. The language model and Kokoro were available for download and Windows TTS was selected. |
| Model downloads and selection | Settings downloaded Small and Base with the catalog hashes. Both remained installed after restart with Base selected. Deleting Base cleared the selection across a second restart and kept Small installed. |
| Audio formats | PCM WAV, MP3, and AAC in M4A each produced one playable episode with five translated sentences. Each saved audio copy matched the source by SHA-256. |
| Corrupt input and long cancellation | The corrupt WAV showed a decoding error, kept its draft, and saved no episode. The 60:33 M4A showed transcription progress with the submit button disabled. The app's peak working set was about 382 MiB at the transcription sample on the final pass. Two cancellations, including one after retry, retained the selected file and left no episode or staged audio. |
| Subtitle timing and translation | The subtitle cleared during the WAV gap and changed after seeking from 0:09 to 0:13. Selecting the fire-rescue sentence while playing from 0:04 paused near 0:01 and showed its matching English translation. Resuming cleared the translation. |
| Offline restart | The original WAV was moved and Small was deleted in Settings. Playback and subtitle translation worked after a restart under the network-restricted execution environment. An outbound HTTPS probe from that environment failed while the host remained online. |
| Mixed Library | Story and Podcast tags, all three media filters, title search, and both date orders worked across two stories and three episodes. Cancel preserved the MP3 episode. Confirming deletion removed its row, transcript, and saved audio copy and kept the source file. |
| Story migration and regression | The app opened a version 4 story database fixture and migrated it to version 5. The existing story and its saved translation appeared in the Reader. A subsequent story import appeared in the Library. |

### Baseline and installer execution

The x64 host used for Stage 14 runs a newer build than the 24H2 baseline and already has SpanishReader 0.3.1 installed. The UI checks used the published folders. The native x64 baseline and clean installer checks remain pending.

For the manual ARM64 pass, take the installer from `artifacts/podcast-stage14/installer/spanishreader-stage14-arm64.exe` and copy the `artifacts/podcast-stage14/arm64-verification` directory. Small and the short audio fixtures are under `artifacts/podcast-stage1/fixtures`. Base, Medium, and Large V3 Turbo are under `artifacts/podcast-stage14/models`. Run the smoke and installed-app scenarios on the ARM64 baseline and add the results here.
