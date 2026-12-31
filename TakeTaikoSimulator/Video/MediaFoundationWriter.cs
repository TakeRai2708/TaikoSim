using System.Runtime.InteropServices;

namespace TakeTaikoSimulator.Video;

// Windows に最初から入っている Media Foundation で、mp4（H.264＋AAC）を作る（12/31）
//   Native AOT では COM のふつうの書き方（ComImport）が使えないので、関数の番号で直接呼ぶ（Updates/ShellShortcut.cs と同じ）
internal sealed unsafe class MediaFoundationWriter : IVideoWriter
{
    private const int AudioBytesPerSecond = VideoOptions.AudioKbps * 1000 / 8;
    private readonly VideoOptions options;
    private const long Second = 10_000_000;

    // 関数の番号（mfobjects.h・mfreadwrite.h の並び）
    private const int SetUint32 = 21, SetUint64 = 22, SetGuid = 24;
    private const int SetSampleTime = 36, SetSampleDuration = 38, AddBuffer = 42;
    private const int Lock = 3, Unlock = 4, SetCurrentLength = 6;
    private const int AddStream = 3, SetInputMediaType = 4, BeginWriting = 5, WriteSample = 6, FinalizeWriting = 11;

    private nint writer;
    private uint videoStream, audioStream;
    private readonly bool started;
    public bool Hardware { get; }

    public MediaFoundationWriter(string path, bool hardware, VideoOptions options)
    {
        this.options = options;
        Hardware = hardware;
        Check(MFStartup(0x00020070, 0), "MFStartup");
        started = true;
        nint attributes = 0, videoOut = 0, videoIn = 0, audioOut = 0, audioIn = 0;
        try
        {
            Check(MFCreateAttributes(&attributes, 2), "MFCreateAttributes");
            Set(attributes, "a634a91c-822b-41b9-a494-4de4643612b0", hardware ? 1u : 0u);   // MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS
            fixed (char* name = path)
            fixed (nint* to = &writer) Check(MFCreateSinkWriterFromURL(name, 0, attributes, to), "MFCreateSinkWriterFromURL");

            videoOut = VideoType("34363248-0000-0010-8000-00AA00389B71");                  // H264
            Set(videoOut, "20332624-fb0d-4d9e-bd0d-cbf6786c102e", (uint)options.Mbps * 1_000_000);           // MF_MT_AVG_BITRATE
            Set(videoOut, "ad76a80b-2d5c-4e0b-b375-64e520137036", 100);                    // MF_MT_MPEG2_PROFILE = High
            fixed (uint* to = &videoStream) Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Method(writer, AddStream))(writer, videoOut, to), "AddStream（映像）");
            videoIn = VideoType("3231564E-0000-0010-8000-00AA00389B71");                   // NV12
            Set(videoIn, "644b4e48-1e02-4516-b0eb-c01ca9d49ac6", (uint)options.Width);                   // MF_MT_DEFAULT_STRIDE
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(writer, SetInputMediaType))(writer, videoStream, videoIn, 0), "SetInputMediaType（映像）");

            audioOut = AudioType("00001610-0000-0010-8000-00AA00389B71", AudioBytesPerSecond);   // AAC
            fixed (uint* to = &audioStream) Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Method(writer, AddStream))(writer, audioOut, to), "AddStream（音）");
            audioIn = AudioType("00000001-0000-0010-8000-00AA00389B71", VideoAudio.Rate * 4);    // PCM
            Set(audioIn, "322de230-9eeb-43bd-ab7a-ff412251541d", 4);                       // MF_MT_AUDIO_BLOCK_ALIGNMENT
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(writer, SetInputMediaType))(writer, audioStream, audioIn, 0), "SetInputMediaType（音）");

            Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(writer, BeginWriting))(writer), "BeginWriting");
        }
        catch { Dispose(); throw; }
        finally { foreach (nint item in new[] { attributes, videoOut, videoIn, audioOut, audioIn }) Release(item); }
    }

    private nint VideoType(string format)
    {
        nint type = NewType("73646976-0000-0010-8000-00AA00389B71", format);
        Set64(type, "1652c33d-d6b2-4012-b834-72030849a37d", (uint)options.Width, (uint)options.Height);       // MF_MT_FRAME_SIZE
        Set64(type, "c459a2e8-3d2c-4e44-b132-fee5156c7bb0", (uint)options.Fps, 1);   // MF_MT_FRAME_RATE
        Set64(type, "c6376a1e-8d0a-4027-be45-6d9a0ad39bb6", 1, 1);                // MF_MT_PIXEL_ASPECT_RATIO
        Set(type, "e2724bb8-e676-4806-b4b2-a8d6efb44ccd", 2);                     // MF_MT_INTERLACE_MODE = Progressive
        Set(type, "3e23d450-2c75-4d25-a00e-b91670d12327", 1);                     // MF_MT_YUV_MATRIX = BT709
        Set(type, "dbfbe4d7-0740-4ee0-8192-850ab0e21935", 2);                     // MF_MT_VIDEO_PRIMARIES = BT709
        Set(type, "5fb0fce9-be5c-4935-a811-ec838f8eed93", 5);                     // MF_MT_TRANSFER_FUNCTION = 709
        Set(type, "c21b8ee5-b956-4071-8daf-325edf5cab11", 2);                     // MF_MT_VIDEO_NOMINAL_RANGE = 16〜235
        return type;
    }

    private static nint AudioType(string format, uint bytesPerSecond)
    {
        nint type = NewType("73647561-0000-0010-8000-00AA00389B71", format);
        Set(type, "37e48bf5-645e-4c5b-89de-ada9e29b696a", VideoAudio.Channels);   // MF_MT_AUDIO_NUM_CHANNELS
        Set(type, "5faeeae7-0290-4c31-9e8a-c534f68d9dba", VideoAudio.Rate);       // MF_MT_AUDIO_SAMPLES_PER_SECOND
        Set(type, "f2deb57f-40fa-4764-aa33-ed4f2d1ff669", 16);                    // MF_MT_AUDIO_BITS_PER_SAMPLE
        Set(type, "1aab75c8-cfef-451c-ab95-ac034b8e1731", bytesPerSecond);        // MF_MT_AUDIO_AVG_BYTES_PER_SECOND
        return type;
    }

    private static nint NewType(string major, string sub)
    {
        nint type = 0;
        Check(MFCreateMediaType(&type), "MFCreateMediaType");
        SetId(type, "48eba18e-f8c9-4687-bf11-0a74c9f96a8f", major);
        SetId(type, "f7e34c9a-42e8-4714-b74b-cb29d72c35e5", sub);
        return type;
    }

    public void Video(byte[] nv12, long frame)
    {
        long start = frame * Second / options.Fps, end = (frame + 1) * Second / options.Fps;
        fixed (byte* data = nv12) Write(videoStream, data, nv12.Length, start, end - start);
    }

    public void Audio(short[] samples, long firstFrame)
    {
        if (samples.Length == 0) return;
        long start = firstFrame * Second / VideoAudio.Rate, end = (firstFrame + samples.Length / VideoAudio.Channels) * Second / VideoAudio.Rate;
        fixed (short* data = samples) Write(audioStream, (byte*)data, samples.Length * sizeof(short), start, end - start);
    }

    private void Write(uint stream, byte* data, int length, long time, long duration)
    {
        nint buffer = 0, sample = 0;
        try
        {
            Check(MFCreateMemoryBuffer((uint)length, &buffer), "MFCreateMemoryBuffer");
            byte* to;
            Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Method(buffer, Lock))(buffer, &to, null, null), "Lock");
            Buffer.MemoryCopy(data, to, length, length);
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, Unlock))(buffer), "Unlock");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Method(buffer, SetCurrentLength))(buffer, (uint)length), "SetCurrentLength");
            Check(MFCreateSample(&sample), "MFCreateSample");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(sample, AddBuffer))(sample, buffer), "AddBuffer");
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Method(sample, SetSampleTime))(sample, time), "SetSampleTime");
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Method(sample, SetSampleDuration))(sample, duration), "SetSampleDuration");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Method(writer, WriteSample))(writer, stream, sample), "WriteSample");
        }
        finally { Release(sample); Release(buffer); }
    }

    public void Finish() => Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(writer, FinalizeWriting))(writer), "Finalize");

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Release(writer);
        writer = 0;
        if (started) MFShutdown();
    }
    private bool closed;

    // ===== COM の呼び出し =====

    private static void* Method(nint item, int number) => (void*)(*(nint**)item)[number];

    private static void Set(nint item, string key, uint value)
    {
        Guid id = new(key);
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Method(item, SetUint32))(item, &id, value), key);
    }

    private static void Set64(nint item, string key, uint high, uint low)
    {
        Guid id = new(key);
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Method(item, SetUint64))(item, &id, (ulong)high << 32 | low), key);
    }

    private static void SetId(nint item, string key, string value)
    {
        Guid id = new(key), to = new(value);
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(item, SetGuid))(item, &id, &to), key);
    }

    private static void Release(nint item)
    {
        if (item != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
    }

    private static void Check(int result, string what)
    {
        if (result < 0) throw new VideoException($"{what}：0x{result:X8}");
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(nint* attributes, uint size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(nint* type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(nint* sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint length, nint* buffer);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSinkWriterFromURL(char* url, nint stream, nint attributes, nint* writer);
}

internal sealed class VideoException(string message, Exception? inner = null) : Exception(message, inner);
