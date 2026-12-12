using TrackFerry.CoreBridge.Native;

namespace TrackFerry.CoreBridge.Models;

/// <summary>找歌去向和每一层结果的中文名，和网页 route.ts 一致。</summary>
public static class SourceNames
{
    public static string Of(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "—";
        return ClientPolicy.SourceName(source, ClientPolicy.IsOrigin(source) ? source : null, null);
    }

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
