// テストでは画面を使わないので、画面の型だけ用意する（OnlineDuel.ReturnScene が使う）
namespace TakeTaikoSimulator.Scenes
{
    internal abstract class Scene { }
    internal sealed class OnlineScene : Scene { }
}
