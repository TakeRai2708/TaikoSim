// 段位の置き場所（SharedDan）。テストでは置き場所をいつも自分で渡すので、使われたら失敗にする（bot-check も使う）
namespace TakeTaikoSimulator.Configs;

internal static class DataPaths
{
    public static string Data(params string[] parts) => throw new InvalidOperationException();
}
