using System.Numerics;

namespace AuraHud;

public enum PvpMode { None, CrystallineConflict, Frontline, RivalWings, WolvesDen }
public enum PvpPreviewMode { Auto, CC, FL }

[Flags]
internal enum PvpObserve { Status = 1, Cast = 2, ActionResponse = 4, IncomingEffect = 8 }
internal enum PvpCategory { LB, Defense, Purify, Control, Burst, Utility }
internal enum PvpScope { TargetOnly, Nearby }

public enum PvpHighlightStyle { Glow, Outline }

internal static class PvpJobNames
{
    internal static string Short(uint job, bool chinese)
    {
        string abbr = JobData.Find(job)?.Abbr ?? "";
        if (!chinese) return abbr;
        return abbr switch
        {
            "PLD" => "骑士", "WAR" => "战士", "DRK" => "暗骑", "GNB" => "枪刃",
            "WHM" => "白魔", "SCH" => "学者", "AST" => "占星", "SGE" => "贤者",
            "MNK" => "武僧", "DRG" => "龙骑", "NIN" => "忍者", "SAM" => "武士",
            "RPR" => "钐镰", "VPR" => "蝰蛇", "BRD" => "诗人", "MCH" => "机工",
            "DNC" => "舞者", "BLM" => "黑魔", "SMN" => "召唤", "RDM" => "赤魔",
            "PCT" => "绘灵", "BLU" => "青魔", _ => "",
        };
    }

    internal static string Alert(PvpSkillRule rule, string skill, bool chinese)
    {
        string job = Short(rule.JobId, chinese);
        if (rule.ThreatRange != null) return job + (chinese ? " LB范围内" : " LB in range");
        return job.Length == 0 ? skill : $"{job} {skill}";
    }
}

public enum PvpRangeCue { Off, Low, High }

internal sealed record ThreatRangeSpec
{
    public float? BaseRadiusYalms { get; init; }
    public float? DashDistanceYalms { get; init; }
    public float? MaxVerticalDeltaYalms { get; init; }
    public bool IncludeDash { get; init; } = true;
    public bool IncludeHitboxRadius { get; init; }
    public bool RequireLbAvailable { get; init; } = true;
    public bool ShowWhenLbUnknown { get; init; } = true;
    public PvpRangeCue? EntryCue { get; init; }
}

// Raw CN Action columns. Zero MaxCharges denotes an ordinary, non-charge action.
// Recast100ms is never the PvP limit gauge refill time.
internal readonly record struct PvpActionData(uint ActionId, int Cast100ms, int Recast100ms,
    int MaxCharges, int CooldownGroup, int Range, int EffectRange, int CastType);

// RuleId is stable across localisation and sheet changes. A null cooldown means no estimate.
internal sealed record PvpSkillRule(string RuleId, uint JobId, uint[] ActionIds, uint[] StatusIds,
    PvpObserve ObserveType, PvpCategory Category, float? CooldownSeconds, int Charges, int Priority,
    PvpScope Scope, bool DefaultInCc, bool DefaultInFl, string Notes,
    ThreatRangeSpec? ThreatRange = null, PvpSeverity? AlertSeverity = null, PvpActionData? Source = null)
{
    internal bool DefenseSlot => RuleId is "adv.guard" or "adv.purify";
    internal bool SamuraiHandled => JobId == SamuraiTracker.Job &&
        (ActionIds.Contains(SamuraiTracker.ChitenAction) || ActionIds.Contains(SamuraiTracker.Zantetsuken) ||
         StatusIds.Contains(SamuraiTracker.Chiten) || StatusIds.Contains(SamuraiTracker.Kuzushi));
}

internal sealed class PvpSkillData
{
    internal static readonly PvpSkillData BuiltIn = CreateBuiltIn();

    // ChineseSimplified PvP export. Only named IsPlayerAction rows with descriptions.
    // The exported IsLimitBreak flag misses PvP. Use 极限技 + the explicit 积蓄时间 in each tooltip.
    // Common ADV (ClassJob 0) definitions expand only to the 21 verified combat jobs below.
    private static PvpSkillData CreateBuiltIn()
    {
        const PvpScope TargetOnly = PvpScope.TargetOnly, Nearby = PvpScope.Nearby;
        var rules = new List<PvpSkillRule>();
        void Add(string job, string key, string name, PvpActionData source, PvpCategory category,
            int priority, PvpScope scope, bool fl, bool incoming = false, uint status = 0,
            int? gauge = null, PvpSeverity? alert = null, int? dash = null, bool statusOnly = false)
        {
            uint jobId = job == "ADV" ? 0 : JobData.FindAbbr(job)?.Id ?? throw new ArgumentException(job);
            var observe = statusOnly ? PvpObserve.Status : PvpObserve.ActionResponse;
            if (source.Cast100ms > 0) observe |= PvpObserve.Cast;
            if (status != 0) observe |= PvpObserve.Status;
            if (incoming) observe |= PvpObserve.IncomingEffect;
            float? seconds = category == PvpCategory.LB ? gauge :
                statusOnly || source.Recast100ms <= 0 ? null : source.Recast100ms / 10f;
            // 前冲步 has Range = EffectRange = 0. Its description explicitly says 前方10米.
            // One possible dash, independent of the number of unobserved charges.
            ThreatRangeSpec? range = dash.HasValue ? new()
            {
                BaseRadiusYalms = source.EffectRange, DashDistanceYalms = dash,
            } : null;
            rules.Add(new(job.ToLowerInvariant() + "." + key, jobId, [source.ActionId],
                status == 0 ? [] : [status], observe, category, seconds, Math.Max(1, source.MaxCharges),
                priority, scope, true, fl, name, range, alert, source));
        }

        // Raw tuples: ActionId, Cast100ms, Recast100ms, MaxCharges, CooldownGroup, Range, EffectRange, CastType.
        // ADV
        Add("ADV", "guard", "防御", new(29054, 0, 300, 0, 27, 0, 0, 1), PvpCategory.Defense, 96, TargetOnly, true, incoming: true);
        Add("ADV", "purify", "净化", new(29056, 0, 40, 0, 28, 0, 0, 1), PvpCategory.Purify, 90, TargetOnly, true, incoming: true, status: 3248);
        Add("ADV", "elixir", "军用圣灵药", new(29055, 45, 50, 0, 58, 0, 0, 1), PvpCategory.Utility, 88, TargetOnly, true);
        Add("ADV", "heal", "自愈", new(29711, 0, 10, 0, 29, 0, 0, 1), PvpCategory.Defense, 55, TargetOnly, true);
        Add("ADV", "sprint", "冲刺", new(29057, 0, 15, 0, 58, 0, 0, 1), PvpCategory.Utility, 25, TargetOnly, false, status: 1342, statusOnly: true);
        // PLD
        Add("PLD", "lb", "列阵", new(29069, 0, 100, 0, 5, 0, 15, 2), PvpCategory.LB, 98, Nearby, true, incoming: true, gauge: 135);
        Add("PLD", "stun", "调停", new(29065, 0, 150, 0, 2, 20, 0, 1), PvpCategory.Control, 74, TargetOnly, false, incoming: true);
        Add("PLD", "shield", "强盾猛击", new(41430, 0, 240, 0, 1, 8, 8, 3), PvpCategory.Control, 77, TargetOnly, false, incoming: true);
        Add("PLD", "cover", "卫护", new(29066, 0, 300, 0, 3, 20, 0, 1), PvpCategory.Defense, 82, TargetOnly, false, incoming: true);
        // WAR
        Add("WAR", "lb", "原初的怒号", new(29083, 0, 100, 0, 6, 12, 12, 3), PvpCategory.LB, 96, Nearby, true, incoming: true, gauge: 90);
        Add("WAR", "pull", "献身", new(29081, 0, 160, 0, 4, 15, 0, 1), PvpCategory.Control, 83, TargetOnly, false, incoming: true);
        Add("WAR", "stun", "蛮荒崩裂", new(29084, 0, 200, 0, 7, 20, 5, 2), PvpCategory.Control, 87, Nearby, true, incoming: true);
        // DRK
        Add("DRK", "lb", "夜昏", new(29097, 0, 100, 0, 6, 0, 30, 4), PvpCategory.LB, 99, Nearby, true, incoming: true, status: 3039, gauge: 105, alert: PvpSeverity.Critical);
        Add("DRK", "pull", "腐秽大地", new(29094, 0, 280, 0, 4, 0, 10, 2), PvpCategory.Control, 97, Nearby, true, incoming: true, alert: PvpSeverity.Critical);
        Add("DRK", "shield", "至黑之夜", new(29093, 0, 160, 2, 3, 30, 0, 1), PvpCategory.Defense, 71, TargetOnly, false, incoming: true);
        // GNB
        Add("GNB", "lb", "连续剑", new(29130, 0, 100, 0, 7, 0, 6, 2), PvpCategory.LB, 96, Nearby, true, incoming: true, status: 3052, gauge: 60, alert: PvpSeverity.Critical);
        Add("GNB", "counter", "命运之环", new(41511, 0, 200, 0, 2, 0, 6, 2), PvpCategory.Defense, 92, TargetOnly, true, incoming: true);
        Add("GNB", "execute", "爆破领域", new(29128, 0, 160, 0, 5, 5, 0, 1), PvpCategory.Burst, 72, TargetOnly, false, incoming: true);
        // WHM
        Add("WHM", "lb", "涤罪之心", new(29230, 0, 100, 0, 5, 40, 40, 4), PvpCategory.LB, 94, Nearby, true, incoming: true, gauge: 60);
        Add("WHM", "morph", "自然的奇迹", new(29228, 0, 240, 0, 3, 10, 0, 1), PvpCategory.Control, 92, TargetOnly, true, incoming: true);
        Add("WHM", "shield", "水流幕", new(29227, 0, 180, 0, 2, 30, 0, 1), PvpCategory.Defense, 71, TargetOnly, false, incoming: true);
        // SCH
        Add("SCH", "lb", "炽天附体", new(41502, 0, 100, 0, 6, 0, 30, 2), PvpCategory.LB, 85, TargetOnly, false, incoming: true, gauge: 90);
        Add("SCH", "expedient", "疾风怒涛之计", new(29236, 0, 300, 0, 4, 0, 15, 2), PvpCategory.Utility, 77, TargetOnly, false, incoming: true);
        Add("SCH", "chain", "连环计", new(29716, 0, 200, 0, 3, 25, 0, 1), PvpCategory.Burst, 79, TargetOnly, false, incoming: true);
        // AST
        Add("AST", "lb", "星河漫天", new(29255, 0, 100, 0, 7, 0, 15, 2), PvpCategory.LB, 94, Nearby, true, incoming: true, gauge: 105);
        Add("AST", "macro", "大宇宙", new(29253, 0, 300, 0, 5, 0, 20, 2), PvpCategory.Defense, 73, TargetOnly, false, incoming: true);
        Add("AST", "gravity", "中重力", new(29244, 0, 160, 0, 1, 25, 8, 2), PvpCategory.Control, 76, TargetOnly, false, incoming: true);
        // SGE
        Add("SGE", "lb", "中庸之道", new(29266, 0, 100, 0, 7, 30, 5, 7), PvpCategory.LB, 92, Nearby, true, gauge: 120);
        Add("SGE", "pneuma", "魂灵风息", new(29260, 15, 280, 0, 2, 25, 25, 4), PvpCategory.Defense, 78, TargetOnly, false, incoming: true);
        Add("SGE", "phlegma", "发炎III", new(29259, 0, 150, 0, 1, 5, 5, 2), PvpCategory.Burst, 65, TargetOnly, false, incoming: true);
        // MNK
        Add("MNK", "lb", "陨石冲击", new(29485, 0, 100, 0, 7, 20, 0, 1), PvpCategory.LB, 93, TargetOnly, false, incoming: true, gauge: 75);
        Add("MNK", "counter", "金刚极意", new(29482, 0, 240, 0, 4, 0, 0, 1), PvpCategory.Defense, 93, TargetOnly, true, status: 3171, alert: PvpSeverity.Warning);
        Add("MNK", "push", "绝空拳", new(41509, 0, 160, 0, 2, 10, 10, 4), PvpCategory.Control, 80, TargetOnly, false, incoming: true);
        Add("MNK", "burst", "凤凰舞", new(29481, 0, 120, 2, 3, 0, 6, 2), PvpCategory.Burst, 69, TargetOnly, false, incoming: true, status: 3170);
        // DRG
        Add("DRG", "lb", "冲天", new(29497, 0, 100, 0, 7, 0, 0, 1), PvpCategory.LB, 99, Nearby, true, status: 3180, gauge: 90, alert: PvpSeverity.Critical);
        Add("DRG", "burst", "武神枪", new(29491, 0, 200, 0, 2, 15, 15, 4), PvpCategory.Burst, 78, TargetOnly, false, incoming: true, status: 3177);
        Add("DRG", "roar", "恐惧咆哮", new(29496, 0, 200, 0, 6, 0, 10, 2), PvpCategory.Defense, 76, TargetOnly, false, incoming: true);
        // NIN
        Add("NIN", "lb", "星遁天诛", new(29515, 0, 100, 0, 6, 20, 0, 1), PvpCategory.LB, 98, Nearby, true, incoming: true, status: 3192, gauge: 90);
        Add("NIN", "ninjutsu", "三印自在", new(29507, 0, 150, 2, 2, 0, 0, 1), PvpCategory.Burst, 75, TargetOnly, false, status: 1317);
        Add("NIN", "debuff", "介毒之术", new(41451, 0, 240, 0, 3, 8, 8, 3), PvpCategory.Burst, 80, TargetOnly, false, incoming: true);
        // SAM
        Add("SAM", "lb", "斩铁剑", new(29537, 0, 100, 0, 6, 20, 5, 2), PvpCategory.LB, 100, Nearby, true, incoming: true, gauge: 120);
        Add("SAM", "chiten", "必杀剑·地天", new(29533, 0, 240, 0, 3, 0, 0, 1), PvpCategory.Defense, 100, TargetOnly, true, status: 1240, alert: PvpSeverity.Critical);
        Add("SAM", "stun", "刀背击打", new(29535, 0, 160, 0, 4, 5, 0, 1), PvpCategory.Control, 85, TargetOnly, false, incoming: true);
        Add("SAM", "wave", "奥义斩浪", new(29530, 15, 160, 0, 1, 8, 8, 3), PvpCategory.Burst, 80, TargetOnly, false, incoming: true);
        // RPR
        Add("RPR", "lb", "暗夜游魂", new(29553, 0, 100, 0, 9, 0, 10, 2), PvpCategory.LB, 97, Nearby, true, incoming: true, gauge: 60);
        Add("RPR", "mark", "斩首令", new(29549, 0, 240, 0, 5, 25, 0, 1), PvpCategory.Burst, 84, TargetOnly, false, incoming: true);
        Add("RPR", "heavy", "束缚挥割", new(29547, 0, 120, 0, 3, 8, 8, 3), PvpCategory.Control, 72, TargetOnly, false, incoming: true);
        // VPR
        Add("VPR", "lb", "吞天巨蛇", new(39190, 0, 100, 0, 9, 20, 5, 2), PvpCategory.LB, 90, Nearby, true, incoming: true, gauge: 90);
        Add("VPR", "counter", "蛇鳞术", new(39185, 0, 300, 0, 5, 0, 0, 1), PvpCategory.Defense, 92, TargetOnly, true, status: 4096, alert: PvpSeverity.Warning);
        Add("VPR", "burst", "飞蛇之尾", new(39168, 0, 200, 2, 2, 20, 5, 2), PvpCategory.Burst, 70, TargetOnly, false, incoming: true);
        // BRD
        Add("BRD", "lb", "英雄的幻想曲", new(29401, 0, 100, 0, 6, 0, 0, 1), PvpCategory.LB, 87, Nearby, true, status: 3144, gauge: 120);
        Add("BRD", "silence", "默者的夜曲", new(29395, 0, 200, 0, 2, 20, 0, 1), PvpCategory.Control, 87, TargetOnly, false, incoming: true);
        Add("BRD", "ward", "光阴神的礼赞凯歌", new(29400, 0, 240, 0, 5, 30, 0, 1), PvpCategory.Purify, 75, TargetOnly, false, incoming: true);
        // MCH
        Add("MCH", "lb", "魔弹射手", new(29415, 0, 100, 0, 6, 50, 0, 1), PvpCategory.LB, 93, TargetOnly, false, incoming: true, gauge: 90);
        Add("MCH", "push", "霰弹枪", new(29404, 0, 160, 0, 1, 12, 12, 3), PvpCategory.Control, 84, TargetOnly, false, incoming: true);
        Add("MCH", "wildfire", "野火", new(29409, 0, 240, 0, 3, 25, 0, 1), PvpCategory.Burst, 85, TargetOnly, false, incoming: true);
        Add("MCH", "analysis", "分析", new(29414, 0, 200, 2, 5, 0, 0, 1), PvpCategory.Burst, 78, TargetOnly, false, status: 3158);
        // DNC
        Add("DNC", "lb", "行列舞", new(29432, 0, 100, 0, 7, 0, 15, 2), PvpCategory.LB, 100, Nearby, true, incoming: true, gauge: 90, dash: 10);
        Add("DNC", "dash", "前冲步", new(29430, 0, 100, 4, 5, 0, 0, 1), PvpCategory.Utility, 78, TargetOnly, true, status: 2048);
        Add("DNC", "dance", "刃舞", new(29422, 0, 200, 0, 2, 0, 6, 2), PvpCategory.Defense, 85, TargetOnly, false, incoming: true, status: 3162);
        Add("DNC", "heal", "治疗之华尔兹", new(29429, 0, 200, 0, 4, 0, 5, 2), PvpCategory.Defense, 66, TargetOnly, false, incoming: true);
        // BLM
        Add("BLM", "lb", "灵魂共鸣", new(29662, 0, 100, 0, 6, 0, 0, 1), PvpCategory.LB, 88, TargetOnly, false, status: 3222, gauge: 60);
        Add("BLM", "shield", "磁暴", new(29657, 0, 200, 0, 1, 0, 6, 2), PvpCategory.Defense, 79, TargetOnly, false, incoming: true, status: 3221);
        Add("BLM", "slow", "昏沉", new(41510, 0, 150, 0, 3, 25, 0, 1), PvpCategory.Control, 78, TargetOnly, false, incoming: true);
        // SMN
        Add("SMN", "bahamut", "龙神召唤", new(29673, 0, 100, 0, 6, 30, 15, 7), PvpCategory.LB, 90, Nearby, true, gauge: 90);
        Add("SMN", "phoenix", "不死鸟召唤", new(29678, 0, 100, 0, 6, 30, 15, 7), PvpCategory.LB, 82, TargetOnly, false, status: 3229, gauge: 90);
        Add("SMN", "stun", "山崩", new(29671, 0, 200, 0, 4, 8, 8, 3), PvpCategory.Control, 85, TargetOnly, false, incoming: true, status: 5531);
        Add("SMN", "wind", "螺旋气流", new(29669, 15, 240, 0, 8, 25, 10, 2), PvpCategory.Burst, 69, TargetOnly, false, incoming: true);
        // RDM
        Add("RDM", "lb", "南天十字", new(41498, 0, 100, 0, 10, 30, 15, 11), PvpCategory.LB, 90, Nearby, true, incoming: true, gauge: 90);
        Add("RDM", "silence", "决断", new(41492, 0, 200, 0, 1, 25, 25, 4), PvpCategory.Control, 88, Nearby, true, incoming: true);
        Add("RDM", "shield", "剑身强部", new(41496, 0, 200, 0, 6, 0, 0, 1), PvpCategory.Defense, 84, TargetOnly, false, status: 4320);
        Add("RDM", "embolden", "鼓励", new(41494, 0, 240, 0, 2, 0, 30, 2), PvpCategory.Burst, 78, TargetOnly, false, incoming: true);
        // PCT
        Add("PCT", "lb", "胖胖之墙", new(39215, 0, 100, 0, 8, 0, 8, 2), PvpCategory.LB, 96, Nearby, true, incoming: true, gauge: 105);
        Add("PCT", "shield", "坦培拉涂层", new(39211, 0, 200, 0, 4, 0, 0, 1), PvpCategory.Defense, 78, TargetOnly, false);
        Add("PCT", "silence", "莫古力激流", new(39782, 0, 25, 0, 58, 25, 25, 4), PvpCategory.Control, 85, TargetOnly, false, incoming: true);
        return new(rules.ToArray());
    }

    internal readonly PvpSkillRule[] Rules;
    private readonly Dictionary<uint, PvpSkillRule[]> jobs;
    private readonly Dictionary<(uint Job, PvpObserve Type, uint Id), List<PvpSkillRule>> index = new();

    internal PvpSkillData(PvpSkillRule[] rules)
    {
        Rules = rules;
        var keys = new HashSet<string>();
        foreach (var r in rules)
            if (!keys.Add(r.RuleId) || string.IsNullOrWhiteSpace(r.RuleId) ||
                (r.JobId == 0 && !r.RuleId.StartsWith("adv.", StringComparison.Ordinal)) || r.Charges < 1 ||
                r.ObserveType == 0 || r.CooldownSeconds is float cd && (!float.IsFinite(cd) || cd <= 0))
                throw new ArgumentException("Invalid PvP rule: " + r.RuleId);
        // Preserve the actual actor job in views, identity checks and typed dispatch.
        var common = rules.Where(r => r.JobId == 0).ToArray();
        jobs = rules.Where(r => r.JobId != 0).GroupBy(r => r.JobId).ToDictionary(g => g.Key,
            g => g.Concat(common.Select(r => r with { JobId = g.Key })).ToArray());
        foreach (var r in jobs.Values.SelectMany(group => group))
        {
            foreach (var type in Enum.GetValues<PvpObserve>())
            {
                if ((r.ObserveType & type) == 0) continue;
                var ids = type == PvpObserve.Status ? r.StatusIds : r.ActionIds;
                if (ids.Length == 0 || ids.Contains(0u))
                    throw new ArgumentException("Missing PvP observation ID: " + r.RuleId);
                foreach (var id in ids.Distinct())
                {
                    var key = (r.JobId, type, id);
                    if (!index.TryGetValue(key, out var list)) index[key] = list = new();
                    list.Add(r);
                }
            }
        }
    }

    internal ReadOnlySpan<PvpSkillRule> ForJob(uint job) => jobs.GetValueOrDefault(job);
    internal ReadOnlySpan<PvpSkillRule> Match(uint job, PvpObserve type, uint id) =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(index.GetValueOrDefault((job, type, id)));
}

public sealed class PvpLayout
{
    public Vector2 Offset = new(0, 130);
    public float FontSize = 17;

    internal void Normalize()
    {
        FontSize = float.IsFinite(FontSize) ? Math.Clamp(FontSize, 12, 36) : 17;
        if (!float.IsFinite(Offset.X) || !float.IsFinite(Offset.Y)) Offset = new(0, 130);
    }
}

public sealed class PvpConfig
{
    internal const int MaxRows = 10;
    public bool Enabled = false;
    public PvpPreviewMode ModeOverride;
    public bool CcPreset = true, FlPreset = true;
    public Dictionary<string, bool> Overrides = new();
    public int CenterLines = 3, RingLimit = 6; // Keep the serialized key for the character highlight cap.
    public PvpHighlightStyle HighlightStyle;
    public bool EnterRangeAlert = true;
    public PvpLayout Defense = new() { Offset = new(0, 82) };
    public float DefenseOpacity = 1;
    public int LbEstimatePercent = 100;
    public bool StackUp, ShowWhenLbUnknown = true, IncludeDash = true;
    public float EdgeHold = .3f, GlobalSoundGap = .75f, RuleSoundGap = 2;
    public SoundConfig AlertSound = new();
    public PvpRangeCue RangeCue = PvpRangeCue.Off;
    public int NearbyLimit = 3; // zero hides the list
    public float NearbyDistance = 30;
    public PvpLayout Cc = new(), Fl = new(), Wings = new(), Den = new();

    internal void Normalize()
    {
        if (!Enum.IsDefined(ModeOverride)) ModeOverride = PvpPreviewMode.Auto;
        NormalizeAlerts();
        NearbyLimit = Math.Clamp(NearbyLimit, 0, MaxRows);
        NearbyDistance = float.IsFinite(NearbyDistance) ? Math.Clamp(NearbyDistance, 1, 100) : 30;
        Overrides = (Overrides ?? new()).Where(x => x.Key.Length is > 0 and <= 80 &&
            x.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            .Take(1024).ToDictionary(x => x.Key, x => x.Value);
        (Defense ??= new() { Offset = new(0, 82) }).Normalize();
        DefenseOpacity = float.IsFinite(DefenseOpacity) ? Math.Clamp(DefenseOpacity, .1f, 1) : 1;
        (Cc ??= new()).Normalize();
        (Fl ??= new()).Normalize();
        (Wings ??= new()).Normalize();
        (Den ??= new()).Normalize();
    }

    internal void NormalizeAlerts()
    {
        LbEstimatePercent = Math.Clamp(LbEstimatePercent, 0, 100);
        CenterLines = Math.Clamp(CenterLines, 1, 5);
        RingLimit = Math.Clamp(RingLimit, 0, 12);
        EdgeHold = float.IsFinite(EdgeHold) ? Math.Clamp(EdgeHold, 0, 2) : .3f;
        GlobalSoundGap = float.IsFinite(GlobalSoundGap) ? Math.Clamp(GlobalSoundGap, 0, 10) : .75f;
        RuleSoundGap = float.IsFinite(RuleSoundGap) ? Math.Clamp(RuleSoundGap, 0, 30) : 2;
        if (!Enum.IsDefined(HighlightStyle)) HighlightStyle = PvpHighlightStyle.Glow;
        if (!Enum.IsDefined(RangeCue)) RangeCue = PvpRangeCue.Off;
        AlertSound ??= new();
        AlertSound.MinInterval = float.IsFinite(AlertSound.MinInterval) ? Math.Clamp(AlertSound.MinInterval, 0, 10) : .5f;
    }

#if AURAHUD_ADMIN
    // Overrides affect previews only, never the live territory or its eligibility.
    internal PvpMode Preview(PvpMode detected) => ModeOverride switch
    {
        PvpPreviewMode.CC => PvpMode.CrystallineConflict,
        PvpPreviewMode.FL => PvpMode.Frontline,
        _ => detected == PvpMode.None ? PvpMode.CrystallineConflict : detected,
    };

#endif
    internal PvpLayout Layout(PvpMode mode) => mode switch
    {
        PvpMode.Frontline => Fl, PvpMode.RivalWings => Wings, PvpMode.WolvesDen => Den, _ => Cc,
    };

    internal bool Allows(PvpSkillRule r, PvpMode mode, bool samurai)
    {
        if (mode == PvpMode.None || samurai && r.SamuraiHandled) return false;
        if (r.DefenseSlot) return true; // Fixed slots are independent of alert presets.
        bool large = mode is PvpMode.Frontline or PvpMode.RivalWings;
        if (!(large ? FlPreset : CcPreset)) return false;
        return Overrides.GetValueOrDefault(r.RuleId, large ? r.DefaultInFl : r.DefaultInCc);
    }

    internal bool InScope(PvpSkillRule r, bool target, float distanceSquared) =>
        target || r.Scope == PvpScope.Nearby && (r.ThreatRange != null && RingLimit > 0 ||
            (NearbyLimit > 0 || r.AlertSeverity.HasValue) && distanceSquared <= NearbyDistance * NearbyDistance);
}
