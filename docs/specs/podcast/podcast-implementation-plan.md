# Podcast implementation plan

Implement the [podcast feature spec](podcast-feature-spec.md) in order. Keep each numbered step in its own reviewable change. After each step, run its checks, record the result and any limits on what you could verify, and pause for review. Begin the next step only after the current step has been accepted. Use a disposable app data directory or test database for upgrade, failure, and deletion checks.

Run the Core suite for changes to Core and build the x64 app for changes to WinUI or its dependencies. Run the relevant checks from the step as well. Use the same short Spanish speech sample across MP3, AAC in M4A, and PCM WAV. Include several sentences and a silent gap so you can compare text, timing, and playback. Put the commands, fixture setup, and expected results for each check in the review notes so they can be repeated.

~~~powershell
dotnet test SpanishReader.Core.Tests\SpanishReader.Core.Tests.csproj
dotnet build SpanishReader\SpanishReader.csproj -p:Platform=x64
~~~

## 1. Prove Whisper.NET works in the published app

**Verified and complete.** Accepted on December 10, 2026. Clean Windows 11 x64 and ARM64 verification was confirmed on December 11, 2026. [Verification results](podcast-stage-1-verification.md#results)

Pin a matched Whisper.NET package and native runtime. Establish the minimal Core transcription boundary and add a verification entry point that calls it with explicit paths to a Small Q5 model and a short Spanish WAV file normalized for Whisper. Enable the entry point only for a verification build. Use the same publish profiles, trimming settings, and native dependencies as the release build. Keep model loading lazy during normal app startup. [App project and runtime pruning](../SpanishReader/SpanishReader.csproj) · [Release workflow](../.github/workflows/release.yml) · [Whisper.NET runtime requirements](https://github.com/sandrohanea/whisper.net#runtimes-description)

**Verify before review**

Provide the smoke command and run it from trimmed Release output on clean Windows 11 x64 and ARM64 machines or VMs with known-good audio, a verified model file, and the appropriate runtime prerequisites. Record the OS build, CPU architecture, package and runtime versions, resolved native library, and result. List any platform you could only cross-publish as unverified for inference. Confirm the app launches and opens a story with no Whisper model installed. [Stage 1 verification notes](podcast-stage-1-verification.md)

## 2. Require Windows 11

**Verified and complete.** Accepted on December 11, 2026, including the clean x64 and ARM64 installer, launch, and transcription checks on build 26100. [Verification results](podcast-stage-2-verification.md#results)

Drop Windows 10 support for the entire app. Set the minimum to the earliest Windows 11 build verified on both x64 and ARM64. Align the project minimum, both device-family entries in the package manifest, and the shared Inno Setup minimum for the unpackaged x64 and ARM64 installers. Document the supported Windows version. [App project](../SpanishReader/SpanishReader.csproj) · [Package manifest](../SpanishReader/Package.appxmanifest) · [Installer script](../setup/setup.iss) · [Inno Setup MinVersion](https://jrsoftware.org/inno-setup/documentation/topic_setup_minversion.htm)

**Verify before review**

Check the project, manifest, and both installer configurations for the same Windows 11 minimum. On that build, verify both architectures can install and launch. Run the step 1 verification command from an installation produced by the same script to confirm transcription. All runtime and installer testing is on Windows 11.

[Stage 2 verification commands and results](podcast-stage-2-verification.md)

## 3. Add the Whisper catalog and saved model selection

**Verified and complete.** Accepted on December 11, 2026. [Verification results](podcast-stage-3-verification.md#results)

Add the four catalog entries in Core with fixed artifact identities, separate local files, and expected hashes. Reuse the existing download service for each model. Keep installation state separate from the saved model choice. Distinguish an unset preference on first run from a selection cleared by the user deleting a model. Give a running import stable access to its model until processing finishes. [Existing downloader](../SpanishReader.Core/Services/ModelDownloadService.cs) · [Upstream model files](https://huggingface.co/ggerganov/whisper.cpp)

**Verify before review**

Use isolated storage and a controlled download source. Verify the initial Small preference, two installed models, selection restored after restart, and no selection change after a download or deletion of a different model. Delete the selected model and restart to verify that the choice remains cleared. Cover failed or interrupted downloads, an externally missing model file, a delete failure, and deletion attempted while the model is in use.

[Stage 3 verification commands and results](podcast-stage-3-verification.md)

## 4. Add Whisper controls to Settings

**Verified and complete.** Accepted on December 12, 2026. [Verification results](podcast-stage-4-verification.md#results)

Bind a podcast transcription section to the catalog. Show the current selection, per-model installed status, download size and progress, cancellation, retry, selection, and deletion. Follow the existing optional model UI and preserve its download and removal behavior for the current language and read-aloud models. [Settings page](../SpanishReader/Views/SettingsPage.xaml) · [Settings view model](../SpanishReader.Core/ViewModels/SettingsPageViewModel.cs) · [Existing download view model](../SpanishReader.Core/ViewModels/ModelDownloadViewModel.cs)

**Verify before review**

In the normal Settings page, start and cancel a download, retry it, install two models, switch the selection, restart the app, and delete the selected model. Confirm Settings shows no selected model afterward. Check keyboard access and verify the existing model controls still show the correct states.

[Stage 4 verification commands and results](podcast-stage-4-verification.md)

## 5. Store podcast episodes and timed sentences

**Verified and complete.** Accepted on December 12, 2026. [Verification results](podcast-stage-5-verification.md#results)

Add podcast metadata and sentence records through the SQLite schema migration path. Use the same database with separate podcast tables. Store a relative audio path, date added, and ordered Spanish and English sentences with timing. Support reading episode summaries separately from loading the full transcript. Keep the story repository’s existing behavior. [SQLite schema and migration](../SpanishReader.Core/Services/SqliteStoryRepository.cs) · [Existing repository tests](../SpanishReader.Core.Tests/StoryRepositoryTests.cs)

**Verify before review**

Upgrade a database at schema version 4 containing stories, saved translations, and bundled-story records. Close and reopen it, verify the original records, and round-trip a podcast and its ordered sentences. Verify a failed episode write leaves no episode or sentence rows. Test a fresh database and a repeated open.

[Stage 5 verification commands and results](podcast-stage-5-verification.md)

## 6. Manage podcast audio files and cleanup

**Verified and complete.** Accepted on December 14, 2026. [Verification results](podcast-stage-6-verification.md#results)

Add Core storage for uniquely named audio copies in the app’s podcast directory. Stage before decoding, publish the saved episode only after its audio is in place, and keep recovery limited to files owned by this feature. Make deletion and cleanup retryable across file and database failures. Use the established app data root. [App data path](../SpanishReader/Services/AppDataPath.cs)

**Verify before review**

Against temporary storage, move the source and reopen the saved episode. Simulate a cancelled copy, failed database write after the audio is in place, and restart with an abandoned staged file. Check that no incomplete episode becomes visible and that cleanup leaves other episodes and the source file intact. Force a delete or cleanup failure and verify recovery on retry.

[Stage 6 verification commands and results](podcast-stage-6-verification.md)

## 7. Decode the supported audio formats

**Verified and complete.** Accepted on December 14, 2026. [Verification results](podcast-stage-7-verification.md#initial-results) · [Review regression checks](podcast-stage-7-verification.md#review-regression-checks)

Add the audio preparation adapter that reads the staged MP3, M4A, or WAV and supplies mono audio at the sample rate required by the pinned Whisper runtime. Use a Core abstraction if decoding needs Windows APIs. Preserve the episode time base and bound the decoded working set for a long file. Leave the staged original available for playback. [Windows Media Foundation formats](https://learn.microsoft.com/en-us/windows/win32/medfound/supported-media-formats-in-media-foundation)

**Verify before review**

Decode all three encodings of the short sample, check the duration and sample timeline, and run the Small model against the normalized result from each. Include stereo input, a different input sample rate, corrupt audio, and cancellation during preparation. Compare peak memory across decoding and Whisper input for files of different lengths, including one around an hour, to check that decoded buffers stay bounded as duration increases. Record temporary storage and check timing accuracy near the end.

[Stage 7 verification commands and results](podcast-stage-7-verification.md)

## 8. Derive timed Spanish sentences from Whisper output

**Verified and complete.** Accepted on December 15, 2026. [Verification results](podcast-stage-8-verification.md#results) · [Review regression checks](podcast-stage-8-verification.md#review-regression-checks)

Map the Whisper result to ordered Spanish sentences. Reuse the Spanish splitter with a text-to-timing mapping. Use available token timing where it works and a deterministic fallback when only segment timing is available. Carry positions across decode or inference windows so time remains relative to the original episode. [Spanish sentence splitter](../SpanishReader.Core/Services/SpanishSentenceSplitter.cs)

**Verify before review**

Use fixed inputs for two sentences in one segment, one sentence across segments, missing token timing, a boundary between inference windows, and a silent gap. Check that the Spanish text stays complete and the timings are ordered and bounded by the episode duration. Assert which sentence interval contains sample timestamps, including positions on either side of a seek and a point in the gap. Spot-check timestamps against the short real clip.

[Stage 8 verification commands and results](podcast-stage-8-verification.md)

## 9. Assemble the podcast import service in Core

**Verified and complete.** Accepted on December 15, 2026. [Verification results](podcast-stage-9-verification.md#results)

Connect readiness checks, staged audio, decoding, the selected transcription model, timed sentences, translation, and storage. Translate sentences in order using `ITranslationService`. Expose progress by stage and cancellation until the save begins. Retain the selected model for the job and report a completed save separately from Library navigation. [Translation contract and cancellation behavior](../SpanishReader.Core/Abstractions/ITranslationService.cs) · [Existing story import flow](../SpanishReader.Core/ViewModels/ImportPageViewModel.cs)

**Verify before review**

Drive the service with controlled transcriber and translator results. Verify the saved sentence pairs, stage order, and a single successful commit. Cancel during transcription and during an in-flight translation, then retry. Simulate a missing model, empty transcript, failed translation, and failed save. Verify cleanup, useful failure information, and absence of partial Library records in each case.

[Stage 9 verification commands and results](podcast-stage-9-verification.md)

## 10. Add a typed Library list in Core

**Verified and complete.** Accepted on December 15, 2026. [Stage 10 verification commands and results](podcast-stage-10-verification.md)

Add the Core Library projection with a media type and ID, and extend the query to work on both story and podcast summaries. Include the media filter, title search for podcasts, date ordering across types, and CEFR behavior from the spec. Keep the existing story collection bindings and commands working until step 12 adopts the mixed list. [Library view model](../SpanishReader.Core/ViewModels/MainPageViewModel.cs) · [Existing Library query tests](../SpanishReader.Core.Tests/LibraryQueryTests.cs)

**Verify before review**

Use a mixed collection including a story and podcast with the same numeric ID. Exercise search, all three media filters, both date directions, CEFR criteria, an empty Library, and zero matches. Run the existing Library tests, build the x64 app, and open a story from the current Library.

## 11. Build the podcast viewer

**Verified and complete.** [Stage 11 verification commands and results](podcast-stage-11-verification.md#results)

Add the dedicated WinUI page, playback adapter, and Core subtitle state. Play the saved audio and resolve the subtitle from the current playback position. On activation, pause and reveal the English text for the selected sentence. Release playback resources on navigation away. Register the page and view model with the existing navigation and dependency setup. [Navigation service](../SpanishReader/Services/NavigationService.cs) · [App service registration](../SpanishReader/App.xaml.cs)

**Verify before review**

Provide a local verification launch that opens the registered page with a saved test episode and known timed transcript. Play, seek backward and forward, cross a silence, select a sentence with the mouse and keyboard, and press Play to resume. Confirm that the displayed translation belongs to the selected sentence. Test leaving the page during playback, opening a second episode, and opening an episode with missing audio. Use the same saved test episode for the normal Library route in step 12.

## 12. Wire the Library cards, filters, and actions

**Verified and complete.** [Stage 12 verification commands and results](podcast-stage-12-verification.md)

Wire the Library view model to load and refresh both media types. Bind the WinUI Library to the mixed list. Add **Story** and **Podcast** tags and the media filter. Open each type in its own viewer. Wire the podcast delete action and confirmation to the episode and audio cleanup. Keep story edit and delete available. [Library markup](../SpanishReader/Views/MainPage.xaml) · [Library actions](../SpanishReader/Views/MainPage.xaml.cs)

**Verify before review**

Open the app on a mixed test database. Review the tags, filters, search, ordering, and no-results message. Open each media type and return to the same query state. Verify that a refresh requested during an earlier load is applied with the active criteria. Cancel a podcast deletion, then confirm one and check the app copy and transcript are removed. Edit and delete a story and verify that a podcast with the same ID is unaffected.

## 13. Wire podcast import into the Import page

**Verified and complete.** [Stage 13 verification commands and results](podcast-stage-13-verification.md)

Add the Story and Podcast choice, the podcast audio picker and title, Settings guidance, progress, cancellation, and retry. Keep Story selected by default on a fresh visit. After a successful podcast save, return to the Library and refresh it through the existing navigation pattern. [Import page](../SpanishReader/Views/ImportPage.xaml) · [Import view model](../SpanishReader.Core/ViewModels/ImportPageViewModel.cs)

**Verify before review**

Start from a clean test profile and complete the normal flow from Settings to Import to the Library and viewer. Check Story default, picker cancellation, missing model guidance and return from Settings, double-submit prevention, visible progress, cancelling and retrying, and an invalid file. Confirm that a saved episode is present only once after reopening the Library. Import a story through the same page to check for regression.

## 14. Verify the release builds end to end

**Local x64 checks complete.** Both installers compiled. The clean baseline installer runs and native ARM64 checks are pending. [Stage 14 procedure and results](podcast-stage-14-verification.md#results)

Run the release verification on the published x64 and ARM64 builds at the agreed Windows baseline. Keep any fix discovered here in a focused follow-up change with its own verification.

**Verify before review**

Smoke-test all four model variants on short audio. Import and play each supported audio format, run a long episode with progress and cancellation, and verify subtitle timing and pause-to-translate. Remove the original audio and the transcription model, restart, and play the saved episode offline. Check a migrated story library and the current optional model settings. Record the installer and runtime evidence, supported OS builds, known limitations, and outcomes for the [spec’s acceptance scenarios](podcast-feature-spec.md#acceptance-scenarios).
