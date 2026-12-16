# Podcast stage 10 verification

Run from the repository root in PowerShell. The Library query tests use story and podcast fixtures in memory, including a story and podcast with the same ID and date. Add `--no-restore` to use already restored packages. [Library query tests](../SpanishReader.Core.Tests/LibraryQueryTests.cs)

```powershell
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers --filter FullyQualifiedName~LibraryQueryTests
dotnet test SpanishReader.Core.Tests/SpanishReader.Core.Tests.csproj --disable-build-servers
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 --disable-build-servers
```

For the desktop smoke test, run the Debug x64 app in a clean Windows test profile or redirect its app data to a disposable directory in a local verification build.

1. Wait for the Library to show the bundled stories.
2. Open **La casa al final del camino**. Confirm the reader shows the matching Spanish title and story text.
3. Use **Library** in the reader to return. Confirm the story is still visible.

With WinApp CLI 0.8.0, use the app PID as `-a <PID>`. Wait for the story title under `StoryLibrary`, invoke the title, then wait for `ReaderTitle` with the matching value and for `ReaderStory`. Invoke `ReaderBack` and wait for the title under `StoryLibrary` again.

## Results

On December 15, 2026, all 17 Library query cases and all 288 Core tests passed on Windows 11 x64 build 26320. The Debug x64 app built with zero warnings and errors.

| Check | Observed result |
| --- | --- |
| Identity and media filters | All returned both media types, including both items with ID 1. Stories and Podcasts each returned only the selected media type. |
| Search and CEFR filter | Trimmed, case-insensitive podcast title search worked alongside story title, English title, and author search. A CEFR level included matching stories, and clearing it included podcasts again. |
| Ordering | Both date directions ordered stories and podcasts together. Media type broke exact date and ID ties. Both CEFR directions put ungraded podcasts after graded stories and kept the podcasts newest first. |
| Empty and no matches | Empty source data and criteria that matched no items produced distinct states. |
| Story Library regression | The Library loaded both bundled stories from a disposable database. Activating **La casa al final del camino** opened its title and Spanish text in the reader. Returning to the Library showed the same card. |

The desktop check ran locally through UI Automation because Windows Sandbox reported a pending restart. A temporary build override redirected app data. Stage 12 connects podcast rows and the media filter to the WinUI Library.
