# SpanishReader

[![Build and test](https://github.com/jm6271/SpanishReader/actions/workflows/ci.yml/badge.svg)](https://github.com/jm6271/SpanishReader/actions/workflows/ci.yml)

SpanishReader is a Windows app for reading Spanish stories with sentence-by-sentence English translations. Stories and translations are stored locally, and translation uses a bundled offline model.

SpanishReader requires Windows 11 version 24H2 (build 26100) or later. Installers are available for x64 and ARM64.

## Using the app

1. In the library, select **Import**. Enter a Spanish title, CEFR level, and Spanish story text; an English title and author are optional. Select **Import story** to translate and save it.
2. Select a story in the library to read it. Select a sentence to see its English translation.
3. If a translation is missing or incorrect, select one of the retranslate buttons to enter a translation manually, translate using the default machine translation model, or translate in-context with an LLM.
4. Use the reader’s playback controls to listen with an installed Windows Spanish voice. To use Kokoro, select it under **Settings → Read aloud** and download its 326 MB model. Both engines work offline and offer voice and speed controls.
5. Use the library search, CEFR filter, and sort menu to find stories. A story's actions menu lets you edit or delete it.

## Podcasts

Import a local Spanish podcast to listen with synchronized Spanish subtitles and see English translations for individual sentences. SpanishReader uses Whisper to transcribe the audio and its offline translation model to translate the transcript.

1. Under **Settings → Podcast transcription**, download and select a Whisper model.
2. In the library, select **Import**, then **Podcast**. Choose an MP3, M4A, or WAV file, enter a title, and select **Import podcast**. Transcription and translation may take some time.
3. Open the podcast from the library. Use **Play/Pause** and the seek slider to navigate the audio. Select the Spanish subtitle to pause playback and reveal its English translation.

## Installing the LLM

An LLM can optionally be installed for in-context translations. It can be downloaded from the settings page. The LLM can run on any available GPUs or on the CPU. Currently `Qwen3-1.7B-Q8_0` is used.

## Screenshot

![Reader View](docs/screenshots/reader.jpg)

## Bundled stories

See [Bundled stories](docs/bundled-stories.md) for authoring, translation, and first-run import details.

## Building from source

On Windows, install the .NET 11 SDK and the Windows development tools needed for WinUI 3. Open `SpanishReader.slnx` in Visual Studio, or build from a terminal:

```powershell
dotnet build SpanishReader\SpanishReader.csproj -p:Platform=x64
```

The application project is in `SpanishReader/`; application logic and its tests are in `SpanishReader.Core/` and `SpanishReader.Core.Tests/`. Run the core tests with:

```powershell
dotnet test SpanishReader.Core.Tests\SpanishReader.Core.Tests.csproj
```
