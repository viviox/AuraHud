using System.Numerics;

namespace AuraHud;

public enum PvpMode { None, CrystallineConflict, Frontline, RivalWings, WolvesDen }
public enum PvpPreviewMode { Auto, CC, FL }

[Flags]
internal enum PvpObserve { Status = 1, Cast = 2, ActionResponse = 4, IncomingEffect = 8 }
internal enum PvpCategory { LB, Defense, Purify, Control, Burst, Utility }
internal enum PvpScope { TargetOnly, Nearby }

public enum PvpRingStyle { Ground, GroundAndWaist }
public enum PvpRangeCue { Off, Low, High }

internal sealed record ThreatRangeSpec
{
    public float? BaseRadiusYalms { get; init; }
    public float? DashDistanceYalms { get; init; }
    public float? MaxVerticalDeltaYalms { get; init; }
    public bool IncludeDash { get; init; } = true;
    public bool IncludeHitboxRadius { get; init; }
    public Vector4 RingColor { get; init; } = new(1, .87f, .05f, .95f);
    public PvpRingStyle RingStyle { get; init; }
    public bool ShowLabel { get; init; }
    public bool RequireLbAvailable { get; init; } = true;
    public bool ShowWhenLbUnknown { get; init; } = true;
    public PvpRangeCue? EntryCue { get; init; }
}

// RuleId is stable across localisation and sheet changes. A null cooldown means no estimate.
internal sealed record PvpSkillRule(string RuleId, uint JobId, uint[] ActionIds, uint[] StatusIds,
    PvpObserve ObserveType, PvpCategory Category, float? CooldownSeconds, int Charges, int Priority,
    PvpScope Scope, bool DefaultInCc, bool DefaultInFl, string Notes,
    ThreatRangeSpec? ThreatRange = null, PvpSeverity? AlertSeverity = null)
{
    internal bool SamuraiHandled => JobId == SamuraiTracker.Job &&
        (ActionIds.Contains(SamuraiTracker.ChitenAction) || ActionIds.Contains(SamuraiTracker.Zantetsuken) ||
         StatusIds.Contains(SamuraiTracker.Chiten) || StatusIds.Contains(SamuraiTracker.Kuzushi));
}

internal sealed class PvpSkillData
{
    // Populate only after checking client sheets and live observations. Never import rules from settings.
    internal static readonly PvpSkillData BuiltIn = new([]);

    // Inert template, deliberately outside the runtime index. Resolve JobAbbr via JobData.
    // 需先从客户端导出核实 ActionId / Range / EffectRange / Cooldown 后启用。
    internal static readonly (string JobAbbr, uint? DashActionId, uint? LbActionId, float? CooldownSeconds,
        ThreatRangeSpec Range) DancerTemplate = ("DNC", null, null, null, new());
    internal readonly PvpSkillRule[] Rules;
    private readonly Dictionary<uint, PvpSkillRule[]> jobs;
    private readonly Dictionary<(uint Job, PvpObserve Type, uint Id), List<PvpSkillRule>> index = new();

    internal PvpSkillData(PvpSkillRule[] rules)
    {
        Rules = rules;
        jobs = rules.GroupBy(r => r.JobId).ToDictionary(g => g.Key, g => g.ToArray());
        var keys = new HashSet<string>();
        foreach (var r in rules)
        {
            if (!keys.Add(r.RuleId) || string.IsNullOrWhiteSpace(r.RuleId) || r.JobId == 0 || r.Charges < 1 ||
                r.ObserveType == 0 || r.CooldownSeconds is float cd && (!float.IsFinite(cd) || cd <= 0))
                throw new ArgumentException("Invalid PvP rule: " + r.RuleId);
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
    public int CenterLines = 3, RingLimit = 6;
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
        (Cc ??= new()).Normalize();
        (Fl ??= new()).Normalize();
        (Wings ??= new()).Normalize();
        (Den ??= new()).Normalize();
    }

    internal void NormalizeAlerts()
    {
        CenterLines = Math.Clamp(CenterLines, 1, 5);
        RingLimit = Math.Clamp(RingLimit, 0, 12);
        EdgeHold = float.IsFinite(EdgeHold) ? Math.Clamp(EdgeHold, 0, 2) : .3f;
        GlobalSoundGap = float.IsFinite(GlobalSoundGap) ? Math.Clamp(GlobalSoundGap, 0, 10) : .75f;
        RuleSoundGap = float.IsFinite(RuleSoundGap) ? Math.Clamp(RuleSoundGap, 0, 30) : 2;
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
        bool large = mode is PvpMode.Frontline or PvpMode.RivalWings;
        if (!(large ? FlPreset : CcPreset)) return false;
        return Overrides.GetValueOrDefault(r.RuleId, large ? r.DefaultInFl : r.DefaultInCc);
    }

    internal bool InScope(PvpSkillRule r, bool target, float distanceSquared) =>
        target || r.Scope == PvpScope.Nearby && (r.ThreatRange != null && RingLimit > 0 ||
            (NearbyLimit > 0 || r.AlertSeverity.HasValue) && distanceSquared <= NearbyDistance * NearbyDistance);
}
