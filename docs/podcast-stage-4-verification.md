# Podcast stage 4 verification

Run these commands from the repository root on Windows. Omit `--no-restore` if the packages have yet to be restored.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --no-restore
```

Use a clean Windows test account or an isolated app data directory for the desktop check.

1. In the Library, open **Settings**. Confirm that **Podcast transcription** lists all four models with their download sizes. On first run, Small should be selected and marked **Not downloaded**. Confirm the language and Kokoro models show **Not downloaded**, with **Download** enabled and **Delete** disabled.
2. Download Small, cancel it while the download is active, and confirm the row shows **Download paused** and **Resume download**. Resume Small and download Base. Confirm both rows show **Downloaded** and Small is still selected.
3. Use Tab to reach the Base **Select** button and Space to activate it. Restart the app and confirm Base is selected and both models are still installed.
4. Open the Base **Delete** confirmation and cancel it. Confirm the selection is still Base. Open it again and confirm the deletion. Verify Settings shows **No model selected**, Base can be downloaded again, and Small is still installed. Restart once more and verify that the selection is still cleared.

## Results

- On December 12, 2026, the Core suite passed all 190 tests and the x64 app build succeeded with zero warnings and errors. The new Settings tests used controlled responses for cancellation and retry after a download failure, and checked the saved selection after reloading.
- The desktop check ran on Windows 11 x64 build 26320 using WinApp CLI 0.8.0. Windows Sandbox was disabled, so the verification build redirected app data to a disposable directory. Settings downloaded Small and Base from the pinned catalog URLs. The files were 190,085,487 bytes and 59,707,625 bytes respectively.
- The desktop check verified cancellation and resume, all four size labels, keyboard selection, selection after restart, and both canceling and confirming deletion. Small stayed installed, and the cleared selection survived another restart. The language and read-aloud controls showed the expected states for a clean app data directory.
- This stage exercised Small and Base through installation. The Medium and Large V3 Turbo checks covered their Settings controls and size labels.
