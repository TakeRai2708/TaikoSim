using System.Runtime.InteropServices;
using static TakeAudio.WasapiNative;

namespace TakeAudio.Probe;

internal sealed class LoopbackRecorder(int expectedClicks)
{
    private const uint Discontinuity = 1, TimestampError = 4;

    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly OnsetDetector detector = new(expectedClicks * 2 + 16);

    internal Task Ready => ready.Task;
    internal ReadOnlySpan<ulong> Onsets => detector.Onsets;
    internal int DiscontinuousPackets { get; private set; }
    internal int InvalidTimestamps { get; private set; }

    internal unsafe void Run(CancellationToken cancellation, string? expectedEndpoint)
    {
        try
        {
            RunCore(cancellation, expectedEndpoint);
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            throw;
        }
    }

    private unsafe void RunCore(CancellationToken cancellation, string? expectedEndpoint)
    {
        cancellation.ThrowIfCancellationRequested();
        using var packetEvent = new AutoResetEvent(false);
        WaitHandle[] events = [cancellation.WaitHandle, packetEvent];
        Check(CoInitializeEx(0, 0), "ループバック CoInitializeEx");
        nint enumerator = 0, device = 0, client = 0, format = 0, capture = 0;
        bool started = false;
        try
        {
            OpenDefaultRenderEndpoint(&enumerator, &device);
            ValidateEndpoint(expectedEndpoint, GetEndpointId(device));

            Guid iid = AudioClientId;
            Check(Table<Device>(device)->Activate(device, &iid, InProcServer, 0, &client), "ループバック Activate");
            AudioClient* audio = Table<AudioClient>(client);
            Check(audio->GetMixFormat(client, &format), "ループバック GetMixFormat");
            EndpointFormat pcm = ReadEndpointFormat(format);
            Check(audio->Initialize(client, 0, EventCallback | Loopback, 0, 0, format, null), "ループバック Initialize");
            Check(audio->SetEventHandle(client, packetEvent.SafeWaitHandle.DangerousGetHandle()), "ループバック SetEventHandle");
            iid = CaptureClientId;
            Check(audio->GetService(client, &iid, &capture), "GetService IAudioCaptureClient");
            Check(audio->Start(client), "ループバック Start");
            started = true;
            ready.SetResult();
            ReadPackets(capture, pcm, events, cancellation);
        }
        finally
        {
            if (started)
                Table<AudioClient>(client)->Stop(client);
            Release(capture);
            CoTaskMemFree(format);
            Release(client);
            Release(device);
            Release(enumerator);
            CoUninitialize();
        }
    }

    internal static void ValidateEndpoint(string? playbackEndpoint, string captureEndpoint)
    {
        if (string.IsNullOrWhiteSpace(playbackEndpoint)
            || !string.Equals(playbackEndpoint, captureEndpoint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"再生と録音が同じ機器か確認できません（再生: {playbackEndpoint ?? "ID不明"}、録音: {captureEndpoint}）。");
    }

    private unsafe void ReadPackets(nint capture, EndpointFormat pcm, WaitHandle[] events, CancellationToken cancellation)
    {
        CaptureClient* api = Table<CaptureClient>(capture);
        bool first = true;
        while (WaitHandle.WaitAny(events) != 0)
        {
            while (!cancellation.IsCancellationRequested)
            {
                uint next;
                Check(api->GetNextPacketSize(capture, &next), "GetNextPacketSize");
                if (next == 0)
                    break;

                uint frames, flags;
                ulong qpc;
                byte* data;
                Check(api->GetBuffer(capture, &data, &frames, &flags, null, &qpc), "ループバック GetBuffer");
                if (frames == 0)
                    break;
                try
                {
                    if ((flags & Discontinuity) != 0 && !first)
                        DiscontinuousPackets++;
                    first = false;
                    if ((flags & TimestampError) != 0 || qpc == 0)
                        InvalidTimestamps++;
                    else if ((flags & Silent) == 0)
                        detector.Add(new ReadOnlySpan<byte>(data, checked((int)frames * pcm.BlockAlign)), pcm, qpc);
                }
                finally
                {
                    Check(api->ReleaseBuffer(capture, frames), "ループバック ReleaseBuffer");
                }
            }
        }
    }
}

internal sealed class OnsetDetector(int capacity)
{
    private readonly ulong[] onsets = new ulong[capacity];
    private int count;

    internal ReadOnlySpan<ulong> Onsets => onsets.AsSpan(0, count);

    internal void Add(ReadOnlySpan<byte> packet, EndpointFormat format, ulong packetQpc)
    {
        var floats = MemoryMarshal.Cast<byte, float>(packet);
        var ints = MemoryMarshal.Cast<byte, short>(packet);
        int frames = packet.Length / format.BlockAlign;
        for (int i = 0; i < frames; i++)
        {
            float left = format.IsFloat ? floats[i * format.Channels] : ints[i * format.Channels] / 32768f;
            if (!(Math.Abs(left) >= 0.16f))
                continue;

            ulong timestamp = packetQpc + (ulong)i * 10_000_000 / (uint)format.Rate;
            if (count > 0 && timestamp < onsets[count - 1] + 800_000) // 1打につき80msの検出間隔
                continue;
            if (count == onsets.Length)
                throw new InvalidOperationException("想定より打音が多く、ループバックを比較できません。");
            onsets[count++] = timestamp;
        }
    }
}
