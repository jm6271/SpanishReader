# Podcast stage 13 verification

Run from the repository root on Windows 11. Use the WAV and Whisper Small Q5 model from the [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures). A longer WAV makes it easier to check the controls during transcription. For the invalid audio check, save plain text in a file with a `.wav` extension.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers

$profile = New-Item -ItemType Directory -Force -Path (
    'artifacts/podcast-stage13/profile-' + [guid]::NewGuid().ToString('N'))
$env:SPANISHREADER_PODCAST_TEST_PROFILE = $profile.FullName
winapp run SpanishReader/SpanishReader.csproj --arch x64 -p Platform=x64 `
    -p EnablePodcastViewerVerification=true --detach --json --devtools off
```

| Check | Expected result |
| --- | --- |
| Open Import and select Podcast | Story starts selected. The picker offers MP3, M4A, and WAV. Choosing a file suggests its filename without the extension. After editing the title, dismissing the picker keeps both fields. |
| Import before installing a model | Import shows model guidance. **Open Settings** opens the Podcast transcription section. Download and select a model, then use **Import** to return to the same audio and edited title. |
| Import a corrupt WAV | Import gives an actionable audio error and keeps the selected file and title. The Library and app audio directory have no new episode. |
| Import the longer WAV and cancel during transcription | The current stage is visible. The file picker, title, media choice, Library navigation, and submit action are disabled during processing. Cancel returns the form to an editable state after cleanup, with both fields intact and no episode saved. |
| Retry, play, and return to the Library | Import shows progress and returns to the Library with a success message. The new card opens in the podcast viewer. Play and select a subtitle to reveal its English translation, then return to the Library and confirm there is one card and one saved episode. The app audio copy matches the source file. |
| Open Import again and submit a story | Story starts selected and saves through the existing form. The Library shows the new story and still has one copy of the episode. |

## Results

On December 15, 2026, all 298 Core tests passed. The normal and verification x64 Debug builds completed with zero warnings and errors. Windows Sandbox reported a pending restart, so the UI Automation checks ran locally on Windows 11 build 26320 using a disposable profile.

All six checks passed. The Settings check used a complete cached Small Q5 partial file. The normal Download action verified its hash and finished installation locally. The retry imported a 2:12 WAV, saved 19 timed sentences, and produced a playable copy with English translation in the viewer. The copy matched the source byte for byte. Restarting the app showed one podcast and the newly imported story. Screenshot review covered the podcast form in both themes, missing-model guidance, invalid audio, active transcription, cancellation, and the translated subtitle.

### Review checks

A 560-pixel-tall window kept missing-model and invalid-audio errors visible above the scrolling form. Open Settings and the import footer remained reachable. At 420 pixels wide, Cancel stayed visible and stopped transcription. A Core regression test confirmed that an inaccessible picker result clears the previous audio selection, while dismissing the picker preserves the draft. The x64 Debug build completed with zero warnings and all 299 Core tests passed.
