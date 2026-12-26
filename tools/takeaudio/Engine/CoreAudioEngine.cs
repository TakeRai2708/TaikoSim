using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TakeAudio;

/// <summary>
/// Mac・iPhone・iPad の出口。Core Audio の出力ユニットへ、OS の音声スレッドから直接書く（先にためない）。
/// 曲の時計は、OS が渡す「このブロックの先頭が鳴る時刻」から作る。
/// iPhone・iPad では、先に AVAudioSession（再生・短い区切り）をアプリの側で用意しておく。
/// </summary>
public sealed unsafe class CoreAudioEngine : CallbackEngine
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const int MaxFrames = 4096;

    [StructLayout(LayoutKind.Sequential)]
    private struct ComponentDescription { public uint Type, SubType, Manufacturer, Flags, FlagsMask; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamFormat
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RenderCallback { public delegate* unmanaged<void*, uint*, TimeStamp*, uint, uint, BufferList*, int> Function; public nint Context; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeStamp { public double SampleTime; public ulong HostTime; public double RateScalar; public ulong WordClockTime; public fixed byte Smpte[24]; public uint Flags, Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferList { public uint Count, Padding; public uint Channels, ByteSize; public float* Data; }   // 1つ目の入れ物は8バイト目から

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyAddress { public uint Selector, Scope, Element; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timebase { public uint Numerator, Denominator; }

    [DllImport(AudioToolbox)] private static extern nint AudioComponentFindNext(nint after, ComponentDescription* description);
    [DllImport(AudioToolbox)] private static extern int AudioComponentInstanceNew(nint component, nint* unit);
    [DllImport(AudioToolbox)] private static extern int AudioComponentInstanceDispose(nint unit);
    [DllImport(AudioToolbox)] private static extern int AudioUnitInitialize(nint unit);
    [DllImport(AudioToolbox)] private static extern int AudioUnitUninitialize(nint unit);
    [DllImport(AudioToolbox)] private static extern int AudioUnitSetProperty(nint unit, uint id, uint scope, uint element, void* data, uint size);
    [DllImport(AudioToolbox)] private static extern int AudioUnitGetProperty(nint unit, uint id, uint scope, uint element, void* data, uint* size);
    [DllImport(AudioToolbox)] private static extern int AudioOutputUnitStart(nint unit);
    [DllImport(AudioToolbox)] private static extern int AudioOutputUnitStop(nint unit);
    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyDataSize(uint id, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size);
    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyData(uint id, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size, void* data);
    [DllImport(CoreAudio)] private static extern int AudioObjectSetPropertyData(uint id, PropertyAddress* address, uint qualifierSize, void* qualifier, uint size, void* data);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int mach_timebase_info(Timebase* info);

    private static uint Code(string four) => (uint)(four[0] << 24 | four[1] << 16 | four[2] << 8 | four[3]);

    private Timebase timebase;
    private double deviceLatencyTicks;        // 出口に渡したあと、機器の中で遅れる分（100ns）
    private int paused;
    private Func<double>? prepareSession;

    private readonly object unitLock = new();
    private nint unit;

    /// <param name="frames">1回に書く長さ（フレーム）。Mac だけ。機器が受け取れる範囲に収める。</param>
    /// <param name="deviceLatencyMs">iPhone・iPad だけ：AVAudioSession を用意して、その outputLatency(ms) を返す。Mac は機器に聞く。</param>
    public void Run(CancellationToken cancellationToken, int frames = 128, Func<double>? deviceLatencyMs = null, float outputGain = 1f) =>
        RunOnce(cancellationToken, outputGain, () =>
        {
            if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
                throw new PlatformNotSupportedException("Mac・iPhone・iPad だけの出口です。");
            RunCore(cancellationToken, frames, deviceLatencyMs, outputGain);
        });

    private void RunCore(CancellationToken cancellation, int frames, Func<double>? deviceLatencyMs, float outputGain)
    {
        bool mac = OperatingSystem.IsMacOS();
        GCHandle self = GCHandle.Alloc(this);
        nint created = 0;
        bool initialized = false;
        try
        {
            fixed (Timebase* info = &timebase) mach_timebase_info(info);
            prepareSession = mac ? null : deviceLatencyMs;
            double sessionLatency = prepareSession?.Invoke() ?? 0;
            // Mac は「いつもの出力先」（変えられたら自動でついていく）、iPhone・iPad は RemoteIO
            var description = new ComponentDescription { Type = Code("auou"), SubType = Code(mac ? "def " : "rioc"), Manufacturer = Code("appl") };
            nint component = AudioComponentFindNext(0, &description);
            if (component == 0) throw new InvalidOperationException("Core Audio の出力が見つかりません。");
            Check(AudioComponentInstanceNew(component, &created), "AudioComponentInstanceNew");

            uint device = 0;
            if (mac)
            {
                uint deviceSize = sizeof(uint);
                Check(AudioUnitGetProperty(created, 2000, 0, 0, &device, &deviceSize), "出力先の機器");   // kAudioOutputUnitProperty_CurrentDevice
                SetBlock(device, frames);
            }

            // 機器のサンプルレートに合わせる（OS の変換を通さない）
            StreamFormat hardware;
            uint size = (uint)sizeof(StreamFormat);
            Check(AudioUnitGetProperty(created, 8, 2, 0, &hardware, &size), "機器の形式");   // kAudioUnitProperty_StreamFormat・出口の側
            int rate = Rate = hardware.SampleRate is >= 8000 and <= 384000 ? (int)Math.Round(hardware.SampleRate) : 48000;
            var format = new StreamFormat
            {
                SampleRate = rate, FormatId = Code("lpcm"), FormatFlags = 1 | 8,   // float・すき間なし
                BytesPerPacket = 8, FramesPerPacket = 1, BytesPerFrame = 8, ChannelsPerFrame = 2, BitsPerChannel = 32,
            };
            Check(AudioUnitSetProperty(created, 8, 1, 0, &format, (uint)sizeof(StreamFormat)), "書く形式");
            uint max = MaxFrames;
            Check(AudioUnitSetProperty(created, 14, 0, 0, &max, sizeof(uint)), "1回の最大の長さ");   // MaximumFramesPerSlice

            Prepare(outputGain, MaxFrames);
            deviceLatencyTicks = (mac ? DeviceLatencyFrames(device) * 1000.0 / rate : Math.Clamp(sessionLatency, 0, 1000)) * 10000;

            var callback = new RenderCallback { Function = &OnRender, Context = GCHandle.ToIntPtr(self) };
            Check(AudioUnitSetProperty(created, 23, 1, 0, &callback, (uint)sizeof(RenderCallback)), "書き込みの登録");   // SetRenderCallback
            Check(AudioUnitInitialize(created), "AudioUnitInitialize");
            initialized = true;
            cancellation.ThrowIfCancellationRequested();
            lock (unitLock)
            {
                Check(AudioOutputUnitStart(created), "AudioOutputUnitStart");
                unit = created;
            }

            // 数回呼ばれて、実際の長さと遅れが分かってから準備完了にする
            WaitFirstBlocks(cancellation);
            Publish(mac ? device.ToString() : "RemoteIO", "Core Audio", () => Volatile.Read(ref deviceLatencyTicks) / 10000);

            // 音は OS のスレッドが書く。ここでは、止まっていないかを見張る
            long seen = 0, seenAt = Stopwatch.GetTimestamp();
            while (!cancellation.WaitHandle.WaitOne(200))
            {
                ThrowIfFailed();
                long now = BlockCount;
                // 出力先が変わったら（イヤホンを挿したなど）、短い区切りと、機器の遅れを合わせ直す
                uint current = 0, currentSize = sizeof(uint);
                if (mac && AudioUnitGetProperty(created, 2000, 0, 0, &current, &currentSize) == 0 && current != 0 && current != device)
                {
                    device = current;
                    SetBlock(device, frames);
                    Volatile.Write(ref deviceLatencyTicks, DeviceLatencyFrames(device) * 1e7 / rate);
                }
                if (now != seen || Volatile.Read(ref paused) != 0) { seen = now; seenAt = Stopwatch.GetTimestamp(); }
                else if (Stopwatch.GetElapsedTime(seenAt).TotalSeconds > 3)
                {
                    // 出力先を抜いた・電話がかかったなどで止まったら、始め直してみる
                    if (prepareSession != null) Volatile.Write(ref deviceLatencyTicks, Math.Clamp(prepareSession(), 0, 1000) * 10000);
                    lock (unitLock) { if (paused == 0) { AudioOutputUnitStop(created); AudioOutputUnitStart(created); } }
                    seenAt = Stopwatch.GetTimestamp();
                }
            }
        }
        finally
        {
            StopAccepting();
            lock (unitLock)
            {
                unit = 0;
                if (created != 0) AudioOutputUnitStop(created);   // 戻ったあとは、もう呼ばれない
            }
            if (initialized) AudioUnitUninitialize(created);
            if (created != 0) AudioComponentInstanceDispose(created);
            Finish();
            self.Free();
        }
    }

    public override void Pause()
    {
        lock (unitLock) { Volatile.Write(ref paused, 1); if (unit != 0) AudioOutputUnitStop(unit); }
    }

    public override void Resume()
    {
        // iPhone・iPad は、止められている間に音を使う権利を取り上げられていることがある
        if (prepareSession != null) Volatile.Write(ref deviceLatencyTicks, Math.Clamp(prepareSession(), 0, 1000) * 10000);
        lock (unitLock) { if (unit != 0) AudioOutputUnitStart(unit); Volatile.Write(ref paused, 0); }
    }

    // OS の音声スレッドから呼ばれる。待たない・割り当てない・例外を外に出さない
    [UnmanagedCallersOnly]
    private static int OnRender(void* context, uint* flags, TimeStamp* time, uint bus, uint frames, BufferList* data)
    {
        Span<float> output = data->Count > 0 && data->Data != null ? new Span<float>(data->Data, (int)Math.Min(frames * 2, data->ByteSize / sizeof(float))) : default;
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is CoreAudioEngine engine) engine.Render(output, time);
            else output.Clear();
        }
        catch (Exception error)
        {
            output.Clear();
            if (GCHandle.FromIntPtr((nint)context).Target is CoreAudioEngine engine) engine.Fail(error);
        }
        return 0;
    }

    private void Render(Span<float> stereo, TimeStamp* time)
    {
        // このブロックの先頭が聞こえる時刻から、「今、聞こえている所」を出す
        ulong now = SongClock.NowQpc100ns();
        double ahead = Volatile.Read(ref deviceLatencyTicks);
        if ((time->Flags & 2) != 0)   // 時刻が入っている
            ahead += Math.Max(0, time->HostTime * (double)timebase.Numerator / timebase.Denominator / 100 - now);
        RenderBlock(stereo, SubmittedFrames - ahead * Rate / 1e7, now);
    }

    // ===== Mac の機器 =====

    private static void SetBlock(uint device, int frames)
    {
        var address = new PropertyAddress { Selector = Code("fsz#"), Scope = Code("glob") };   // 使える長さの範囲
        double* range = stackalloc double[2];
        uint size = 2 * sizeof(double);
        if (AudioObjectGetPropertyData(device, &address, 0, null, &size, range) != 0) return;
        uint wanted = (uint)Math.Clamp(frames, range[0], Math.Max(range[0], range[1]));
        address.Selector = Code("fsiz");
        AudioObjectSetPropertyData(device, &address, 0, null, sizeof(uint), &wanted);   // 断られたら、機器の今の長さのまま
    }

    private static uint DeviceLatencyFrames(uint device)
    {
        uint total = ReadUInt(device, "ltnc", "outp");
        // 1本目の出力の流れが持つ遅れも足す
        var address = new PropertyAddress { Selector = Code("stm#"), Scope = Code("outp") };
        uint size;
        if (AudioObjectGetPropertyDataSize(device, &address, 0, null, &size) == 0 && size is >= sizeof(uint) and <= 256)
        {
            uint* streams = stackalloc uint[(int)(size / sizeof(uint))];
            if (AudioObjectGetPropertyData(device, &address, 0, null, &size, streams) == 0) total += ReadUInt(streams[0], "ltnc", "glob");
        }
        return total;
    }

    private static uint ReadUInt(uint id, string selector, string scope)
    {
        var address = new PropertyAddress { Selector = Code(selector), Scope = Code(scope) };
        uint value = 0, size = sizeof(uint);
        return AudioObjectGetPropertyData(id, &address, 0, null, &size, &value) == 0 ? value : 0;
    }

    private static void Check(int result, string what)
    {
        if (result != 0) throw new InvalidOperationException($"{what} に失敗しました（{result}）。");
    }
}
