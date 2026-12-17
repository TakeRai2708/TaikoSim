// テストでは画面と譜面の読み込みを使わないので、型だけ用意する（RoomMatch が使う）
namespace TakeTaikoSimulator.Scenes
{
    internal abstract class Scene { }
    internal sealed class OnlineScene : Scene { }
}

namespace TakeTaikoSimulator.Charts
{
    internal enum CourseType { Easy, Normal, Hard, Oni, Edit, Tower, Dan }
    internal static class Chart
    {
        public static string GetCourseName(CourseType type) => type switch
        {
            CourseType.Easy => "かんたん", CourseType.Normal => "ふつう", CourseType.Hard => "むずかしい",
            CourseType.Oni => "おに", CourseType.Edit => "おに（裏）", _ => "?",
        };
    }
}
