using ManagedBass;
using ManagedBass.Mix;
using ManagedBass.Wasapi;

namespace TakeAudio.Probe;

// 本体の AudioManager / Song / SoundEffect と同じ出力経路を合成音で測る。
internal sealed class BassOutput : IDisposable
{
    private const int UpdatePeriodMs = 5;
    private const int RequestedPeriodMs = 3;
    private const int VoiceCount = 32;

    private bool bassStarted, wasapiInitialized;
    private int mixer, sample, nextVoice, callbackErrors;
    private readonly int[] voices = new int[VoiceCount];
    private readonly WasapiProcedure callback;

    internal string? EndpointId { get; private set; }
    internal string Details { get; private set; } = "";
    internal int CallbackErrors => Volatile.Read(ref callbackErrors);

    internal BassOutput() => callback = FillBuffer;

    internal void Start(bool shared, int bufferMs)
    {
        int rate = 44100;
        int channels = 2;
        if (shared)
        {
            Check(Bass.Configure(Configuration.UpdateThreads, 0), "停止 UpdateThreads");
            Check(Bass.Configure(Configuration.UpdatePeriod, 0), "停止 UpdatePeriod");
            Check(Bass.Init(0, rate), "BASS デコード機器");
            bassStarted = true;
            const WasapiInitFlags flags = WasapiInitFlags.Shared | WasapiInitFlags.AutoFormat;
            bool lowLatency = BassWasapi.Init(-1, 0, 0, flags | WasapiInitFlags.EventDriven,
                0, RequestedPeriodMs / 1000f, callback, IntPtr.Zero);
            Errors? lowLatencyError = lowLatency ? null : Bass.LastError;
            Check(lowLatency || BassWasapi.Init(-1, 0, 0, flags, bufferMs / 1000f, 0, callback, IntPtr.Zero),
                "BASSWASAPI 共有初期化");
            wasapiInitialized = true;
            Check(BassWasapi.GetInfo(out WasapiInfo info), "BASSWASAPI GetInfo");
            Check(BassWasapi.GetDeviceInfo(BassWasapi.CurrentDevice, out var device), "BASSWASAPI GetDeviceInfo");
            EndpointId = device.ID;
            rate = info.Frequency;
            channels = info.Channels;
            Details = $"rate_hz={rate},channels={channels},callback_buffer_ms={info.BufferLength * 1000d / (rate * channels * sizeof(float)):F3},requested_low_latency_ms={RequestedPeriodMs},fallback={lowLatencyError}";
            mixer = RequireHandle(BassMix.CreateMixerStream(rate, channels,
                BassFlags.MixerNonStop | BassFlags.Float | BassFlags.Decode), "BASSWASAPI ミキサー");
        }
        else
        {
            // 測定中に出力先が切り替わらないよう、既定の実機を開く。
            Check(Bass.Configure(Configuration.IncludeDefaultDevice, 0), "IncludeDefaultDevice");
            Check(Bass.Configure(Configuration.UpdateThreads, 1), "UpdateThreads");
            Check(Bass.Configure(Configuration.UpdatePeriod, UpdatePeriodMs), "UpdatePeriod");
            Check(Bass.Configure(Configuration.DevicePeriod, RequestedPeriodMs), "DevicePeriod");
            if (bufferMs > 0)
                Check(Bass.Configure(Configuration.DeviceBufferLength, Math.Max(bufferMs, UpdatePeriodMs + 1)), "DeviceBufferLength");
            Check(Bass.Init(-1, rate, DeviceInitFlags.Latency), "BASS 既定出力");
            bassStarted = true;
            Check(Bass.GetInfo(out var info), "BASS GetInfo");
            Check(Bass.GetDeviceInfo(Bass.CurrentDevice, out var device), "BASS GetDeviceInfo");
            EndpointId = device.Driver;

            int deviceBuffer = Bass.GetConfig(Configuration.DeviceBufferLength);
            int playbackDefault = Bass.GetConfig(Configuration.PlaybackBufferLength);
            Check(Bass.Configure(Configuration.PlaybackBufferLength, Math.Max(deviceBuffer, UpdatePeriodMs * 2)), "ミキサーバッファ");
            mixer = RequireHandle(BassMix.CreateMixerStream(rate, channels, BassFlags.MixerNonStop | BassFlags.Float), "BASS ミキサー");
            Check(Bass.Configure(Configuration.PlaybackBufferLength, playbackDefault), "PlaybackBufferLength の復元");
            Details = $"rate_hz={rate},channels={channels},device_buffer_ms={deviceBuffer},requested_period_ms={RequestedPeriodMs},reported_device_latency_ms={info.Latency}";
        }

        byte[] backing = new ProbeSignal(rate, backing: true).ToWave();
        int song = RequireHandle(Bass.CreateStream(backing, 0, backing.Length, BassFlags.Decode | BassFlags.Float | BassFlags.Loop),
            "BASS ループ音源");
        Check(BassMix.MixerAddChannel(mixer, song, BassFlags.MixerChanNoRampin), "BASS ループ追加");

        byte[] click = new ProbeSignal(rate, backing: false).ToWave();
        if (shared)
        {
            for (int i = 0; i < voices.Length; i++)
            {
                int voice = RequireHandle(Bass.CreateStream(click, 0, click.Length, BassFlags.Decode | BassFlags.Float),
                    "BASSWASAPI 打音ストリーム");
                Check(BassMix.MixerAddChannel(mixer, voice, BassFlags.MixerChanPause | BassFlags.MixerChanNoRampin), "BASSWASAPI 打音追加");
                voices[i] = voice;
            }
            Check(BassWasapi.Start(), "BASSWASAPI 再生開始");
        }
        else
        {
            sample = RequireHandle(Bass.SampleLoad(click, 0, click.Length, VoiceCount, BassFlags.SampleOverrideLongestPlaying),
                "BASS 打音サンプル");
            Check(Bass.ChannelPlay(mixer), "BASS 再生開始");
        }
        Details += $",bass_version={Bass.Version}";
    }

    internal bool TryClick()
    {
        if (!wasapiInitialized)
        {
            int channel = Bass.SampleGetChannel(sample, false);
            return channel != 0 && Bass.ChannelPlay(channel);
        }

        int voice = voices[nextVoice];
        nextVoice = (nextVoice + 1) % voices.Length;
        return BassMix.ChannelAddFlag(voice, BassFlags.MixerChanPause)
            && BassMix.ChannelSetPosition(voice, 0)
            && BassMix.ChannelRemoveFlag(voice, BassFlags.MixerChanPause);
    }

    private int FillBuffer(IntPtr buffer, int length, IntPtr user)
    {
        int count = Bass.ChannelGetData(mixer, buffer, length);
        if (count < 0)
        {
            Interlocked.Increment(ref callbackErrors);
            return 0;
        }
        return count;
    }

    public void Dispose()
    {
        if (wasapiInitialized)
        {
            BassWasapi.Free();
            wasapiInitialized = false;
        }
        if (bassStarted)
        {
            Bass.Free();
            bassStarted = false;
        }
    }

    private static void Check(bool success, string stage)
    {
        if (!success)
            throw new InvalidOperationException($"{stage} が失敗しました（{Bass.LastError}）。");
    }

    private static int RequireHandle(int handle, string stage)
    {
        Check(handle != 0, stage);
        return handle;
    }
}
