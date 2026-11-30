using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TakeAudio;

// COMはIUnknownのvtableを直接呼ぶ。RCWや実行時のCOMマーシャリングは使わない。
internal static unsafe partial class WasapiNative
{
    internal static readonly Guid EnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    internal static readonly Guid EnumeratorId = new("a95664d2-9614-4f35-a746-de8db63617e6");
    internal static readonly Guid AudioClientId = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    internal static readonly Guid AudioClient3Id = new("7ed4ee07-8e67-4cd4-8c1a-2b7a5987ad42");
    internal static readonly Guid RenderClientId = new("f294acfc-3146-4483-a7bf-addca7c260e2");
    internal static readonly Guid CaptureClientId = new("c8adbd64-e71e-48a0-a4de-185c395cd317");
    internal static readonly Guid AudioClockId = new("cd63314f-3fba-4a1b-812c-ef96358728e7");

    internal const uint InProcServer = 1;
    internal const uint Loopback = 0x00020000;
    internal const uint EventCallback = 0x00040000;
    internal const uint Silent = 2;

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint reserved, uint flags);

    [LibraryImport("ole32.dll")]
    internal static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    internal static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);

    [LibraryImport("ole32.dll")]
    internal static partial void CoTaskMemFree(nint memory);

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint AvSetMmThreadCharacteristics(string taskName, uint* taskIndex);

    [LibraryImport("avrt.dll")]
    internal static partial int AvRevertMmThreadCharacteristics(nint task);

    internal static T* Table<T>(nint instance) where T : unmanaged => *(T**)instance;

    internal static void Release(nint instance)
    {
        if (instance != 0)
            Table<Unknown>(instance)->Release(instance);
    }

    internal static void Check(int result, string stage)
    {
        if (result < 0)
            throw new COMException($"{stage} が失敗しました (0x{result:X8})。", result);
    }

    internal static void OpenDefaultRenderEndpoint(nint* enumerator, nint* device)
    {
        Guid clsid = EnumeratorClass;
        Guid iid = EnumeratorId;
        Check(CoCreateInstance(&clsid, 0, InProcServer, &iid, enumerator), "MMDeviceEnumerator");
        // eRender / eMultimedia
        Check(Table<DeviceEnumerator>(*enumerator)->GetDefaultAudioEndpoint(*enumerator, 0, 1, device),
            "GetDefaultAudioEndpoint");
    }

    internal static string GetEndpointId(nint device)
    {
        nint id = 0;
        try
        {
            Check(Table<Device>(device)->GetId(device, &id), "IMMDevice.GetId");
            return new string((char*)id);
        }
        finally
        {
            CoTaskMemFree(id);
        }
    }

    internal static EndpointFormat ReadEndpointFormat(nint format)
    {
        var header = new ReadOnlySpan<byte>((void*)format, 18);
        int extra = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]);
        return EndpointFormat.Read(new ReadOnlySpan<byte>((void*)format, 18 + extra));
    }

    internal static uint SelectPeriod(int rate, uint fundamental, uint min, uint max)
    {
        if (fundamental == 0 || min == 0)
            throw new InvalidOperationException("WASAPI が有効な周期範囲を返しませんでした。");

        long minSteps = (min + (long)fundamental - 1) / fundamental;
        long maxSteps = max / fundamental;
        if (minSteps > maxSteps)
            throw new InvalidOperationException("WASAPI の範囲内に選べる周期がありません。");

        long step = 1000L * fundamental;
        long requestedSteps = (rate * 3L + step - 1) / step;
        return (uint)(Math.Clamp(requestedSteps, minSteps, maxSteps) * fundamental);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Unknown
    {
        internal delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> QueryInterface;
        private nint addRef;
        internal delegate* unmanaged[Stdcall]<nint, uint> Release;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceEnumerator
    {
        private Unknown unknown;
        private nint enumAudioEndpoints;
        internal delegate* unmanaged[Stdcall]<nint, int, int, nint*, int> GetDefaultAudioEndpoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Device
    {
        private Unknown unknown;
        internal delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int> Activate;
        private nint openPropertyStore;
        internal delegate* unmanaged[Stdcall]<nint, nint*, int> GetId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioClient
    {
        private Unknown unknown;
        internal delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, Guid*, int> Initialize;
        internal delegate* unmanaged[Stdcall]<nint, uint*, int> GetBufferSize;
        internal delegate* unmanaged[Stdcall]<nint, long*, int> GetStreamLatency;
        internal delegate* unmanaged[Stdcall]<nint, uint*, int> GetCurrentPadding;
        private nint isFormatSupported;
        internal delegate* unmanaged[Stdcall]<nint, nint*, int> GetMixFormat;
        internal delegate* unmanaged[Stdcall]<nint, long*, long*, int> GetDevicePeriod;
        internal delegate* unmanaged[Stdcall]<nint, int> Start;
        internal delegate* unmanaged[Stdcall]<nint, int> Stop;
        private nint reset;
        internal delegate* unmanaged[Stdcall]<nint, nint, int> SetEventHandle;
        internal delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> GetService;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioClient3
    {
        private AudioClient audioClient;
        private nint isOffloadCapable, setClientProperties, getBufferSizeLimits;
        internal delegate* unmanaged[Stdcall]<nint, nint, uint*, uint*, uint*, uint*, int> GetSharedModeEnginePeriod;
        internal delegate* unmanaged[Stdcall]<nint, nint*, uint*, int> GetCurrentSharedModeEnginePeriod;
        internal delegate* unmanaged[Stdcall]<nint, uint, uint, nint, Guid*, int> InitializeSharedAudioStream;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RenderClient
    {
        private Unknown unknown;
        internal delegate* unmanaged[Stdcall]<nint, uint, byte**, int> GetBuffer;
        internal delegate* unmanaged[Stdcall]<nint, uint, uint, int> ReleaseBuffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CaptureClient
    {
        private Unknown unknown;
        internal delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int> GetBuffer;
        internal delegate* unmanaged[Stdcall]<nint, uint, int> ReleaseBuffer;
        internal delegate* unmanaged[Stdcall]<nint, uint*, int> GetNextPacketSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioClock
    {
        private Unknown unknown;
        internal delegate* unmanaged[Stdcall]<nint, ulong*, int> GetFrequency;
        internal delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int> GetPosition;
    }
}
