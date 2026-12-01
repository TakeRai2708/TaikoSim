// dan-check 用。判定の確認に必要な型だけを持ち、プレイヤーデータを保存しない。
namespace TakeTaikoSimulator.Charts
{
    // Charts/Chart.cs の CourseType（並びを必ず同じにする）
    public enum CourseType { Easy = 0, Normal = 1, Hard = 2, Oni = 3, Edit = 4, Tower = 5, Dan = 6 }

    public static class SongHistory
    {
        public static int ActiveProfile => 0;

        public static string KeyFor(string fullPath) => fullPath;

        public static void SaveDanRecord(string key, DanClearRecord record, int danIndex) { }
    }
}

namespace TakeTaikoSimulator.Configs
{
    public static class PlayerDataStore
    {
        public static void UpdateDan(int profile, int danIndex, bool gold, Charts.SongClearType combo) { }
    }
}
