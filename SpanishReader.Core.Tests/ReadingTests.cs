using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Core.Tests;

public class ReadingTests
{
    [Fact]
    public void LibraryOpensTheClickedStoryAndReaderReturnsToLibrary()
    {
        var navigation = new FakeNavigation();
        var story = Story();
        var library = LibraryTestSetup.CreateStoryLibrary(new FakeRepository(), navigation);
        library.OpenItemCommand.Execute(new LibraryItem(story));
        Assert.Equal(typeof(ReadingPageViewModel), navigation.Target);
        Assert.Same(story, navigation.Parameter);
        var reader = new ReadingPageViewModel(navigation, new FakeTranslation(), new FakeRepository(), new FakeLlm(), Models());
        reader.PrepareForDisplay(story);
        reader.BackCommand.Execute(null);
        Assert.Equal(typeof(MainPageViewModel), navigation.Target);
        Assert.Null(navigation.Parameter);
    }

    [Fact]
    public async Task StoredTranslationsDisplayImmediatelyWithoutEngineOrDatabaseWrites()
    {
        var translation = new FakeTranslation();
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        Assert.Equal(story.Title, vm.Title);
        Assert.Equal(story.EnglishTitle, vm.EnglishTitle);
        Assert.False(vm.HasSelection);
        Assert.Equal(story.Sentences, vm.Sentences);

        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        Assert.Equal("Segunda.", vm.SelectedSpanishText);
        Assert.Equal("Second.", vm.SelectedEnglishText);
        Assert.False(vm.IsBusy);
        Assert.Empty(translation.Calls);
        Assert.Empty(repository.Updates);

        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Equal("Primera.", vm.SelectedSpanishText);
        Assert.Equal("First.", vm.SelectedEnglishText);
        vm.PrepareForDisplay(new Story { Id = 9, Title = "Otra" });
        Assert.Equal("Otra", vm.Title);
        Assert.Empty(vm.EnglishTitle);
        Assert.Empty(vm.SelectedEnglishText);
        Assert.Empty(vm.SelectedSpanishText);
        Assert.False(vm.HasSelection);
    }

    [Fact]
    public async Task ManualEditSavesSelectedSentenceAndIsVisibleOnReselection()
    {
        var repository = new FakeRepository();
        var vm = Reader(new FakeTranslation(), repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);

        vm.BeginEditCommand.Execute(null);
        Assert.Equal("Second.", vm.EditedEnglishText);
        vm.EditedEnglishText = "  My translation.  ";
        await vm.SaveEditCommand.ExecuteAsync(null);

        Assert.Equal((1L, 12L, "My translation."), Assert.Single(repository.Updates));
        Assert.Equal("My translation.", vm.SelectedEnglishText);
        Assert.False(vm.IsEditingTranslation);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        Assert.Equal("My translation.", vm.SelectedEnglishText);
    }

    [Fact]
    public async Task FailedManualSaveRetainsDraftForRetryAndCancelLeavesOriginal()
    {
        var repository = new FakeRepository { Save = () => Task.FromException(new IOException("locked")) };
        var vm = Reader(new FakeTranslation(), repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        vm.BeginEditCommand.Execute(null);
        vm.EditedEnglishText = "  Corrected.  ";
        await vm.SaveEditCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditingTranslation);
        Assert.Equal("  Corrected.  ", vm.EditedEnglishText);
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.NotEmpty(vm.EditSaveError);

        repository.Save = () => Task.CompletedTask;
        await vm.SaveEditCommand.ExecuteAsync(null);
        Assert.Equal("Corrected.", story.Sentences[0].EnglishText);
        Assert.Empty(vm.EditSaveError);
        vm.BeginEditCommand.Execute(null);
        vm.EditedEnglishText = "Discard this";
        vm.CancelEditCommand.Execute(null);
        Assert.Equal("Corrected.", vm.SelectedEnglishText);
        Assert.Equal(2, repository.Updates.Count);
    }

    [Fact]
    public async Task ManualSaveDoesNotChangeASelectionMadeWhileDatabaseIsSaving()
    {
        var pendingSave = new TaskCompletionSource();
        var repository = new FakeRepository { Save = () => pendingSave.Task };
        var vm = Reader(new FakeTranslation(), repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        vm.BeginEditCommand.Execute(null);
        vm.EditedEnglishText = "Edited first.";
        var save = vm.SaveEditCommand.ExecuteAsync(null);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        pendingSave.SetResult();
        await save;

        Assert.Equal("Second.", vm.SelectedEnglishText);
        Assert.Equal("Edited first.", story.Sentences[0].EnglishText);
        Assert.Equal((1L, 11L, "Edited first."), Assert.Single(repository.Updates));
    }

    [Fact]
    public async Task MissingEnglishIsTranslatedTrimmedSavedAndReused()
    {
        var translation = new FakeTranslation { Translate = _ => Task.FromResult("  First.  ") };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Equal("Primera.", Assert.Single(translation.Calls));
        Assert.Equal((1L, 11L, "First."), Assert.Single(repository.Updates));
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.Equal("First.", story.Sentences[0].EnglishText);
        Assert.False(vm.CanRetry);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Single(translation.Calls);
        Assert.Single(repository.Updates);
    }

    [Fact]
    public async Task BergamotRetranslationReplacesStoredEnglishAndSavesIt()
    {
        var translation = new FakeTranslation { Translate = _ => Task.FromResult("  New English.  ") };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        Assert.False(vm.CanRetranslateWithBergamot);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.True(vm.CanRetranslateWithBergamot);

        await vm.RetranslateWithBergamotCommand.ExecuteAsync(null);

        Assert.Equal("Primera.", Assert.Single(translation.Calls));
        Assert.Equal((1L, 11L, "New English."), Assert.Single(repository.Updates));
        Assert.Equal("New English.", vm.SelectedEnglishText);
        Assert.Equal("New English.", story.Sentences[0].EnglishText);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task BergamotSaveFailureRetriesWithoutTranslatingAgain()
    {
        var translation = new FakeTranslation();
        var repository = new FakeRepository { Save = () => Task.FromException(new IOException("locked")) };
        var vm = Reader(translation, repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);

        await vm.RetranslateWithBergamotCommand.ExecuteAsync(null);
        Assert.Equal("English: Segunda.", vm.SelectedEnglishText);
        Assert.NotEmpty(vm.SaveWarningMessage);
        repository.Save = () => Task.CompletedTask;
        await vm.RetryCommand.ExecuteAsync(null);

        Assert.Single(translation.Calls);
        Assert.Equal(2, repository.Updates.Count);
        Assert.Empty(vm.SaveWarningMessage);
    }

    [Fact]
    public async Task BergamotFailureCanRetryWithoutReplacingOriginalEnglish()
    {
        var translation = new FakeTranslation { Translate = _ => Task.FromException<string>(new IOException("model")) };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story();
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        await vm.RetranslateWithBergamotCommand.ExecuteAsync(null);
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.Empty(repository.Updates);
        Assert.True(vm.CanRetry);

        translation.Translate = _ => Task.FromResult("Corrected.");
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Equal("Corrected.", vm.SelectedEnglishText);
        Assert.Equal(2, translation.Calls.Count);
        Assert.Equal((1L, 11L, "Corrected."), Assert.Single(repository.Updates));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOrBlankTranslationCanBeRetried(bool throws)
    {
        var translation = new FakeTranslation
        {
            Translate = _ => throws ? Task.FromException<string>(new IOException("Missing model")) : Task.FromResult(" \n ")
        };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Equal("Primera.", vm.SelectedSpanishText);
        Assert.Empty(vm.SelectedEnglishText);
        Assert.NotEmpty(vm.ErrorMessage);
        Assert.True(vm.RetryCommand.CanExecute(null));
        Assert.Empty(repository.Updates);
        translation.Translate = _ => Task.FromResult("First.");
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Empty(vm.ErrorMessage);
        Assert.False(vm.CanRetry);
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.Equal(2, translation.Calls.Count);
        Assert.Single(repository.Updates);
    }

    [Fact]
    public async Task SaveFailureKeepsEnglishAndRetryDoesNotTranslateAgain()
    {
        var translation = new FakeTranslation();
        var repository = new FakeRepository { Save = () => Task.FromException(new IOException("Locked")) };
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Equal("English: Primera.", vm.SelectedEnglishText);
        Assert.NotEmpty(vm.SaveWarningMessage);
        Assert.Empty(vm.ErrorMessage);
        Assert.True(vm.CanRetry);
        repository.Save = () => Task.CompletedTask;
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Empty(vm.SaveWarningMessage);
        Assert.Single(translation.Calls);
        Assert.Equal(2, repository.Updates.Count);
    }

    [Fact]
    public async Task GeneratedEnglishIsVisibleWhileSavingAndDuplicateClicksShareWork()
    {
        var pendingTranslation = new TaskCompletionSource<string>();
        var pendingSave = new TaskCompletionSource();
        var translation = new FakeTranslation { Translate = _ => pendingTranslation.Task };
        var repository = new FakeRepository { Save = () => pendingSave.Task };
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        var firstClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.True(vm.IsBusy);
        Assert.Empty(vm.SelectedEnglishText);
        var secondClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        Assert.Single(translation.Calls);
        pendingTranslation.SetResult("First.");
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.True(vm.IsBusy);
        Assert.Single(repository.Updates);
        pendingSave.SetResult();
        await Task.WhenAll(firstClick, secondClick);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task LateTranslationDoesNotReplaceAnotherSelectionButStillSaves()
    {
        var pending = new TaskCompletionSource<string>();
        var translation = new FakeTranslation { Translate = _ => pending.Task };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        var firstClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        pending.SetResult("First.");
        await firstClick;
        Assert.Equal("Segunda.", vm.SelectedSpanishText);
        Assert.Equal("Second.", vm.SelectedEnglishText);
        Assert.False(vm.IsBusy);
        Assert.Equal((1L, 11L, "First."), Assert.Single(repository.Updates));
    }

    [Fact]
    public async Task ReopeningDuringTranslationSharesWorkWithFreshStoryInstance()
    {
        var pending = new TaskCompletionSource<string>();
        var translation = new FakeTranslation { Translate = _ => pending.Task };
        var repository = new FakeRepository();
        var vm = Reader(translation, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        var oldClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        vm.Deactivate();
        var fresh = Story(missingFirst: true);
        vm.PrepareForDisplay(fresh);
        var newClick = vm.SelectSentenceCommand.ExecuteAsync(fresh.Sentences[0]);
        pending.SetResult("First.");
        await Task.WhenAll(oldClick, newClick);
        Assert.Single(translation.Calls);
        Assert.Single(repository.Updates);
        Assert.Equal("First.", fresh.Sentences[0].EnglishText);
        Assert.Equal("First.", vm.SelectedEnglishText);
        Assert.False(vm.IsBusy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NavigationInvalidatesLateUiUpdates(bool opensAnotherStory)
    {
        var pending = new TaskCompletionSource<string>();
        var repository = new FakeRepository();
        var vm = Reader(new FakeTranslation { Translate = _ => pending.Task }, repository);
        var story = Story(missingFirst: true);
        vm.PrepareForDisplay(story);
        var click = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        vm.Deactivate();
        if (opensAnotherStory) vm.PrepareForDisplay(new Story { Id = 2, Title = "Otra" });
        var before = vm.SelectedEnglishText;
        pending.SetResult("First.");
        await click;
        Assert.Equal(before, vm.SelectedEnglishText);
        Assert.False(vm.IsBusy);
        Assert.Equal((1L, 11L, "First."), Assert.Single(repository.Updates));
    }

    [Fact]
    public async Task LateFailureDoesNotClearNewerProgressAndForeignSentencesAreIgnored()
    {
        var first = new TaskCompletionSource<string>();
        var second = new TaskCompletionSource<string>();
        var translation = new FakeTranslation { Translate = text => text == "Primera." ? first.Task : second.Task };
        var vm = Reader(translation, new FakeRepository());
        var story = Story(missingFirst: true);
        story.Sentences[1].EnglishText = string.Empty;
        vm.PrepareForDisplay(story);
        await vm.SelectSentenceCommand.ExecuteAsync(new StorySentence { Id = 99, SpanishText = "Otra." });
        Assert.False(vm.HasSelection);
        var firstClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
        var secondClick = vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
        first.SetException(new IOException("Failed"));
        await firstClick;
        Assert.True(vm.IsBusy);
        Assert.Empty(vm.ErrorMessage);
        second.SetResult("Second.");
        await secondClick;
        Assert.False(vm.IsBusy);
        Assert.Equal("Second.", vm.SelectedEnglishText);
    }

    [Fact]
    public async Task RetranslationUsesParagraphContextAndReplacesSavedEnglish()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reader-{Guid.NewGuid():N}.gguf");
        File.WriteAllText(path, "installed");
        try
        {
            var pending = new TaskCompletionSource<string>();
            var llm = new RecordingLlm { Respond = () => pending.Task };
            var repository = new FakeRepository();
            var vm = new ReadingPageViewModel(new FakeNavigation(), new FakeTranslation(), repository,
                llm, new ModelDownloadService(new HttpClient(), path));
            var story = Story();
            vm.PrepareForDisplay(story);
            Assert.False(vm.CanRetranslate);
            Assert.False(vm.IsRetranslateAvailable);
            await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
            Assert.True(vm.CanRetranslate);
            Assert.True(vm.IsRetranslateAvailable);
            var retranslation = vm.RetranslateCommand.ExecuteAsync(null);
            Assert.True(vm.IsBusy);
            Assert.True(vm.IsRetranslateAvailable);
            Assert.False(vm.RetranslateCommand.CanExecute(null));
            pending.SetResult("<think></think>  Contextual English. <think>  </think>");
            await retranslation;
            Assert.True(vm.IsRetranslateAvailable);
            Assert.True(vm.RetranslateCommand.CanExecute(null));
            Assert.Contains("Previous paragraph:\nPrimera.", llm.UserPrompt);
            Assert.Contains("Current paragraph:\nSegunda.", llm.UserPrompt);
            Assert.Contains("<TARGET_SENTENCE>\nSegunda.\n</TARGET_SENTENCE>", llm.UserPrompt);
            Assert.Equal("Contextual English.", vm.SelectedEnglishText);
            Assert.Equal("Contextual English.", story.Sentences[1].EnglishText);
            Assert.Equal((1L, 12L, "Contextual English."), Assert.Single(repository.Updates));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RetranslationSaveRetryDoesNotCallModelAgain()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reader-{Guid.NewGuid():N}.gguf");
        File.WriteAllText(path, "installed");
        try
        {
            var llm = new RecordingLlm();
            var repository = new FakeRepository { Save = () => Task.FromException(new IOException("locked")) };
            var vm = new ReadingPageViewModel(new FakeNavigation(), new FakeTranslation(), repository,
                llm, new ModelDownloadService(new HttpClient(), path));
            var story = Story();
            vm.PrepareForDisplay(story);
            await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
            await vm.RetranslateCommand.ExecuteAsync(null);
            Assert.NotEmpty(vm.SaveWarningMessage);
            repository.Save = () => Task.CompletedTask;
            await vm.RetryCommand.ExecuteAsync(null);
            Assert.Empty(vm.SaveWarningMessage);
            Assert.Equal(1, llm.Calls);
            Assert.Equal(2, repository.Updates.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task LateRetranslationSavesOriginalSentenceWithoutChangingNewSelection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reader-{Guid.NewGuid():N}.gguf");
        File.WriteAllText(path, "installed");
        try
        {
            var pending = new TaskCompletionSource<string>();
            var llm = new RecordingLlm { Respond = () => pending.Task };
            var repository = new FakeRepository();
            var vm = new ReadingPageViewModel(new FakeNavigation(), new FakeTranslation(), repository,
                llm, new ModelDownloadService(new HttpClient(), path));
            var story = Story();
            vm.PrepareForDisplay(story);
            await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[0]);
            var retranslation = vm.RetranslateCommand.ExecuteAsync(null);
            await vm.SelectSentenceCommand.ExecuteAsync(story.Sentences[1]);
            pending.SetResult("New first.");
            await retranslation;
            Assert.Equal("Second.", vm.SelectedEnglishText);
            Assert.Equal("New first.", story.Sentences[0].EnglishText);
            Assert.Equal((1L, 11L, "New first."), Assert.Single(repository.Updates));
        }
        finally { File.Delete(path); }
    }

    private static ReadingPageViewModel Reader(FakeTranslation translation, FakeRepository repository) =>
        new(new FakeNavigation(), translation, repository, new FakeLlm(), Models());

    private static ModelDownloadService Models() => new(new HttpClient(),
        Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.gguf"));

    private sealed class FakeLlm : ILLMService
    {
        public Task<string> ChatAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) =>
            Task.FromResult("Contextual English.");
    }

    private sealed class RecordingLlm : ILLMService
    {
        public int Calls { get; private set; }
        public string UserPrompt { get; private set; } = string.Empty;
        public Func<Task<string>> Respond { get; set; } = () => Task.FromResult("Contextual English.");
        public Task<string> ChatAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
        {
            Calls++;
            UserPrompt = userPrompt;
            return Respond();
        }
    }

    private static Story Story(bool missingFirst = false) => new()
    {
        Id = 1, Title = "Historia", EnglishTitle = "Story",
        Sentences =
        [
            new() { Id = 11, StoryId = 1, Position = 0, SpanishText = "  Primera.\r\n\r\n", EnglishText = missingFirst ? "" : "First." },
            new() { Id = 12, StoryId = 1, Position = 1, SpanishText = "Segunda.  ", EnglishText = "Second." }
        ]
    };

    private sealed class FakeTranslation : ITranslationService
    {
        public List<string> Calls { get; } = [];
        public Func<string, Task<string>> Translate { get; set; } = text => Task.FromResult($"English: {text}");
        public Task<string> TranslateAsync(string spanish, CancellationToken cancellationToken = default)
        {
            Calls.Add(spanish);
            return Translate(spanish);
        }
    }

    private sealed class FakeRepository : IStoryRepository
    {
        public Task<Story> UpdateAsync(Story story) => throw new NotSupportedException();
        public Task DeleteAsync(long storyId) => throw new NotSupportedException();
        public List<(long StoryId, long SentenceId, string English)> Updates { get; } = [];
        public Func<Task> Save { get; set; } = () => Task.CompletedTask;
        public Task UpdateSentenceTranslationAsync(long storyId, long sentenceId, string englishText)
        {
            Updates.Add((storyId, sentenceId, englishText));
            return Save();
        }
        public Task<Story> AddAsync(Story story) => throw new NotSupportedException();
        public Task<IReadOnlyList<Story>> GetAllAsync() => throw new NotSupportedException();
    }

    private sealed class FakeNavigation : INavigationService
    {
        public Type? Target { get; private set; }
        public object? Parameter { get; private set; }
        public void Navigate<T>(object? parameter = null) where T : class
        {
            Target = typeof(T);
            Parameter = parameter;
        }
    }
}
