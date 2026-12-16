using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpanishReader.Core.Services;

public sealed record WhisperDeviceOption(string Id, string Name, bool IsAvailable = true)
{
    public string DisplayName => IsAvailable ? Name : $"{Name} (unavailable)";
}

public sealed class WhisperDeviceSettings
{
    public static WhisperDeviceOption Auto { get; } = new("auto", "Auto");
    public static WhisperDeviceOption Cpu { get; } = new("cpu", "CPU");
    private const string RestartNotice = "Graphics hardware changed. Restart SpanishReader to use GPU transcription.";

    private readonly string _path;
    private readonly Func<WhisperGpuDiscovery> _discoverDevices;

    public WhisperDeviceSettings(string appDataDirectory) : this(appDataDirectory, WhisperVulkanRuntime.DiscoverDevices) { }

    internal WhisperDeviceSettings(string appDataDirectory, Func<WhisperGpuDiscovery> discoverDevices)
    {
        _path = Path.Combine(Path.GetFullPath(appDataDirectory), "whisper-device.json");
        _discoverDevices = discoverDevices;
    }

    public (IReadOnlyList<WhisperDeviceOption> Options, WhisperDeviceOption Selected, string? Notice) ReadOptions()
    {
        var preference = ReadPreference();
        List<WhisperDeviceOption> options = [Auto, Cpu];
        var discovery = _discoverDevices();
        var devices = discovery.Devices;
        foreach (var group in devices.GroupBy(gpu => gpu.Id))
        {
            // If two adapters have the same reported identity, a manual override
            // cannot reliably tell them apart after the next launch.
            if (group.Count() != 1) continue;
            var device = group.First();
            string name = devices.Count(candidate => candidate.Name == device.Name) > 1
                ? $"{device.Name} (Vulkan device {device.Index})" : device.Name;
            options.Add(new("gpu:" + device.Id, name));
        }
        var selected = options.Find(option => option.Id == preference.Id);
        // An unavailable preference is display information. It must not become a choice.
        return (options, selected ?? preference with { IsAvailable = false },
            discovery.RequiresRestart ? RestartNotice : null);
    }

    internal WhisperDeviceSelection Resolve()
    {
        var preference = ReadPreference();
        if (preference.Id == Cpu.Id)
            return WhisperDeviceSelection.Cpu;

        var discovery = _discoverDevices();
        if (discovery.RequiresRestart)
        {
            return WhisperDeviceSelection.Cpu with
            {
                Notice = $"Transcribing on CPU. {RestartNotice}"
            };
        }

        var devices = discovery.Devices;
        if (preference.Id == Auto.Id)
        {
            var preferred = devices.FirstOrDefault(device => device.IsDedicated) ?? devices.FirstOrDefault();
            return preferred is null ? WhisperDeviceSelection.Cpu : new(preferred.Index, preferred.Name);
        }

        var matches = devices.Where(device => "gpu:" + device.Id == preference.Id).Take(2).ToArray();
        return matches.Length == 1
            ? new(matches[0].Index, matches[0].Name)
            : WhisperDeviceSelection.Cpu with
            {
                Notice = $"The selected GPU ({preference.Name}) is unavailable. Transcribing on CPU."
            };
    }

    private WhisperDeviceOption ReadPreference()
    {
        try
        {
            var stored = JsonSerializer.Deserialize(File.ReadAllText(_path), WhisperDeviceJsonContext.Default.WhisperDeviceOption);
            return stored switch
            {
                { Id: "cpu" } => Cpu,
                { Id: { Length: > 4 } id, Name: { Length: > 0 } } when id.StartsWith("gpu:", StringComparison.Ordinal)
                    => stored,
                _ => Auto,
            };
        }
        catch (IOException) { return Auto; }
        catch (UnauthorizedAccessException) { return Auto; }
        catch (JsonException) { return Auto; }
    }

    public void Save(WhisperDeviceOption option)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporaryPath = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(option, WhisperDeviceJsonContext.Default.WhisperDeviceOption));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            // The previous choice survives a failed write. A retry uses a separate temp file.
            try { File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

internal sealed record WhisperDeviceSelection(int? GpuIndex, string Name, string? Notice = null)
{
    public static WhisperDeviceSelection Cpu { get; } = new(null, "CPU");
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WhisperDeviceOption))]
internal partial class WhisperDeviceJsonContext : JsonSerializerContext;
