using System.Runtime.InteropServices;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace SpanishReader.Core.Services;

internal sealed record WhisperGpu(int Index, string Id, string Name, bool IsDedicated);

internal sealed record WhisperGpuDiscovery(IReadOnlyList<WhisperGpu> Devices, bool RequiresRestart = false);

internal static unsafe class WhisperVulkanRuntime
{
    private static readonly object DiscoveryLock = new();
    private static readonly Guid DxgiFactory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static nint _adapterFactory;
    private static IReadOnlyList<WhisperGpu>? _registeredDevices;

    private static bool IsSupported => OperatingSystem.IsWindows() &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64;

    // The CPU path can also load the Vulkan build. Start tracking the adapter layout
    // before either path first uses Whisper so both paths share the same baseline.
    internal static void TrackAdapterChanges()
    {
        if (!IsSupported) return;

        lock (DiscoveryLock)
            EnsureAdapterFactory();
    }

    private static void EnsureAdapterFactory()
    {
        // Keep one DXGI factory for the lifetime of the Whisper runtime. IsCurrent
        // reports changes relative to the adapters present when this factory was made.
        if (_adapterFactory == 0 && CreateDXGIFactory1(in DxgiFactory1Id, out nint factory) == 0)
            _adapterFactory = factory;
    }

    public static IReadOnlyList<WhisperGpu> GetDevices() => DiscoverDevices().Devices;

    internal static WhisperGpuDiscovery DiscoverDevices()
    {
        if (!IsSupported)
            return new([]);

        lock (DiscoveryLock)
        {
            EnsureAdapterFactory();
            if (_adapterFactory == 0)
                return new([]);
            if (AdaptersChanged())
                return new([], RequiresRestart: true);

            // GGML caches physical device indices and uses them in later Vulkan calls.
            // Keep its original ordinal map, and check live availability on every use.
            // A changed topology can invalidate all those indices until Whisper reloads.
            var devices = _registeredDevices ?? ReadRegistry();
            if (AdaptersChanged())
                return new([], RequiresRestart: true);
            if (devices.Count != 0)
                _registeredDevices = devices;
            return new(devices);
        }
    }

    private static bool AdaptersChanged()
    {
        // IDXGIFactory1::IsCurrent is the 14th entry, including the inherited methods.
        var isCurrent = (delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)_adapterFactory)[13];
        return isCurrent(_adapterFactory) == 0;
    }

    private static IReadOnlyList<WhisperGpu> ReadRegistry()
    {
        try
        {
            // Whisper.net owns loading. Probe it independently of the availability check.
            _ = WhisperFactory.GetRuntimeInfo();
        }
        catch (Exception exception)
        {
            // Whisper.net 1.9.1 reports some loader failures as a plain Exception.
            System.Diagnostics.Debug.WriteLine(exception);
            return [];
        }
        if (RuntimeOptions.LoadedLibrary != RuntimeLibrary.Vulkan)
            return [];

        // Resolve exports from the same modules that supply the ordinals to Whisper.
        try
        {
            var count = (delegate* unmanaged[Cdecl]<nuint>)Export("ggml-whisper.dll", "ggml_backend_dev_count");
            var get = (delegate* unmanaged[Cdecl]<nuint, nint>)Export("ggml-whisper.dll", "ggml_backend_dev_get");
            var getType = (delegate* unmanaged[Cdecl]<nint, DeviceType>)Export("ggml-base-whisper.dll", "ggml_backend_dev_type");
            var getProperties = (delegate* unmanaged[Cdecl]<nint, DeviceProperties*, void>)
                Export("ggml-base-whisper.dll", "ggml_backend_dev_get_props");

            List<WhisperGpu> result = [];
            nuint total = count();
            for (nuint index = 0; index < total; index++)
            {
                nint device = get(index);
                var type = getType(device);
                if (type is not (DeviceType.Gpu or DeviceType.IntegratedGpu))
                    continue;

                DeviceProperties properties = default;
                getProperties(device, &properties);
                string name = Marshal.PtrToStringUTF8(properties.Description) ?? "Vulkan GPU";
                string? pciId = Marshal.PtrToStringUTF8(properties.PciId);
                // Some drivers omit PCI IDs. A name is only usable as a fallback identity
                // if the selection service finds exactly one device with that identity.
                string id = string.IsNullOrEmpty(pciId) ? name : $"{pciId}/{name}";
                result.Add(new(result.Count, id, name, type == DeviceType.Gpu));
            }
            return result;
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException
            or EntryPointNotFoundException or SEHException)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            return [];
        }
    }

    internal static nint Export(string library, string symbol)
    {
        nint module = GetModuleHandle(library);
        if (module == 0)
            throw new DllNotFoundException(library);
        return NativeLibrary.GetExport(module, symbol);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandle(string name);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);

    // Layouts follow the headers in the whisper.cpp revision pinned by Whisper.net 1.9.1.
    private enum DeviceType { Cpu, Gpu, IntegratedGpu }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceProperties
    {
        public nint Name, Description;
        public nuint FreeMemory, TotalMemory;
        public DeviceType Type;
        public nint PciId;
        public uint Capabilities; // Four one-byte C++ bools.
    }
}
