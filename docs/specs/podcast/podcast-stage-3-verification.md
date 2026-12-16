# Podcast stage 3 verification

Run these commands from the repository root on Windows. Omit `--no-restore` if the packages have yet to be restored.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore --filter FullyQualifiedName~WhisperModelTests
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --no-restore
```

The catalog tests create disposable app data and serve small fixture payloads through an in-process HTTP handler. Each payload has its own expected hash. Reopening the service uses the same directory to check persistence. The fixtures exercise the real downloader and file operations without network access or changes to the app's data.

| Scenario | Expected result |
| --- | --- |
| Open with empty app data and download Base, then select Base and download Small | Small starts as the preference before any files exist. Both files install independently. Base remains selected after reopening. |
| Delete another model, then delete the selected model | Only deleting the selected model clears the preference. Reopening and downloading the model again keep the preference cleared. |
| Read the selection while its shared lock is held | The read waits for the update, then returns the saved choice. |
| Concurrently delete Small and select Base from separate service instances | Both operations wait for the shared lock. Base remains selected after reopening, regardless of which operation acquires the lock first. |
| Return a truncated or invalid download, or cancel before verification | The partial file is unavailable to imports. A truncated download resumes on retry. A complete, valid partial verifies on retry without a new request. A bad hash discards the partial. |
| Remove the selected file outside the service | The saved selection survives. Acquiring the model reports the missing file. Downloading the same model restores access. |
| Hold the file open while requesting deletion | Windows reports a deletion failure. The installed file and preference are still present, and retry succeeds after the file is released. |
| Acquire two leases, then select another model | Both existing leases still use the original file. A new lease uses the new selection. Deletion is rejected until all leases for the target model are released. |

## Results

- The Core suite passed all 188 tests, including nine tests for the Whisper catalog and service. The x64 app build succeeded with zero warnings and errors.
- The four pinned catalog entries use the upstream SHA-256 hashes and byte counts. The existing Stage 1 Small fixture also matched its catalog hash and its 190,085,487-byte length. [Pinned upstream revision](https://huggingface.co/ggerganov/whisper.cpp/tree/5359861c739e955e79d9a303bcbc70fb988958b1) · [Small pointer](https://huggingface.co/ggerganov/whisper.cpp/raw/main/ggml-small-q5_1.bin) · [Base pointer](https://huggingface.co/ggerganov/whisper.cpp/raw/main/ggml-base-q5_1.bin) · [Medium pointer](https://huggingface.co/ggerganov/whisper.cpp/raw/main/ggml-medium-q5_0.bin) · [Large V3 Turbo pointer](https://huggingface.co/ggerganov/whisper.cpp/raw/main/ggml-large-v3-turbo-q5_0.bin)
- The automated download and retry checks used the controlled source. The December 11, 2026 review confirmed Stage 3 verification was complete.
