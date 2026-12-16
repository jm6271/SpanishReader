namespace SpanishReader.Core.Models;

// These names are persisted by WhisperModelService.
public enum WhisperModelId
{
    SmallQ5,
    BaseQ5,
    MediumQ5,
    LargeV3TurboQ5
}

public sealed record WhisperModelDefinition(WhisperModelId Id, string DisplayName, string FileName,
    long DownloadSizeBytes, string Sha256)
{
    // Pin the revision so a resumed download always targets the same artifact.
    private const string DownloadRoot =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";

    public string DownloadUrl => DownloadRoot + FileName;
}

public static class WhisperModelCatalog
{
    public const WhisperModelId DefaultModel = WhisperModelId.SmallQ5;

    public static IReadOnlyList<WhisperModelDefinition> Models { get; } = Array.AsReadOnly<WhisperModelDefinition>(
    [
        new(WhisperModelId.SmallQ5, "Whisper Small Q5", "ggml-small-q5_1.bin", 190_085_487,
            "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
        new(WhisperModelId.BaseQ5, "Whisper Base Q5", "ggml-base-q5_1.bin", 59_707_625,
            "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"),
        new(WhisperModelId.MediumQ5, "Whisper Medium Q5", "ggml-medium-q5_0.bin", 539_212_467,
            "19fea4b380c3a618ec4723c3eef2eb785ffba0d0538cf43f8f235e7b3b34220f"),
        new(WhisperModelId.LargeV3TurboQ5, "Whisper Large V3 Turbo Q5", "ggml-large-v3-turbo-q5_0.bin", 574_041_195,
            "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")
    ]);
}
