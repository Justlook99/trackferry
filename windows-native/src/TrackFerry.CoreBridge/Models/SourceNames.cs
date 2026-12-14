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
        "restricted" => "需要会员",
        "open" => "暂时停用",
        "asking" => "正在查找",
        "arrived" => "已命中",
        "done" => "已完成",
        _ => "等待结果",
    };

    public static string Outcome(string? outcome, bool done) => outcome switch
    {
        "running" => "正在接管",
        "confirmed" => "已确认播放",
        "fetched" => "音箱已取流，待确认播放",
        "dispatched" => "已下发，待确认",
        "failed" => "播放失败",
        "cancelled" => "已被新指令取代",
        _ => done ? "已完成" : "进行中",
    };
}
