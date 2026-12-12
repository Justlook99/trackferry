using System.Text.Json.Serialization;

namespace TrackFerry.CoreBridge.Audio;

/// <summary>
/// 均衡器预设（频点、增益、声场、低音与安卓 EqPresets.kt 一致）。
/// </summary>
public sealed record EqPreset(
    string Id,
    string Name,
    float[] GainsDb,
    float StereoWidth = 0f,
    float BassBoost = 0f
);

public static class EqPresets
{
    public const int BandCount = 10;
    public const float MinGainDb = -12f;
    public const float MaxGainDb = 12f;
    public const string CustomId = "custom";

    /// <summary>10 段中心频率（Hz），相邻一个倍频程，与安卓、原生引擎一致。</summary>
    public static readonly int[] FrequenciesHz = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    /// <summary>界面上的频点短标签。</summary>
    public static readonly string[] FrequencyLabels = ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];

    public static readonly IReadOnlyList<EqPreset> BuiltIn =
    [
        new("flat", "原声", [0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f]),
        new("pop", "流行", [-1f, 0f, 1.5f, 2.5f, 3.0f, 3.5f, 2.5f, 1.5f, 0.5f, -0.5f]),
        new("rock", "摇滚", [4.5f, 4.0f, 2.5f, 1.5f, -1.5f, -2.0f, 1.0f, 2.5f, 3.5f, 4.0f]),
        new("vocal", "人声", [-2.5f, -2.0f, -1.0f, 0.5f, 2.5f, 3.5f, 3.5f, 2.5f, 1.0f, 0.5f]),
        new("classical", "古典", [3.0f, 2.5f, 1.5f, 0.5f, 0f, 0f, 0.5f, 1.5f, 2.5f, 3.5f], StereoWidth: 0.25f),
        new("electronic", "电子", [5.0f, 4.5f, 2.5f, 1.0f, 0f, 0.5f, 1.5f, 2.5f, 3.5f, 4.5f], BassBoost: 0.30f),
        new("bass", "低音", [6.5f, 6.0f, 4.5f, 2.5f, 0.5f, 0f, 0f, 0f, 0.5f, 0.5f], BassBoost: 0.55f),
        new("stereo", "立体声", [1.0f, 0.8f, 0.3f, 0f, 0f, 0f, 0.4f, 0.8f, 1.2f, 1.6f], StereoWidth: 0.72f),
        new("jazz", "爵士", [2.0f, 1.5f, 1.0f, 2.0f, -1.0f, -1.0f, 0.5f, 1.5f, 2.5f, 2.0f]),
        new("live", "现场", [-1.5f, 0f, 1.5f, 2.5f, 3.0f, 2.5f, 2.0f, 1.5f, 1.0f, 0.5f], StereoWidth: 0.42f),
        new("late_night", "深夜", [-3.0f, -2.0f, 0f, 1.5f, 2.0f, 1.5f, 0.5f, -1.0f, -2.5f, -3.5f]),
        new("hires", "高解析", [1.5f, 1.0f, 0f, -0.5f, 0f, 0.5f, 1.5f, 2.5f, 3.5f, 4.5f]),
    ];

    public static EqPreset GetById(string id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? BuiltIn[0];

    public static EqPreset? FindById(string id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static float ClampGain(float db) => float.IsFinite(db) ? Math.Clamp(db, MinGainDb, MaxGainDb) : 0f;

    /// <summary>
    /// 自动防削波的前级衰减（dB，&lt;= 0），与安卓 autoPreampDb、原生引擎 auto_preamp_db 一致。
    /// </summary>
    public static float AutoPreampDb(IReadOnlyList<float> gainsDb, float stereoWidth, float bassBoost)
    {
        var maxBoost = 0f;
        foreach (var g in gainsDb) maxBoost = Math.Max(maxBoost, g);
        var extraStereo = stereoWidth > 0.05f ? 1.5f * stereoWidth : 0f;
        var extraBass = bassBoost > 0.05f ? 2.0f * bassBoost : 0f;
        return -Math.Clamp(maxBoost + extraStereo + extraBass, 0f, 12f);
    }
}

/// <summary>
/// 一整套音效设置（对应安卓 EqState），一次下发给音频引擎。
/// </summary>
public sealed record EqSettings
{
    /// <summary>总开关；关掉就完全直通。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>「原声对比」：临时直通，听未调音的原声，设置保留。</summary>
    public bool Bypassed { get; init; }

    public string PresetId { get; init; } = "flat";
    public float[] GainsDb { get; init; } = new float[EqPresets.BandCount];

    /// <summary>手动前级增益，-12..+6 dB。</summary>
    public float PreampDb { get; init; }

    public bool AutoPreamp { get; init; } = true;

    /// <summary>低音增强 0..1。</summary>
    public float BassBoost { get; init; }

    /// <summary>声场展宽 0..1（0 = 原样）。</summary>
    public float StereoWidth { get; init; }

    /// <summary>左右平衡 -1（全左）..+1（全右）。</summary>
    public float Balance { get; init; }

    /// <summary>真正送进引擎时是否处理（关掉或在对比原声时都直通）。</summary>
    [JsonIgnore]
    public bool IsActive => Enabled && !Bypassed;

    /// <summary>实际生效的总前级（手动 + 自动防削波），-15..+6 dB。</summary>
    [JsonIgnore]
    public float EffectivePreampDb =>
        Math.Clamp(PreampDb + (AutoPreamp ? EqPresets.AutoPreampDb(GainsDb, StereoWidth, BassBoost) : 0f), -15f, 6f);

    [JsonIgnore]
    public static EqSettings Flat { get; } = new();

    /// <summary>套用预设：换频段、声场、低音，前级、平衡和开关保持。</summary>
    public EqSettings WithPreset(EqPreset preset) => this with
    {
        PresetId = preset.Id,
        GainsDb = (float[])preset.GainsDb.Clone(),
        StereoWidth = preset.StereoWidth,
        BassBoost = preset.BassBoost,
        Bypassed = false,
    };

    /// <summary>改单个频段，预设变成「自定义」。</summary>
    public EqSettings WithBand(int index, float gainDb)
    {
        if (index < 0 || index >= EqPresets.BandCount) return this;
        var gains = (float[])GainsDb.Clone();
        gains[index] = EqPresets.ClampGain(gainDb);
        return this with { GainsDb = gains, PresetId = EqPresets.CustomId, Bypassed = false };
    }

    /// <summary>把来路不明的值（旧配置、手改的文件）收进合法范围。</summary>
    public EqSettings Sanitized()
    {
        var gains = new float[EqPresets.BandCount];
        if (GainsDb is { Length: EqPresets.BandCount })
        {
            for (var i = 0; i < gains.Length; i++) gains[i] = EqPresets.ClampGain(GainsDb[i]);
        }
        static float F(float v, float lo, float hi) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : 0f;
        return this with
        {
            PresetId = string.IsNullOrWhiteSpace(PresetId) ? EqPresets.CustomId : PresetId,
            GainsDb = gains,
            PreampDb = F(PreampDb, -12f, 6f),
            BassBoost = F(BassBoost, 0f, 1f),
            StereoWidth = F(StereoWidth, 0f, 1f),
            Balance = F(Balance, -1f, 1f),
        };
    }
}
