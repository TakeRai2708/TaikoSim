// 同じ場面を raylib と SDL3 の両方で描くための、いちばん小さい入口
enum Blend { Alpha, Add, Multiply }
enum Fx { None, Sdf, Shape, Heat }
readonly record struct Box(float X, float Y, float W, float H);
readonly record struct Rgba(byte R, byte G, byte B, byte A = 255);
enum Pace { Uncapped, Cap60, Cap120, VSync }

interface ICanvas : IDisposable
{
    string Name { get; }
    int Texture(byte[] rgba, int w, int h);
    void Begin();                                  // キャンバスに描き始める（SDL3 は、ここで画面の順番を待つ）
    void Quad(int texture, Box src, Box dst, Rgba color);   // src は画素、dst は 1920×1080 の座標
    void Mode(Blend blend, Fx fx, ReadOnlySpan<float> uniforms);
    void End(bool present);
    byte[] Read();                                 // キャンバスの中身（上から下、RGBA）。GPU が描き終わるのを待つ
    int PollKeys(List<double> pressedAt);          // 押されたキーの数。SDL3 は押した時刻（Stopwatch の秒）も返す
    int Draws { get; }
}
