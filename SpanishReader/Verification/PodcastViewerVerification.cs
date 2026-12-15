using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;
using Windows.System;

namespace SpanishReader.Verification;

internal static class PodcastViewerVerification
{
    // The Stage 1 speech sample has a quiet gap after the first sentence.
    private static readonly PodcastSentence[] Transcript =
    [
        Sentence("Los equipos de rescate antiincendios lograron extinguir el fuego a las 11:35 p. m.",
            "Fire rescue teams managed to put out the fire at 11:35 p.m.", 0, 6.91),
        Sentence("Construimos nuestras casas a partir de las plantas y con ellas también fabricamos ropa.",
            "We build our houses from plants and use them to make clothes too.", 12, 17),
        Sentence("La mayoría de los alimentos que ingerimos son plantas.",
            "Most of the food we eat comes from plants.", 17, 20),
        Sentence("Sin ellas, los animales no sobrevivirían.",
            "Without them, animals would not survive.", 20, 23),
        Sentence("Durante esta fase de la historia de Europa, la Iglesia católica que había acumulado riqueza y poder fue cuestionada.",
            "During this period of European history, the Catholic Church, which had accumulated wealth and power, was challenged.", 25, 31.89)
    ];

    public static void Open(Window window, IServiceProvider services, string fixtureDirectory)
    {
        var navigation = services.GetRequiredService<INavigationService>();
        var episodes = SeedAsync(services, fixtureDirectory).GetAwaiter().GetResult();
        for (var index = 0; index < episodes.Length; index++)
        {
            long episodeId = episodes[index];
            var shortcut = new KeyboardAccelerator
            {
                Key = VirtualKey.Number1 + index,
                Modifiers = VirtualKeyModifiers.Control
            };
            shortcut.Invoked += (_, args) =>
            {
                navigation.Navigate<PodcastViewerViewModel>(episodeId);
                args.Handled = true;
            };
            window.Content.KeyboardAccelerators.Add(shortcut);
        }
        navigation.Navigate<PodcastViewerViewModel>(episodes[0]);
    }

    private static async Task<long[]> SeedAsync(IServiceProvider services, string fixtureDirectory)
    {
        var repository = services.GetRequiredService<IPodcastRepository>();
        var storage = services.GetRequiredService<PodcastAudioStorage>();
        var existing = await repository.GetEpisodeSummariesAsync().ConfigureAwait(false);
        string[] formats = ["wav", "m4a", "mp3"];
        var episodes = new long[formats.Length + 1];
        for (var index = 0; index < formats.Length; index++)
        {
            string format = formats[index];
            string title = $"Podcast de prueba ({format.ToUpperInvariant()})";
            var summary = existing.FirstOrDefault(episode => episode.Title == title);
            if (summary is null)
            {
                using var staged = await storage.StageAsync(Path.Combine(fixtureDirectory, $"spanish.{format}"))
                    .ConfigureAwait(false);
                summary = await staged.SaveAsync(title, Transcript).ConfigureAwait(false);
            }
            episodes[index] = summary.Id;
        }

        const string missingTitle = "Podcast de prueba (audio ausente)";
        var missing = existing.FirstOrDefault(episode => episode.Title == missingTitle) ??
            await repository.AddEpisodeAsync(missingTitle, $"podcasts/episode-{Guid.NewGuid():N}.wav", Transcript)
                .ConfigureAwait(false);
        episodes[^1] = missing.Id;
        return episodes;
    }

    private static PodcastSentence Sentence(string spanish, string english, double start, double end) =>
        new(spanish, english, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end));
}
