# Podcast stage 6 verification

Run the commands from the repository root in PowerShell. Prepare the Spanish speech fixtures using the stage 1 audio commands. Use the same three sentences and silent gap in `spanish.mp3`, `spanish.m4a`, and `spanish.wav`. The Whisper model download is unnecessary for these checks. [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures)

```powershell
$env:SPANISHREADER_PODCAST_AUDIO_FIXTURES = (Resolve-Path artifacts/podcast-stage1/fixtures).Path
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore --disable-build-servers --filter FullyQualifiedName~PodcastAudioStorageTests
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --no-restore --disable-build-servers
```

Omit `--no-restore` if the packages have yet to be restored. Without the fixture environment variable, the tests use deterministic bytes to exercise the same storage operations. Each case copies its source and creates its SQLite database in a disposable directory. [Storage tests](../SpanishReader.Core.Tests/PodcastAudioStorageTests.cs)

| Check | Fixture and expected result |
| --- | --- |
| Reopen after moving the source | For each encoding, stage and save the audio, then move the source. A new repository and storage instance return the saved transcript and a byte-for-byte copy of the original audio. The moved source remains intact. |
| Cancel during copying | Cancel after writing and flushing the first buffer. The staged file is removed, the episode list stays empty, and the same source can be staged again. Disposing the new stage removes its copy. |
| Fail the database write after publishing audio | Observe the final file when SQLite receives the save. Use a trigger to reject the second sentence insert. The episode and transcript roll back, the audio copy is reclaimed, and saving succeeds on retry after removing the trigger. |
| Recover after restart | Seed a staged file and a final file with no episode, then run recovery through a new repository and storage instance. Recovery removes both abandoned files and preserves saved audio, the source, unrelated files, and a stage held by another storage instance. Running recovery twice is safe. |
| Recover during a save | Pause a save after the move and before the database write. A second storage instance waits to recover until the save finishes, then preserves the saved copy. |
| Retry after a failed database read | Temporarily rename the episode table. Recovery reports the read failure and preserves the files. Restore the table and retry to reclaim only the orphan. |
| Retry deletion after database and file failures | Use a SQLite trigger to reject deletion and verify the episode, transcript, and audio are intact. Remove the trigger and hold the audio open on Windows. Deletion removes the episode and transcript, and reports that file cleanup failed. Release the file and retry with a new storage instance. The app copy is removed and the other episode and source stay intact. |

## Results

- On December 14, 2026, all 205 Core tests passed on Windows 11 x64 build 26320.10137 using the shared Spanish speech fixtures. The x64 Debug app built with zero warnings and errors.
- Recovery was exercised through new Core storage and repository instances against disposable app data, including the Windows file-lock failure. The WinUI launch path was build-verified. Decoding and playback have their own verification in later stages.
