# Podcast stage 5 verification

Run these commands from the repository root on Windows. Omit `--no-restore` if the packages have yet to be restored.

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore --filter FullyQualifiedName~PodcastRepositoryTests
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --no-restore
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --no-restore
```

The [repository tests](../SpanishReader.Core.Tests/PodcastRepositoryTests.cs) create and remove a disposable SQLite database for each case.

| Check | Fixture and expected result |
| --- | --- |
| Upgrade and reopen | Create the v4 tables with a saved story, a translated sentence, and the ledger entry for a shipped bundle. Open with that bundle present, save a podcast, and reopen with a new repository instance. The database reports v5, the original story and ledger entry survive, and the ledger prevents duplicate imports. |
| Episode round trip | Save a title, relative audio path, and three translated Spanish sentences with a silent gap and a one-tick start time. The summary returns the saved metadata with a UTC date, and the full read returns the text and timings exactly in transcript order. |
| Failed write and retry | Install a trigger that rejects the second sentence insert. Reopen and check that both podcast tables are empty. Remove the trigger and retry to verify that one episode and all three sentences are saved. |
| Fresh database and repeated open | Start with no database file, open the podcast repository, and verify that it creates v5. Save two episodes and reopen. The story list stays empty, both summaries appear newest first, and reading one episode returns only its transcript. |
| Relative audio paths | Attempt to save absolute paths or a path with parent traversal. The repository rejects them before creating a database. |

## Results

- On December 12, 2026, all 196 Core tests passed, including the six podcast repository cases. The x64 Debug app built with zero warnings and errors.
- The repository checks use a relative path fixture. Audio file management, decoding, and playback have their own verification in later stages.
