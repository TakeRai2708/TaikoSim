// テストでは画面と譜面の読み込みを使わないので、型だけ用意する（RoomMatch が使う）
namespace TakeTaikoSimulator.Scenes
{
    internal abstract class Scene { }
    internal sealed class OnlineScene : Scene { }
}

namespace TakeTaikoSimulator.Charts
{
    public enum CourseType { Easy, Normal, Hard, Oni, Edit, Tower, Dan }
    // DanPlay が記録を残すところ（オンラインでは使わない）
    internal static class SongHistory
    {
        public static int ActiveProfile => 1;
        public static string KeyFor(string path) => path;
        public static void SaveDanBest(string key, IEnumerable<(string Key, long Value, bool Less)> values) => throw new InvalidOperationException();
        public static void SaveDanRecord(string key, DanClearRecord record, int danIndex = -1) => throw new InvalidOperationException();
    }
    internal static class Chart
    {
        public static string GetCourseName(CourseType type) => type switch
        {
            CourseType.Easy => "かんたん", CourseType.Normal => "ふつう", CourseType.Hard => "むずかしい",
            CourseType.Oni => "おに", CourseType.Edit => "おに（裏）", _ => "?",
        };
    }
}

namespace TakeTaikoSimulator.Configs
{
    internal static class PlayerDataStore
    {
        public static void UpdateDan(int slot, int danIndex, bool gold, TakeTaikoSimulator.Charts.SongClearType combo) => throw new InvalidOperationException();
    }
}
