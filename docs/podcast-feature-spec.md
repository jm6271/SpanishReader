# Podcast feature specification

SpanishReader lets users import local Spanish podcast audio, follow synced Spanish subtitles, and pause to reveal the English translation of a sentence. Transcription and translation run on the device during import. The Library shows podcasts alongside stories.

The [implementation plan](podcast-implementation-plan.md) divides this spec into changes you can review and verify individually. The [planning brief](https://chatgpt.com/space/page_29ca63af7d5c81918cb7db3325e86285) records the product decisions.

## Import a podcast

1. Open **Import** from the Library. **Story** is the default on a fresh visit. Select **Podcast** to see the audio import form.
2. Choose a local MP3, M4A, or WAV file. The form suggests the filename without its extension as the title and lets the user edit it.
3. Select **Import podcast**. SpanishReader copies the audio into its app data, transcribes Spanish with the selected Whisper model, and translates complete sentences with the same bundled Spanish-to-English machine translation service that story import uses.
4. Stay on the Import page while the app prepares the audio, transcribes it, translates the sentences, and saves the episode. The page shows the current stage and progress when the service can measure it. The app remains responsive and offers **Cancel** until the save starts.
5. When the save succeeds, return to the Library and confirm the episode was imported. Existing search and filter choices still apply.

Before processing, the app checks that the file is readable and a transcription model is selected and installed. When a model is needed, Import explains how to download or select one in Settings. Keep the current podcast form values when the user returns from Settings, cancels processing, or gets a recoverable error.

Reject unreadable audio, unsupported encodings, and audio that produces no usable Spanish transcript with a message the user can act on. If transcription, translation, or saving fails, explain the failed stage and allow retry. A new import is ready when it has playable audio and a complete set of translated sentences. Current story import keeps its existing handling of missing translations.

While processing, prevent a second submission or a change to the source file, media type, or model. Cancel stops the import before it is committed and cleans up staged files. If the current native translation call has to finish, show that cancellation is in progress and stop before the next sentence. A committed episode appears once even if the Library refresh fails.

## Transcription models in Settings

Use Whisper.NET with these multilingual Whisper models. The display names identify the available choices. File names identify the upstream Q5 variants.

| Display name | Model file | Download size |
| --- | --- | ---: |
| Whisper Small Q5 | `ggml-small-q5_1.bin` | About 181 MiB |
| Whisper Base Q5 | `ggml-base-q5_1.bin` | About 57 MiB |
| Whisper Medium Q5 | `ggml-medium-q5_0.bin` | About 514 MiB |
| Whisper Large V3 Turbo Q5 | `ggml-large-v3-turbo-q5_0.bin` | About 547 MiB |

Download sizes and model files come from the [whisper.cpp model catalog](https://huggingface.co/ggerganov/whisper.cpp).

- **Whisper Small Q5 is the default.** A fresh install offers it for download in Settings. The user can download another model and select it instead.
- **Multiple models can be installed.** Follow the existing optional model download pattern, with installed status, download progress, cancellation, errors, and retry for each model. Keep the current choice when another model finishes downloading.
- **Select one model for new imports.** The choice persists across restarts. An import uses the selected model for the full job.
- **Any idle model can be deleted.** After successfully deleting the selected model, clear the selection and retain that cleared state across restarts. Deleting another model keeps the current selection. If deletion fails, show the error and reflect the actual file state.
- **An import needs a fully downloaded model.** If a selected file is missing, explain how to restore or change the selection. Previously imported episodes retain their audio, subtitles, and translations when any model is deleted.

Transcription and translation work offline after the chosen model has been downloaded. Only the model download needs a connection.

## Library and podcast viewer

### Library

- The default **All** media filter shows stories and podcasts together. **Stories** and **Podcasts** each show their own media type. Mark every card with **Story** or **Podcast**.
- Opening a story goes to the existing reader. Opening a podcast goes to a dedicated podcast viewer. Use the media type and item ID together to identify a row.
- Keep existing story search fields, date and CEFR sorting, editing, and deletion. Search podcasts by title. Newest and oldest sorting compare dates across both media types. For CEFR sorting, show ungraded podcasts after graded stories. A specific CEFR filter matches stories at that level. Clearing the level filter includes podcasts again.
- Preserve the user’s Library search, sort, and filters when they return from another page. Keep the distinction between an empty Library and a search or filter with no matches.
- Ask for confirmation before deleting a podcast. Confirmed deletion removes the episode, its transcript and translations, and its app-managed audio copy. The source file remains where the user left it.

### Viewer

- Show the episode title, play and pause controls, elapsed time, duration, a seek control, and the current Spanish subtitle. Use the player’s position to update subtitles during playback and immediately after seeking. Clear the subtitle in gaps between spoken sentences.
- Selecting a subtitle with the mouse or keyboard reveals that sentence’s English translation and keeps the Spanish text visible. During playback, selection pauses and rewinds by up to three seconds, stopping at the start of the sentence if it is closer. Pressing **Play** resumes from the new position. Seeking or resuming clears the revealed translation.
- Leaving the viewer stops playback and releases the audio file. Opening another episode starts with its own audio and subtitle state. If the stored audio is missing or unreadable, show a playback error and leave the Library usable.

## Data and application boundaries

| Area | Proposed design |
| --- | --- |
| Model management | Keep the four model definitions and a saved selection in Core. Reuse the existing downloader with a distinct file path and verified source for each model. Keep the model available for the duration of an active import. |
| Audio | Give each episode a unique relative audio path under a podcasts directory in existing app data. Stage the original audio before decoding and keep the original compressed file for playback. Give Whisper the normalized audio its chosen runtime expects. Keep memory and temporary storage use practical for long episodes. |
| Transcript | Store an ordered set of sentences with Spanish text, English text, and start and end times relative to the episode. Derive sentence boundaries from the full text with the existing Spanish sentence splitter. Map boundaries to the best available timing so a single Whisper segment can contain several sentences and a sentence can span several segments. Use a predictable timing fallback if token timing is unavailable. |
| Persistence | Add episode and sentence records with a versioned migration of the existing SQLite database. Store the audio separately in app data. Publish the episode and sentences together after processing succeeds. Coordinate file and database operations so cancellation, failure, or a restart cannot expose a partly imported episode. Clean up incomplete app-owned files and make failed cleanup safe to retry. |
| App structure | Keep the model, import, transcript, persistence, and Library logic in `SpanishReader.Core`. Keep WinUI pages and platform file picking and playback in `SpanishReader`. Expose platform services through Core abstractions where needed. |

Reuse the existing translation contract, sentence splitter, SQLite migration mechanism, and app data root. [Translation service](../SpanishReader.Core/Abstractions/ITranslationService.cs) · [Sentence splitter](../SpanishReader.Core/Services/SpanishSentenceSplitter.cs) · [SQLite repository](../SpanishReader.Core/Services/SqliteStoryRepository.cs) · [App data path](../SpanishReader/Services/AppDataPath.cs)

## Windows support and release verification

The podcast release requires Windows 11 for the entire app. Set the minimum to the earliest build verified on both x64 and ARM64 and apply it consistently to the project, package metadata, and installer.

- Test the exact Whisper.NET and native runtime versions used by SpanishReader in a Release publish on clean Windows 11 x64 and ARM64 systems. Exercise the chosen minimum build with the required runtime prerequisites. [Whisper.NET runtime requirements](https://github.com/sandrohanea/whisper.net#runtimes-description)
- Verify representative MP3, AAC in M4A, and PCM WAV files through both decoding and playback. Verify a longer episode and inspect progress, resource use, and cancellation. [Windows Media Foundation formats](https://learn.microsoft.com/en-us/windows/win32/medfound/supported-media-formats-in-media-foundation)

## Acceptance scenarios

| Scenario | Expected result |
| --- | --- |
| Fresh install | Story remains the default on Import. Settings shows four Whisper choices, with Small as the default and its download available. |
| Download Small and Base, select Base, and restart | Both remain installed and Base is selected. Deleting Base clears the saved selection and keeps Small available. |
| Import Spanish audio in each supported format | Progress is visible. One episode appears with Spanish subtitles and English translations. |
| Cancel during transcription or translation, or trigger a processing error | The app stays on Import with the form values intact. The Library has no incomplete item. The same file can be retried. |
| Move the original file and restart SpanishReader | The app copy still plays. Its subtitles and English translations work even with the transcription model removed. |
| Play across multiple sentences and a silent gap | Spanish subtitles follow the spoken sentences and clear during the gap. Seeking changes the subtitle to match the new position. |
| Select a subtitle and then press Play | Audio pauses and rewinds by up to three seconds within the selected sentence. The translation matches the selected sentence. Play resumes from the rewound position. |
| Open, filter, sort, and delete items in a mixed Library | Cards show the right media tags. Search, filters, and navigation work for both types. Deleting a podcast removes its local data and audio copy. |
| Open an existing story database after upgrading | Existing stories and English translations remain available. Story import, reader, and optional model settings still work. |
