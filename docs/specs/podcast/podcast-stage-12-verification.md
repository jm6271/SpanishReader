# Podcast stage 12 verification

Run these commands from the repository root on Windows 11. Set `$sourceProfile` to a saved [Stage 11 verification profile](podcast-stage-11-verification.md). The profile used for these checks has two bundled stories and four podcast fixtures. The WAV shares ID 1 with **La casa al final del camino**. The M4A shares ID 2 with **La tecnología moderna: una historia de sufrimiento**.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers

$sourceProfile = (Resolve-Path 'artifacts/podcast-stage11/profile-REPLACE').Path
$run = New-Item -ItemType Directory -Force -Path (
    'artifacts/podcast-stage12/run-' + [guid]::NewGuid().ToString('N'))
$env:SPANISHREADER_PODCAST_TEST_PROFILE = Join-Path $run.FullName 'profile'
Copy-Item -LiteralPath $sourceProfile -Destination $env:SPANISHREADER_PODCAST_TEST_PROFILE -Recurse
winapp run SpanishReader/SpanishReader.csproj --arch x64 -p Platform=x64 `
    -p EnablePodcastViewerVerification=true --detach --json
```

The launch command opens the normal Library on the copied data. With WinApp CLI 0.8.0, target the reported process ID with `-a <PID>`. The Library list uses `LibraryItems`, and each row's accessible name includes its title and media type. The search edit is `TextBox` under `LibrarySearch`. The filter flyouts use `LibraryMedia`, `LibraryLevel`, and `LibrarySort`. Row action buttons are named `Actions for <title>`. The delete confirmation uses `CloseButton` for **Cancel** and `PrimaryButton` for **Delete**.

| Check | Expected result |
| --- | --- |
| Open the copied profile | **All** shows both types with their tags. Stories have their CEFR levels. Newest and oldest compare dates across both types. In CEFR order, the graded stories appear first. |
| Change media, CEFR, and search | **Stories** and **Podcasts** show only the selected type. An A2 filter shows the A2 story and yields zero matches in **Podcasts**. Clearing the level shows podcasts again. Searching for `wav` leaves the WAV episode. Searching for `end of the road` with A2 and **Stories** matches the story's English title. |
| Open both viewers | The WAV opens in the podcast viewer with a 0:33 duration. The A2 story opens in the story reader. Returning from each viewer preserves its search, sort order, and filters. |
| Cancel and confirm deletion of the WAV | Its actions show **Delete**. Cancelling preserves the row, app audio, and transcript. Confirming removes the row, its `PodcastEpisodes` record, its five `PodcastSentences` rows, and the app file specified by `RelativeAudioPath`. The original Stage 1 WAV and the story with ID 1 remain. |
| Edit and delete the story with ID 2 | **Edit** opens the story editor. Change the Spanish title, save, and then delete the renamed story. The M4A with ID 2 retains its row, transcript, and audio. |
| Request another refresh during a pending read | `QueuedRefreshRereadsBothMediaWithTheCurrentQuery` holds the podcast summary read open while changing criteria and requesting another load. The finished refresh rereads both types and applies the current media filter, search, and order. |

## Results

On December 15, 2026, all 295 Core tests passed. The normal and verification x64 Debug builds completed with zero warnings and errors. Windows Sandbox reported a pending restart, so the five UI Automation checks ran locally on Windows 11 build 26320 with a disposable copy of the Stage 11 profile.

The desktop checks passed for mixed cards, date and CEFR ordering, search and filters, both viewer routes, and query restoration. Cancelling the WAV deletion preserved the episode. Confirming removed the episode, transcript, and app audio while preserving the original file and the story with ID 1. Editing and deleting the story with ID 2 preserved the episode, transcript, and M4A audio with ID 2. Screenshot review covered the mixed Library in light and dark themes, the no-results state, and the podcast confirmation dialog. Runtime verification covered x64 Debug.

### Locked audio review check

In a fresh copy of the verification profile, open the app-managed WAV with `$lock = [System.IO.File]::OpenRead($pathToSavedWav)` and leave that handle open while confirming the podcast deletion. The episode and transcript disappear from SQLite, the Library removes the card, and `LibraryActionWarning` reports the completed deletion and pending audio cleanup. Close the app, release the handle with `$lock.Dispose()`, and relaunch on the same profile. Startup recovery removes the leftover audio file.

This check passed locally on x64 Debug. All 296 Core tests passed, and the x64 Debug build completed with zero warnings and errors.

### Podcast load failure review check

In another copy of the verification profile, save the original `DateAdded` for the WAV episode and replace it with `invalid date` in `PodcastEpisodes`. Launch the Library and open a story while `PodcastLoadError` is visible. Return to the Library, restore the original date in the copied database, and select **Try again** (`RetryPodcasts`). The episode cards return alongside the stories and the podcast error clears.

The story opened successfully and the retry restored the mixed Library on a local x64 Debug run. All 297 Core tests passed, and the build completed with zero warnings and errors.

### Story load failure review check

In a fresh copy of the profile, save the original `DateAdded` for story ID 1 and replace it with `invalid date` in `Stories`. Open the Library, select **Podcasts**, and open the WAV episode while the story error is active. Return to the Library, restore the original date in the copied database, and select **Try again** (`RetryLibrary`). The **Podcasts** filter stays active. Selecting **All** shows the recovered story cards alongside the podcasts.

Library navigation and retry passed locally on x64 Debug. The viewer opened, and the WAV reported an audio playback error both before and after the date repair. All 298 Core tests passed, and the build completed with zero warnings and errors.
