using System.Runtime.InteropServices;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.P2P;

namespace Epic.OnlineServices;

// 配布版（Native AOT）で、EOS から受け取るデータを読めるようにする。EOS の SDK と一緒にコンパイルする（EosSdk.csproj）
//   SDK は受け取ったデータを Marshal.PtrToStructure(場所, typeof(T)) で読む。この書き方だと、どの型を使うかを AOT のコンパイラが
//   見つけられず、読み方の情報が exe に入らない。使った瞬間に NotSupportedException で、ゲームごと落ちる（12/24 の 1.1.0。
//   公開ルームが1つでもあると、オンラインを開いただけで落ちた）。
//   ここで型を1つずつ書いておくと、情報が exe に入る。
//   ★ EOS の新しい機能を使って、ポインターで受け取るデータ（Copy〜 の結果・知らせの中の構造体）が増えたら、ここにも足す
public static class AotMarshalling
{
    // EOS を使い始める前に1回呼ぶ。足りなければ、ここで例外になる（EosLogin が受け止めて、オンラインだけ使えなくなる）
    public static void Keep()
    {
        Check<LobbyDetailsInfoInternal>();   // 公開ルームの持ち主（LobbyDetails.CopyInfo）
        Check<AttributeInternal>();          // 公開ルームの1行（LobbyDetails.CopyAttributeByKey）
        Check<AttributeDataInternal>();      // その中身
        Check<SocketIdInternal>();           // 接続の申し込み・切断の知らせ（P2P）
        Check<uint>();                       // LobbyDetailsInfo の中の、機種の一覧
    }

    static void Check<T>() where T : struct
    {
        nint buffer = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        try
        {
            Marshal.StructureToPtr(default(T), buffer, false);
            Marshal.PtrToStructure<T>(buffer);
            Marshal.PtrToStructure(buffer, typeof(T));   // SDK と同じ読み方
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
