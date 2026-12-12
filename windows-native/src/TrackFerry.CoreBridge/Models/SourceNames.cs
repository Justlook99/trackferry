namespace TrackFerry.CoreBridge.Models;

/// <summary>找歌去向和每一层结果的中文名，和网页 route.ts 一致。</summary>
public static class SourceNames
{
    public static string Of(string? source) => source switch
    {
        null or "" => "—",
        "library" => "曲库",
        "kuwo" => "酷我",
        "kugou" => "酷狗",
        "migu" => "咪咕",
        "netease" => "网易云",
        "xiaomi" => "小爱",
        "qq" => "QQ 音乐",
        _ when source.StartsWith("subsonic-", StringComparison.Ordinal) => "我的服务器",
        _ => source,
    };

    public static string State(string? state) => state switch
    {
        "hit" => "找到了",
        "miss" => "没找到",
        "skipped" => "跳过",
        "disabled" => "没开",
        "error" => "出错",
        "timeout" => "超时",
        null or "" => "",
        _ => state,
    };
}
