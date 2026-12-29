namespace TakeAudio;

/// <summary>
/// どの OS の出口にも共通の部分（曲・打音の受付、曲の時計、準備完了と終了の知らせ）。
/// OS ごとの出口は、専用スレッドで動く RunCore だけを書く。
/// </summary>
public abstract class OutputEngine
{
    private readonly TaskCompletionSource<OutputInfo> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Exception?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private protected PcmMixer? mixer;
    private protected OutputClock? outputClock;
    private int started;
    private int shortQueue;
    private protected long liveDropouts, liveLate, liveFallbacks, liveClipped;
    private protected double liveMaxGapMs;
    private protected int liveQueueFrames;

    public Task<OutputInfo> Ready => ready.Task;

    // 終了時に完了する。通常停止なら null、出力障害なら例外を返す。
    public Task<Exception?> Completion => completion.Task;

    /// <summary>先に書いておく長さを短くしてほしいか（演奏中だけ true にする。対応していない出口では何も変わらない）。</summary>
    public bool ShortQueue
    {
        get => Volatile.Read(ref shortQueue) != 0;
        set => Volatile.Write(ref shortQueue, value ? 1 : 0);
    }

    /// <summary>鳴っている間の記録。どのスレッドから読んでもよい。</summary>
    public LiveStats ReadLive() => new(Interlocked.Read(ref liveDropouts), Interlocked.Read(ref liveLate),
        Volatile.Read(ref liveMaxGapMs), Volatile.Read(ref liveQueueFrames), Interlocked.Read(ref liveFallbacks), Interlocked.Read(ref liveClipped));

    // 計測値は Run が戻ってから読む。
    public RenderStats Stats { get; private protected set; }

    // true は要求を受理したことを示す。書き込みの成否を知る場合は、要求ごとに marker を渡す。
    public bool TryPlay(PcmClip clip, float gain = 1f, bool loop = false, PlaybackMarker? marker = null) =>
        Volatile.Read(ref mixer)?.TryPlay(clip, gain, loop, marker) ?? false;

    // Ready の後、同時に1本だけ曲を受け付ける。結果は source.ReadSubmission() で読む。
    // 前の曲が終わるか source.RequestStop() で外れた後なら、次の曲を登録できる（やりなおし・ポーズ後の再開）。
    public bool TryStartSong(PcmSongStream source) => Volatile.Read(ref mixer)?.TryStartSong(source) ?? false;

    // ゲーム側のミキサーをつなぐ。Ready の後に呼ぶ。null で外す。Ready 前なら false。
    public bool TrySetBus(IPcmSource? source)
    {
        if (Volatile.Read(ref mixer) is not { } pcm) return false;
        pcm.SetBus(source);
        return true;
    }

    // つないだ音源が例外を出して外れた回数。
    public long BusFailures => Volatile.Read(ref mixer)?.BusFailures ?? 0;

    // Ready の後に使える出力の時計。曲の位置は SongClock.Evaluate(source.ReadSubmission(), reading, now, 上限) で求める。
    public OutputClock? Clock => Volatile.Read(ref outputClock);

    // アプリが裏に回った・戻ったとき（携帯だけ）。出口を止めている間は、曲の時計も止まる。
    public virtual void Pause() { }
    public virtual void Resume() { }

    private protected void SetReady(OutputInfo info) => ready.TrySetResult(info);

    // 専用スレッドで1回だけ呼ぶ。出口の生成、使用、解放をすべてここで行う。
    private protected void RunOnce(CancellationToken cancellationToken, float outputGain, Action run)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("同じ出力インスタンスは再起動できません。");

        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!float.IsFinite(outputGain) || outputGain is < 0f or > 1f)
                throw new ArgumentOutOfRangeException(nameof(outputGain));
            run();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ready.TrySetCanceled(cancellationToken);
            throw;
        }
        catch (Exception error)
        {
            failure = error;
            ready.TrySetException(error);
            throw;
        }
        finally
        {
            completion.SetResult(failure);
        }
    }
}
