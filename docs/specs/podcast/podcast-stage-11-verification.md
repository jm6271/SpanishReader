# Podcast stage 11 verification

Run from the repository root in PowerShell on Windows 11. Use the shared `spanish.wav`, `spanish.mp3`, and `spanish.m4a` created by the [Stage 1 fixture setup](podcast-stage-1-verification.md#prepare-the-fixtures). This check uses a fixed five-sentence transcript and the app's saved audio copies. It requires no transcription model.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers

$fixtures = (Resolve-Path 'artifacts/podcast-stage1/fixtures').Path
$env:SPANISHREADER_PODCAST_TEST_PROFILE = (New-Item -ItemType Directory -Force -Path (
    'artifacts/podcast-stage11/profile-' + [guid]::NewGuid().ToString('N'))).FullName

winapp run SpanishReader/SpanishReader.csproj --arch x64 -p Platform=x64 `
    -p EnablePodcastViewerVerification=true --detach --json -- --verify-podcast-viewer $fixtures
```

The verification build starts on **Podcast de prueba (WAV)**. Use **Ctrl+1** for WAV, **Ctrl+2** for M4A, **Ctrl+3** for MP3, and **Ctrl+4** for the missing-audio episode. These shortcuts are available when the verification command is supplied. The normal app build excludes the command and the test profile override.

| Check | Expected result |
| --- | --- |
| Play and cross the gap | The clock advances toward 0:33. The sentence about the fire rescue team clears by 0:07 and the sentence about houses and plants appears at 0:12. |
| Seek forward and backward | Seek to 0:14, then to 0:02, then to 0:09. The slider and clock follow the seek, with the matching plants or rescue subtitle, and no subtitle at 0:09. |
| Mouse selection | Click the rescue subtitle during playback near 0:02 and again in a separate run near 0:05. The first click rewinds to the start of the sentence. The second rewinds three seconds. Each click pauses and keeps the Spanish text next to “Fire rescue teams managed to put out the fire at 11:35 p.m.” |
| Keyboard selection, resuming, and seeking | While paused at 0:14, focus the Spanish subtitle and press Space. The plants translation appears. Press **Play** to clear it and continue from the same position. Pause, activate a subtitle, and seek to 0:09. The translation and Spanish subtitle both clear. |
| Leave during playback | While playing, select **Library**. The story Library opens and playback stops. The saved audio file can be opened with exclusive access. |
| Open another episode | Use **Ctrl+2** and **Ctrl+3**. Each episode starts paused at 0:00 with its own title and no revealed translation. Play and seek in both encodings. |
| Missing audio | Use **Ctrl+4**. The episode title appears with “The saved audio file is missing.” Return to the Library and open the WAV episode again with **Ctrl+1**. |
| Replay | Start near 0:32 and let playback finish. **Play** returns at 0:33. Press it again and confirm playback restarts with the rescue subtitle. |

With WinApp CLI 0.8.0, target the PID reported by the launch command. The viewer exposes `PodcastBack`, `PodcastTitle`, `PodcastPlayPause`, `PodcastSeek`, `PodcastElapsed`, `PodcastDuration`, `PodcastSubtitle`, `PodcastTranslation`, and `PodcastError`. Use `ui set-value PodcastSeek 14` to seek to 14 seconds through UI Automation. Use `ui click` for mouse input and `ui send-keys space --target PodcastSubtitle --via send-input` for keyboard activation.

For stage 12, keep the disposable profile. Launch the verification build again with that same `SPANISHREADER_PODCAST_TEST_PROFILE` and omit the viewer command to start in the Library with the same saved episodes.

## Results

On December 15, 2026, all 292 Core tests passed on Windows 11 x64 build 26320. Both x64 Debug builds completed with zero warnings and errors. The local UI Automation run passed all eight checks. WAV, AAC in M4A, and MP3 each showed a duration of 0:33 and played from the selected position after seeking. The WAV subtitle cleared across the gap during uninterrupted playback. Mouse and keyboard selection revealed the matching English sentence. The slider held its position while paused, and resuming or seeking cleared the translation.

Returning to the Library during playback released the WAV file for exclusive read/write access. The existing story reader opened from the Library and returned successfully. Switching episodes reset the clock and translation, and the missing-audio error still allowed navigation to the Library and back to the WAV episode.

The desktop checks used a disposable local profile because Windows Sandbox reported a pending restart. Screenshots confirmed the viewer layout in light and dark themes and the missing-audio state. Runtime coverage for this step was x64 Debug. The saved profile is under `artifacts/podcast-stage11` for reuse in stage 12.

After adding rewind on subtitle selection, all 293 Core tests passed. A local x64 check confirmed mouse selection rewound to the sentence start at 0:00 and keyboard selection at 0:05 rewound to 0:02. Playback resumed from the rewound position and cleared the translation.
