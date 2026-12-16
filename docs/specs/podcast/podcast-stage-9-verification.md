# Podcast stage 9 verification

Run from the repository root in PowerShell. The import tests use controlled transcription and translation responses, app-owned audio files in a disposable directory, and the production SQLite repository. [Import tests](../SpanishReader.Core.Tests/PodcastImportTests.cs)

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers --filter FullyQualifiedName~PodcastImportTests
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers
```

## Results

On December 15, 2026, all 15 import cases and all 279 Core tests passed on Windows 11 x64 build 26320.10137. The x64 Debug app built with zero warnings and errors.

| Check | Observed result |
| --- | --- |
| Import, progress, and model retention | The service committed one episode and two ordered sentence pairs with episode-relative timings. Progress followed model check, preparation, transcription, translation, and save, with sentence counts during translation. The original model stayed in use through save after the saved selection changed. Cancellation after the Saving notification still returned the committed episode. |
| Cancellation and retry | Cancellation during transcription or the first or last in-flight translation left no episode, sentence rows, or staged copy. A second submission during transcription was rejected. Retrying after cancellation saved exactly one episode. |
| Readiness and processing errors | Missing and cleared model selections led to Settings guidance before decoding. Unreadable, unsupported, and corrupt audio produced preparation errors. An empty transcript, punctuation, and a standalone music cue produced the no-speech error. A thrown or blank translation stopped the import. Each failure left the source intact and the Library empty. |
| Save failure | A SQLite trigger rejected the second sentence insert. Both tables stayed empty and storage reclaimed the published audio copy. After removing the trigger, a retry saved one complete episode. |

A local smoke runner exercised the x64 Debug app's Media Foundation decoder, Whisper Small Q5, the bundled Bergamot model, and the Core import service against a disposable database. PCM WAV, MP3, and AAC in M4A each committed one episode with five ordered Spanish and English sentence pairs. After reopening the database, the saved audio in each case matched its source byte for byte and no staging files remained. Runtime verification for this stage covered x64. Import-page integration is scheduled for stage 13. [Audio and model fixtures](podcast-stage-1-verification.md#prepare-the-fixtures)
