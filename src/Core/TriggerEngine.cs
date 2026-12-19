using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.JobGauge.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AuraHud;

/// <summary>Per-aura evaluated snapshot. Written by <see cref="TriggerEngine"/>, read by the renderer.</summary>
public sealed class AuraState
{
    public bool Visible;          // passes load conditions + ShowWhen
    public bool Active;           // the trigger condition itself is true
    public bool Highlight;
    public bool Usable;           // cooldown triggers: action can be used right now
    public float Remaining;       // seconds (0 = no timer)
    public float Duration;        // seconds, for progress
    public float Progress;        // 0..1 remaining fraction (sweep / bar)
    public int Stacks;
    public int Charges;
    public int MaxCharges;
    public bool StackBadge;       // force the stack badge even for value 1
    public uint IconId;
    public StatusSample? Status;
    public bool IsFlag;
    public string? Label;         // overrides timer text (e.g. "17%")

    // ---- Edge detection / effect timing. Deliberately NOT cleared by Reset(). ----
    public bool Primed;                 // first evaluation only records the baseline (no sound / flash)
    public int PrevCharges;
    public bool PrevActive;
    public float TriggerTime = -1000f;  // last visual edge (advance warning or actual trigger)
    public float LastSoundTime = -1000f;
    public int DummyCycle = -1;         // edit-mode preview cycle counter
    public float? ShownAt;
    public bool CooldownAlert;
    public bool InLead;
    public float ReadyUntil;
    public float LastSample;
    public float PrevRemaining;
    public int PrevMaxCharges;
    public uint ActionId;
    public uint PreviousActionId;
    public TriggerType PreviousType;
    public uint PreviousId;
    public Guid? PreviousGroup;
    public ShowWhen PreviousVisibility;
    public bool WasManaged;
    public float SuppressUntil;

    public void SetVisible(bool visible, float now)
    {
        Visible = visible;
        if (visible) ShownAt ??= now;
        else ShownAt = null;
    }

    public void ClearHistory()
    {
        Primed = InLead = false;
        ReadyUntil = 0f;
        SuppressUntil = 0f;
        TriggerTime = LastSoundTime = -1000f;
        DummyCycle = -1;
        ShownAt = null;
    }

    public void Reset()
    {
        Visible = Active = Highlight = Usable = StackBadge = false;
        Remaining = Duration = Progress = 0;
        Stacks = Charges = MaxCharges = 0;
        IconId = ActionId = 0; Label = null; Status = null; IsFlag = false;
        CooldownAlert = false;
    }
}

public enum GaugeKind
{
    Value,      // numeric resource / stacks
    Timer,      // time (elapsed or remaining) (the game reports milliseconds; exposed here in seconds)
    Flag,       // stance / phase / "is active" (0 or 1)
    BitCount,   // flag-enum: number of set bits (e.g. Samurai Sen, Monk Nadi)
}

/// <summary>
/// One readable job-gauge metric. The gauge member is looked up by *name* through reflection (see
/// <see cref="TriggerEngine.TryReadGauge"/>), so a member that was renamed or removed in a Dalamud update
/// makes just that metric report "unavailable" instead of breaking the build or the plugin.
/// MemberType and EnumValue are checked before a metric is used.
/// </summary>
public sealed record GaugeDef(string Key, string JobAbbr, string Members, GaugeKind Kind, float Max, float Scale, string En, string Zh,
    Type MemberType, string? EnumValue = null)
{
    public uint JobId { get; } = JobData.FindAbbr(JobAbbr)?.Id ?? 0;
    public string MetricName => Loc.Current == UiLanguage.ZhCN ? Zh : En;
    public string Name => $"{JobData.Find(JobId)?.Name ?? JobAbbr} - {MetricName}";
}

/// <summary>
/// Evaluates every aura once per framework tick and stores the result as <see cref="AuraState"/>.
/// Rendering never touches game memory; it only reads these snapshots (decoupled evaluation).
/// </summary>
public sealed unsafe partial class TriggerEngine : IDisposable
{
    // -----------------------------------------------------------------------------------------------
    //  Job gauge registry: every combat job. Keys of the original seven entries are unchanged so saved
    //  auras keep working. Timers are given in seconds (Scale 0.001 converts the game's milliseconds).
    // -----------------------------------------------------------------------------------------------
    private static GaugeDef V(string key, string job, string member, float max, string en, string zh, Type? type = null)
        => new(key, job, member, GaugeKind.Value, max, 1f, en, zh, type ?? typeof(byte));
    private static GaugeDef Tm<T>(string key, string job, string member, float seconds, string en, string zh)
        => new(key, job, member, GaugeKind.Timer, seconds, 0.001f, en, zh, typeof(T));
    private static GaugeDef Fl(string key, string job, string member, string en, string zh, Type? type = null)
        => new(key, job, member, GaugeKind.Flag, 1f, 1f, en, zh, type ?? typeof(bool));
    private static GaugeDef Bits<T>(string key, string job, string member, float max, string en, string zh) where T : Enum
        => new(key, job, member, GaugeKind.BitCount, max, 1f, en, zh, typeof(T));
    private static GaugeDef Card(string key, string slot, string en, string zh, string? card = null)
        => new("AST." + key, "AST", slot, GaugeKind.Flag, 1f, 1f, en, zh,
            slot == "ActiveDraw" ? typeof(DrawType) : typeof(CardType), card);

    public static readonly GaugeDef[] Gauges =
    {
        // ---- Tanks
        V("PLD.Oath", "PLD", "OathGauge", 100, "Oath Gauge", "忠义量谱"),
        V("WAR.Beast", "WAR", "BeastGauge", 100, "Beast Gauge", "兽魂量谱"),
        V("DRK.Blood", "DRK", "Blood", 100, "Blood Gauge", "暗血"),
        Tm<ushort>("DRK.Darkside", "DRK", "DarksideTimeRemaining", 60, "Darkside timer", "暗黑时间"),
        Fl("DRK.HasDarkside", "DRK", "DarksideTimeRemaining", "Darkside active", "暗黑状态", typeof(ushort)),
        Fl("DRK.HasDarkArts", "DRK", "HasDarkArts", "Dark Arts ready", "暗技就绪"),
        Tm<ushort>("DRK.LivingShadow", "DRK", "ShadowTimeRemaining", 22, "Living Shadow timer", "暗影分身时间"),
        V("GNB.Ammo", "GNB", "Ammo", 3, "Cartridges", "弹药"),
        // 1/2 are Gnashing Fang follow-ups, 3/4 are Reign of Beasts follow-ups.
        V("GNB.ComboStep", "GNB", "AmmoComboStep", 4, "Cartridge combo state", "弹药连击状态"),

        // ---- Healers
        V("WHM.Lily", "WHM", "Lily", 3, "Lily", "治疗百合"),
        Tm<short>("WHM.LilyTimer", "WHM", "LilyTimer", 20, "Lily timer", "百合计时"),
        V("WHM.BloodLily", "WHM", "BloodLily", 3, "Blood Lily", "血百合"),
        V("SCH.Aetherflow", "SCH", "Aetherflow", 3, "Aetherflow", "以太超流"),
        V("SCH.Fairy", "SCH", "FairyGauge", 100, "Fairy Gauge", "妖精量谱"),
        Tm<short>("SCH.Seraph", "SCH", "SeraphTimer", 22, "Seraph timer", "炽天使时间"),
        Card("Card1", "Card1", "Play I available", "出卡 I 可用"),
        Card("Card2", "Card2", "Play II available", "出卡 II 可用"),
        Card("Card3", "Card3", "Play III available", "出卡 III 可用"),
        Card("CrownCard", "DrawnCrownCard", "Crown card drawn", "已抽王冠卡"),
        Card("Balance", "Card1", "The Balance", "太阳神之衡", "Balance"),
        Card("Spear", "Card1", "The Spear", "战争神之枪", "Spear"),
        Card("Arrow", "Card2", "The Arrow", "放浪神之箭", "Arrow"),
        Card("Bole", "Card2", "The Bole", "世界树之干", "Bole"),
        Card("Spire", "Card3", "The Spire", "建筑神之塔", "Spire"),
        Card("Ewer", "Card3", "The Ewer", "河流神之瓶", "Ewer"),
        Card("Lord", "DrawnCrownCard", "Lord of Crowns", "王冠之领主", "Lord"),
        Card("Lady", "DrawnCrownCard", "Lady of Crowns", "王冠之贵妇", "Lady"),
        Card("Astral", "ActiveDraw", "Active draw: Astral", "当前抽卡类型 · 星极", "Astral"),
        Card("Umbral", "ActiveDraw", "Active draw: Umbral", "当前抽卡类型 · 灵极", "Umbral"),
        V("SGE.Addersgall", "SGE", "Addersgall", 3, "Addersgall", "蛇胆"),
        V("SGE.Addersting", "SGE", "Addersting", 3, "Addersting", "蛇刺"),
        Tm<short>("SGE.AddersgallTimer", "SGE", "AddersgallTimer", 20, "Addersgall elapsed", "蛇胆已累积时间"),
        Fl("SGE.Eukrasia", "SGE", "Eukrasia", "Eukrasia active", "均衡状态"),

        // ---- Melee DPS
        V("MNK.Chakra", "MNK", "Chakra", 10, "Chakra (5 / 10)", "斗气（5 / 10）"),
        Tm<ushort>("MNK.Blitz", "MNK", "BlitzTimeRemaining", 20, "Blitz timer", "必杀技时间"),
        Bits<Nadi>("MNK.Nadi", "MNK", "Nadi", 2, "Nadi", "阴阳"),
        V("DRG.Eyes", "DRG", "EyeCount", 2, "Dragon eyes", "龙眼"),
        V("DRG.Focus", "DRG", "FirstmindsFocusCount", 2, "Firstmind's Focus", "龙意"),
        Tm<short>("DRG.LOTD", "DRG", "LOTDTimer", 20, "Life of the Dragon timer", "龙血时间"),
        Fl("DRG.LOTDActive", "DRG", "IsLOTDActive", "Life of the Dragon active", "龙血状态"),
        V("NIN.Ninki", "NIN", "Ninki", 100, "Ninki", "忍气"),
        V("NIN.Kazematoi", "NIN", "Kazematoi", 5, "Kazematoi", "风忍"),
        V("SAM.Kenki", "SAM", "Kenki", 100, "Kenki", "剑气"),
        V("SAM.Meditation", "SAM", "MeditationStacks", 3, "Meditation", "冥想"),
        Bits<Sen>("SAM.Sen", "SAM", "Sen", 3, "Sen", "闪"),
        V("RPR.Soul", "RPR", "Soul", 100, "Soul Gauge", "灵魂量谱"),
        V("RPR.Shroud", "RPR", "Shroud", 100, "Shroud Gauge", "魂衣量谱"),
        V("RPR.Lemure", "RPR", "LemureShroud", 5, "Lemure Shroud", "魂衣"),
        V("RPR.Void", "RPR", "VoidShroud", 5, "Void Shroud", "虚无魂衣"),
        Tm<ushort>("RPR.Enshroud", "RPR", "EnshroudedTimeRemaining", 30, "Enshroud timer", "附体时间"),
        V("VPR.Coil", "VPR", "RattlingCoilStacks", 3, "Rattling Coil", "蛇尾"),
        V("VPR.Offering", "VPR", "SerpentOffering", 100, "Serpent Offering", "蛇灵气"),
        V("VPR.Anguine", "VPR", "AnguineTribute", 5, "Anguine Tribute", "祖灵之力"),

        // ---- Physical ranged DPS
        V("BRD.Soul", "BRD", "SoulVoice", 100, "Soul Voice", "灵魂之声"),
        Tm<ushort>("BRD.Song", "BRD", "SongTimer", 45, "Song timer", "歌曲时间"),
        V("BRD.Repertoire", "BRD", "Repertoire", 4, "Repertoire (3 / 4)", "诗心（3 / 4）"),
        V("MCH.Heat", "MCH", "Heat", 100, "Heat Gauge", "热量"),
        V("MCH.Battery", "MCH", "Battery", 100, "Battery Gauge", "电量"),
        Tm<short>("MCH.Overheat", "MCH", "OverheatTimeRemaining", 10, "Overheat timer", "过热时间"),
        Tm<short>("MCH.Queen", "MCH", "SummonTimeRemaining", 12, "Automaton Queen timer", "后式自走人偶时间"),
        Fl("MCH.Robot", "MCH", "IsRobotActive", "Robot active", "机兵已召唤"),
        Fl("MCH.Overheated", "MCH", "IsOverheated", "Overheated", "过热状态"),
        V("DNC.Feathers", "DNC", "Feathers", 4, "Feathers", "羽毛"),
        V("DNC.Esprit", "DNC", "Esprit", 100, "Esprit", "伶俐"),
        V("DNC.Steps", "DNC", "CompletedSteps", 4, "Completed steps", "已完成舞步"),
        Fl("DNC.Dancing", "DNC", "IsDancing", "Dancing", "舞蹈中"),

        // ---- Magical ranged DPS
        V("BLM.Polyglot", "BLM", "PolyglotStacks", 3, "Polyglot", "通晓"),
        V("BLM.UmbralHearts", "BLM", "UmbralHearts", 3, "Umbral Hearts", "冰针"),
        V("BLM.AstralFire", "BLM", "AstralFireStacks", 3, "Astral Fire stacks", "星极火层数"),
        V("BLM.UmbralIce", "BLM", "UmbralIceStacks", 3, "Umbral Ice stacks", "灵极冰层数"),
        // The old BLM.Element duration no longer exists. Never reinterpret saved thresholds as another timer.
        Fl("BLM.InAstralFire", "BLM", "InAstralFire", "Astral Fire active", "星极火状态"),
        Fl("BLM.InUmbralIce", "BLM", "InUmbralIce", "Umbral Ice active", "灵极冰状态"),
        Fl("BLM.EnochianActive", "BLM", "IsEnochianActive", "Enochian active", "天语状态"),
        Tm<short>("BLM.Enochian", "BLM", "EnochianTimer", 30, "Enochian timer", "天语计时"),
        Fl("BLM.Paradox", "BLM", "IsParadoxActive", "Paradox ready", "悖论就绪"),
        V("BLM.AstralSoul", "BLM", "AstralSoulStacks", 6, "Astral Soul", "星极魂", typeof(int)),
        V("SMN.Aetherflow", "SMN", "AetherflowStacks", 2, "Aetherflow", "以太超流"),
        Tm<ushort>("SMN.Summon", "SMN", "SummonTimerRemaining", 15, "Summon timer", "召唤时间"),
        Tm<ushort>("SMN.Attunement", "SMN", "AttunementTimerRemaining", 30, "Attunement timer", "属性共鸣时间"),
        V("SMN.AttunementCount", "SMN", "AttunementCount", 4, "Attunement count", "共鸣次数"),
        V("RDM.White", "RDM", "WhiteMana", 100, "White Mana", "白魔元"),
        V("RDM.Black", "RDM", "BlackMana", 100, "Black Mana", "黑魔元"),
        V("RDM.Stacks", "RDM", "ManaStacks", 3, "Mana Stacks", "魔元集聚"),
        V("PCT.Palette", "PCT", "PalleteGauge", 100, "Palette Gauge", "调色量谱"),
        V("PCT.Paint", "PCT", "Paint", 5, "White Paint", "白颜料"),
        Fl("PCT.Creature", "PCT", "CreatureMotifDrawn", "Creature motif drawn", "动物彩绘已绘制"),
        Fl("PCT.Weapon", "PCT", "WeaponMotifDrawn", "Weapon motif drawn", "武器彩绘已绘制"),
        Fl("PCT.Landscape", "PCT", "LandscapeMotifDrawn", "Landscape motif drawn", "风景彩绘已绘制"),
        Fl("PCT.Moogle", "PCT", "MooglePortraitReady", "Moogle portrait ready", "莫古力肖像就绪"),
        Fl("PCT.Madeen", "PCT", "MadeenPortraitReady", "Madeen portrait ready", "马蒂恩肖像就绪"),
        // BLU has no job gauge.
    };

    private static readonly Dictionary<string, GaugeDef> GaugeByKey = Gauges.ToDictionary(g => g.Key);
    public static GaugeDef? FindGauge(string key) => GaugeByKey.GetValueOrDefault(key);

    private sealed class GaugeReader
    {
        public MethodInfo? Get;      // IJobGauges.Get<TGauge>()
        public PropertyInfo? Prop;   // the metric member
        public object? Match;
        public string? Error;
    }
    private readonly Dictionary<string, GaugeReader> readers = new();

    private GaugeReader GetReader(GaugeDef def, bool quiet = false)
    {
        if (readers.TryGetValue(def.Key, out var r)) return r;
        r = new GaugeReader();
        try
        {
            var type = typeof(IJobGauges).Assembly.GetType($"Dalamud.Game.ClientState.JobGauge.Types.{def.JobAbbr}Gauge");
            if (type == null) throw new MissingMemberException($"Gauge type {def.JobAbbr}Gauge not found");
            r.Get = typeof(IJobGauges).GetMethods().First(m => m.Name == "Get" && m.IsGenericMethodDefinition).MakeGenericMethod(type);
            var prop = type.GetProperty(def.Members, BindingFlags.Public | BindingFlags.Instance);
            if (prop?.GetMethod?.IsPublic != true || prop.GetIndexParameters().Length != 0)
                throw new MissingMemberException(type.Name, def.Members);
            if (prop.PropertyType != def.MemberType || prop.IsDefined(typeof(ObsoleteAttribute)))
                throw new InvalidOperationException($"{type.Name}.{prop.Name}: expected {def.MemberType}, got {prop.PropertyType} or obsolete");
            if (def.EnumValue != null)
                r.Match = Enum.Parse(prop.PropertyType, def.EnumValue);
            else if (prop.PropertyType == typeof(CardType) && Convert.ToInt32(Enum.Parse(prop.PropertyType, "None")) != 0)
                throw new InvalidOperationException("CardType.None must be zero");
            if (def.Kind == GaugeKind.BitCount)
            {
                string[] names = def.MemberType == typeof(Sen) ? ["Setsu", "Getsu", "Ka"] : ["Lunar", "Solar"];
                for (var i = 0; i < names.Length; i++)
                    if (Convert.ToInt32(Enum.Parse(prop.PropertyType, names[i])) != (1 << i))
                        throw new InvalidOperationException($"Unexpected {prop.Name}.{names[i]} mask");
            }
            r.Prop = prop;
        }
        catch (Exception ex)
        {
            r.Get = null;
            r.Error = ex.Message;
            if (!quiet) log.Warning("Gauge metric {0} unavailable: {1}", def.Key, ex.Message);
        }
        return readers[def.Key] = r;
    }

#if AURAHUD_ADMIN
    // Validate the actual loaded assembly without accessing an inactive job's gauge memory.
    public int CheckGauges()
    {
        if (!LocalAccess.Active) return -1;
        var errors = new List<string>();
        foreach (var def in Gauges)
            if (GetReader(def, quiet: true).Error is { } error) errors.Add($"{def.Key}: {error}");
        var summary = $"AuraHud {typeof(IJobGauges).Assembly.GetName().Version}: {Gauges.Length - errors.Count}/{Gauges.Length} gauge metrics OK";
        if (errors.Count == 0) log.Information("{0}", summary);
        else log.Warning("{0}\n{1}", summary, string.Join("\n", errors));
        return errors.Count;
    }

#endif
    /// <summary>
    /// Reads a gauge metric (timers in seconds). Only meaningful while the local player is on the gauge's job.
    /// Returns false when the metric does not exist in this Dalamud version or the read fails.
    /// </summary>
    public bool TryReadGauge(GaugeDef def, out float value)
    {
        value = 0f;
        var r = GetReader(def);
        if (r.Get == null || r.Prop == null) return false;
        try
        {
            var gauge = r.Get.Invoke(gauges, null);
            if (gauge == null) return false;
            var raw = r.Prop.GetValue(gauge);
            switch (def.Kind)
            {
                case GaugeKind.Flag:
                    // ActiveDraw.Astral is zero. A named match must precede the nonzero test.
                    var active = r.Match != null ? Equals(raw, r.Match) : Convert.ToInt64(raw) != 0;
                    value = active ? 1f : 0f;
                    break;
                case GaugeKind.BitCount:
                    value = BitOperations.PopCount((uint)Convert.ToInt64(raw) & ((1u << (int)def.Max) - 1));
                    break;
                default:
                    value = raw is bool bb ? (bb ? 1f : 0f) : (float)Convert.ToDouble(raw) * def.Scale;
                    break;
            }
            return true;
        }
        catch { return false; }
    }

    private readonly Configuration cfg;
    private readonly GameData data;
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly ITargetManager targets;
    private readonly ICondition condition;
    private readonly IJobGauges gauges;
    private readonly IClientState client;
    private (uint Player, uint Job, uint Territory, bool Duty, bool PvP, bool Edit)? lastContext;
    private readonly IPluginLog log;
    private readonly SoundService sound;

    private readonly Dictionary<Guid, AuraState> states = new();
    private readonly List<(Aura Aura, AuraState State, AuraGroup? Group)> evaluated = new();
    private readonly HashSet<Guid> iconWarnings = new();
    private float resetUntil;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private bool loggedError;

    public TriggerEngine(Configuration cfg, GameData data, SoundService sound, IFramework framework, IObjectTable objects,
                         ITargetManager targets, ICondition condition, IJobGauges gauges, IClientState client, IPluginLog log,
                         IPartyList party, IDutyState duty, IChatGui chat)
    {
        this.cfg = cfg; this.data = data; this.sound = sound; this.framework = framework; this.objects = objects;
        this.targets = targets; this.condition = condition; this.gauges = gauges; this.client = client; this.log = log;
        this.party = party;
        this.duty = duty;
        this.chat = chat;
        chat.ChatMessageUnhandled += RaidChat;
        duty.DutyWiped += RaidReset;
        duty.DutyRecommenced += RaidReset;
        duty.DutyCompleted += RaidReset;
        duty.DutyWiped += OnPartyReset;
        duty.DutyRecommenced += OnPartyReset;
        duty.DutyStarted += OnPartyReset;
        duty.DutyStarted += SamuraiDutyStart;
        framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        chat.ChatMessageUnhandled -= RaidChat;
        duty.DutyWiped -= RaidReset;
        duty.DutyRecommenced -= RaidReset;
        duty.DutyCompleted -= RaidReset;
        duty.DutyWiped -= OnPartyReset;
        duty.DutyRecommenced -= OnPartyReset;
        duty.DutyStarted -= OnPartyReset;
        duty.DutyStarted -= SamuraiDutyStart;
    }

    /// <summary>Engine clock in seconds. Shared with the renderer so effect animations use the same timeline.</summary>
    public float Now => (float)clock.Elapsed.TotalSeconds;

    public bool TryGetState(Guid id, out AuraState state) => states.TryGetValue(id, out state!);

    // ---------------------------------------------------------------------------------
    private void OnUpdate(IFramework _)
    {
        try { Evaluate(); }
        catch (Exception ex)
        {
            if (loggedError) return;            // don't spam the log every frame
            loggedError = true;
            log.Error(ex, "AuraHud trigger evaluation failed.");
        }
    }

    private struct Ctx
    {
        public IPlayerCharacter Player;
        public uint JobId;
        public bool InDuty;
        public bool InPvP;
        public bool HasTarget;
        public ulong TargetId;
        public float TargetHpPct;
        public bool TargetCasting;
        public uint CastId;
    }

    private void Evaluate()
    {
        evaluated.Clear();

        var player = objects.LocalPlayer;
        var unlocked = cfg.Unlocked;

        bool loading = player == null || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        UpdateSamurai(player, loading);
        try { UpdateRaid(player, loading); }
        catch (Exception ex)
        {
            if (!raidError) log.Warning(ex, "Timeline observation failed, retrying.");
            raidError = true;
        }
        if (!unlocked && loading)
        {
            ResetBars();
            ResetParty();
            states.Clear();
            peaks.Clear();
            lastContext = null;
            return;
        }

        var ctx = new Ctx();
        if (player != null)
        {
            ctx.Player = player;
            ctx.JobId = player.ClassJob.RowId;
            if (targets.Target is IBattleChara bc)
            {
                ctx.HasTarget = true;
                ctx.TargetId = bc.GameObjectId;
                ctx.TargetHpPct = bc.MaxHp > 0 ? 100f * bc.CurrentHp / bc.MaxHp : 0f;
                ctx.TargetCasting = bc.IsCasting;
                ctx.CastId = bc.CastActionId;
            }
        }

        ctx.InDuty = condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56]
                     || condition[ConditionFlag.BoundByDuty95];
        // IsPvP includes Wolves' Den Pier. IsPvPExcludingDen specifically removes territory 250.
        ctx.InPvP = client.IsPvP;
        var context = (player?.EntityId ?? 0u, ctx.JobId, client.TerritoryType, ctx.InDuty, ctx.InPvP, unlocked);
        if (lastContext != context)
        {
            ResetBars();
            ResetParty();
            states.Clear();
            peaks.Clear();
            resetUntil = 0f;
            lastContext = context;
        }

        UpdateBars(in ctx, unlocked);
        var now = Now;
        UpdateParty(in ctx, unlocked, now);
        uint firstReset = 0;
        foreach (var a in cfg.Auras)
        {
            if (!states.TryGetValue(a.Id, out var s)) states[a.Id] = s = new AuraState();
            s.Reset();

            // Edit mode: show *every* aura (even disabled ones) with dummy values, bypassing load conditions.
            var owner = cfg.FindGroup(a.GroupId);
            var group = owner is { ManageMembers: true } ? owner : null;
            var rules = group?.Rules ?? a.Trigger;
            if (unlocked)
            {
                s.Primed = false;
                FillDummy(a, s, now, group);
                s.IconId = data.ResolveIcon(a, s.IconId);
                continue;
            }
            if (!a.Enabled || !LoadOk(a.Load, owner, in ctx)) { s.ClearHistory(); continue; }
            if (group != null && rules.ShowWhen == ShowWhen.NearReadyAlert && a.Trigger.Type != TriggerType.ActionCooldown)
            {
                s.ClearHistory();
                continue;
            }
            if (s.PreviousType != a.Trigger.Type || s.PreviousId != a.Trigger.Id ||
                s.PreviousGroup != a.GroupId || s.WasManaged != (group != null) || s.PreviousVisibility != rules.ShowWhen)
                s.ClearHistory();
            s.PreviousGroup = a.GroupId;
            s.WasManaged = group != null;
            s.PreviousVisibility = rules.ShowWhen;
            s.PreviousType = a.Trigger.Type;
            s.PreviousId = a.Trigger.Id;

            switch (a.Trigger.Type)
            {
                case TriggerType.ActionCooldown: EvalCooldown(a, s, in ctx); break;
                case TriggerType.TargetHp:       EvalTargetHp(a, s, in ctx); break;
                case TriggerType.TargetCast:     EvalTargetCast(a, s, in ctx); break;
                case TriggerType.TargetDebuff:   EvalStatus(a, s, in ctx, onTarget: true); break;
                case TriggerType.PlayerStatus:   EvalStatus(a, s, in ctx, onTarget: false); break;
                case TriggerType.JobGauge:       EvalGauge(a, s, in ctx); break;
            }

            s.IconId = data.ResolveIcon(a, s.IconId);
            if (a.Trigger.Type == TriggerType.ActionCooldown && UnexpectedRestore(s, now))
            {
                s.SuppressUntil = now + 0.8f;
                if (firstReset != 0 && firstReset != s.ActionId) resetUntil = now + 0.8f;
                firstReset = s.ActionId;
            }
            evaluated.Add((a, s, group));
        }
        if (states.Count != cfg.Auras.Count) Prune();

        // All resets are known before any cooldown can emit a sound or join the queue.
        foreach (var (a, s, group) in evaluated)
        {
            var rules = group?.Rules ?? a.Trigger;
            var highlight = group?.Highlight ?? a.Highlight;
            var fired = CheckTriggerEdge(a, s, rules, now, now < resetUntil || now < s.SuppressUntil);
            s.SetVisible(rules.ShowWhen switch
            {
                ShowWhen.WhenActive => s.Active,
                ShowWhen.WhenInactive => !s.Active,
                ShowWhen.NearReadyAlert => a.Trigger.Type == TriggerType.ActionCooldown && s.CooldownAlert,
                _ => true,
            }, now);
            s.Highlight = s.Visible && (s.CooldownAlert || (highlight.Enabled && EvalHighlight(a, s, highlight, in ctx)));
            var snd = group is { OverrideSound: true } ? group.Sound : a.Sound;
            if (fired && cfg.Enabled && snd != null && (!snd.VisibleOnly || s.Visible)
                && now - s.LastSoundTime >= snd.MinInterval && sound.TryAlert(snd, now))
                s.LastSoundTime = now;
        }
    }

    private void Prune()
    {
        var alive = cfg.Auras.Select(a => a.Id).ToHashSet();
        foreach (var k in states.Keys.Where(k => !alive.Contains(k)).ToList()) states.Remove(k);
        foreach (var k in peaks.Keys.Where(k => !alive.Contains(k)).ToList()) peaks.Remove(k);
        iconWarnings.RemoveWhere(id => !alive.Contains(id));
    }

    // ---------------------------------------------------------------------------------
    //  Load conditions
    // ---------------------------------------------------------------------------------
    internal static bool AreaMatches(PvpRequirement member, PvpRequirement group, bool pvp) =>
        (group == PvpRequirement.Any ? member : group) switch
        {
            PvpRequirement.PvEOnly => !pvp,
            PvpRequirement.PvPOnly => pvp,
            _ => true,
        };

    private bool LoadOk(LoadConditions l, AuraGroup? owner, in Ctx c)
    {
        if (!AreaMatches(l.Area, owner?.Area ?? PvpRequirement.Any, c.InPvP)) return false;
        if (l.ClassJobIds.Count > 0 && !l.ClassJobIds.Contains(c.JobId)) return false;

        var inCombat = condition[ConditionFlag.InCombat];
        if (l.Combat == CombatRequirement.InCombat && !inCombat) return false;
        if (l.Combat == CombatRequirement.OutOfCombat && inCombat) return false;

        if (l.Duty == DutyRequirement.InDuty && !c.InDuty) return false;
        if (l.Duty == DutyRequirement.OutOfDuty && c.InDuty) return false;
        return true;
    }

    // ---------------------------------------------------------------------------------
    //  Triggers
    // ---------------------------------------------------------------------------------

    /// <summary>
    /// Recast, charges and usability via ActionManager (no hardcoded offsets).
    /// GetRecastTime returns the *full* cycle for all charges, so per-charge time = total / maxCharges.
    /// </summary>
    private void EvalCooldown(Aura a, AuraState s, in Ctx c)
    {
        var am = ActionManager.Instance();
        var original = a.Trigger.Id;
        var adjusted = am == null || original == 0 ? original : am->GetAdjustedActionId(original);
        s.IconId = CooldownIcon(a, adjusted);
        if (am == null || original == 0) return;
        var id = adjusted == 0 ? original : adjusted;
        s.ActionId = id;

        int max = ActionManager.GetMaxCharges(id, 0);     // 0 = current player level
        if (max < 1) max = 1;
        s.MaxCharges = max;

        var recastActive = am->IsRecastTimerActive(ActionType.Action, id);
        var total = am->GetRecastTime(ActionType.Action, id);
        var elapsed = am->GetRecastTimeElapsed(ActionType.Action, id);

        if (!recastActive || total <= 0f)
        {
            s.Charges = max;
            s.Active = false;
        }
        else
        {
            var per = total / max;
            s.Charges = Math.Min(max, (int)(elapsed / per));
            s.Duration = per;
            s.Remaining = s.Charges >= max ? 0f : per - (elapsed % per);
            s.Progress = per > 0 ? Math.Clamp(s.Remaining / per, 0f, 1f) : 0f;
            s.Active = s.Charges < max;
        }

        if (max > 1) { s.Stacks = s.Charges; s.StackBadge = true; }

        var target = c.HasTarget ? c.TargetId : 0xE0000000UL;
        s.Usable = am->GetActionStatus(ActionType.Action, id, target) == 0;
    }

    private uint CooldownIcon(Aura a, uint adjusted)
    {
        var original = a.Trigger.Id;
        var icon = adjusted == 0 ? 0u : data.Action(adjusted).Icon;
        if (GameData.ValidActionIcon(icon) && !data.IconFailed(icon)) return icon;
        var fallback = data.ActionIcon(original);
        if (original != 0 && iconWarnings.Add(a.Id))
            log.Warning("AuraHud Aura={0} ActionId={1} AdjustedId={2} IconId={3} Trigger={4} FallbackIcon={5}",
                a.Name, original, adjusted, icon, a.Trigger.Type, fallback);
        return data.IconFailed(fallback) ? 0u : fallback;
    }

    private void EvalTargetHp(Aura a, AuraState s, in Ctx c)
    {
        s.IconId = data.ActionIcon(a.Trigger.IconActionId);
        if (!c.HasTarget) return;
        s.Active = c.TargetHpPct < a.Trigger.HpThresholdPct;
        s.Progress = Math.Clamp(c.TargetHpPct / 100f, 0f, 1f);
        s.Label = $"{c.TargetHpPct:0}%";
    }

    private void EvalTargetCast(Aura a, AuraState s, in Ctx c)
    {
        if (!c.HasTarget || !c.TargetCasting) { s.IconId = data.ActionIcon(a.Trigger.Id); return; }
        if (a.Trigger.Id != 0 && c.CastId != a.Trigger.Id) { s.IconId = data.ActionIcon(a.Trigger.Id); return; }

        s.Active = true;
        s.IconId = data.ActionIcon(c.CastId);
        if (targets.Target is IBattleChara bc)
        {
            s.Duration = bc.TotalCastTime;
            s.Remaining = Math.Max(0f, bc.TotalCastTime - bc.CurrentCastTime);
            s.Progress = s.Duration > 0 ? Math.Clamp(s.Remaining / s.Duration, 0f, 1f) : 0f;
        }
    }

    private void EvalStatus(Aura a, AuraState s, in Ctx c, bool onTarget)
    {
        var t = a.Trigger;
        // Resolve before owner / active checks, including WhenInactive and absent targets.
        s.IconId = StatusIcon(t);

        IBattleChara? owner = onTarget ? targets.Target as IBattleChara : c.Player;
        if (owner == null || t.Id == 0) return;

        foreach (var st in owner.StatusList)
        {
            if (st.StatusId != t.Id) continue;
            if (onTarget && t.OnlyOwnStatus && st.SourceId != c.Player.EntityId) continue;
            if (t.ParamFilter >= 0 && st.Param != t.ParamFilter) continue;

            s.Active = true;
            var sample = ReadStatus(st, 0);
            s.Status = sample;
            s.Remaining = sample.Seconds;
            s.Stacks = st.Param & 0xFF;   // stack count lives in the low byte of Param
            // Remember the largest remaining time seen as the "full" duration for sweeps / bars.
            s.Duration = s.Remaining;
            s.Progress = 1f;
            if (s.Remaining > 0f) NoteDuration(a.Id, s);
            break;
        }
    }

    private uint StatusIcon(TriggerConfig t) => data.StatusIcon(t.Id);

    // Tracks the peak remaining time per aura so progress = remaining / peak.
    private readonly Dictionary<Guid, float> peaks = new();
    private void NoteDuration(Guid id, AuraState s)
    {
        peaks.TryGetValue(id, out var peak);
        if (s.Remaining > peak || s.Remaining <= 0.05f) peak = s.Remaining;  // new application resets
        peaks[id] = peak;
        s.Duration = peak;
        s.Progress = peak > 0 ? Math.Clamp(s.Remaining / peak, 0f, 1f) : 1f;
    }

    private void EvalGauge(Aura a, AuraState s, in Ctx c)
    {
        s.IconId = data.ActionIcon(a.Trigger.IconActionId);
        var def = FindGauge(a.Trigger.GaugeKey);
        s.IsFlag = def?.Kind == GaugeKind.Flag;
        if (def == null || def.JobId != c.JobId || !TryReadGauge(def, out var v)) return;

        s.Progress = def.Max > 0 ? Math.Clamp(v / def.Max, 0f, 1f) : 0f;
        if (def.Kind == GaugeKind.Timer)
        {
            s.Remaining = v;             // Preserve the gauge direction (e.g. Addersgall counts up).
            s.Duration = def.Max;
        }
        else
        {
            s.Stacks = (int)MathF.Round(v);
            s.StackBadge = true;
            s.Label = s.Stacks.ToString();
        }

        s.Active = a.Trigger.GaugeComparison == Comparison.AtLeast
            ? v >= a.Trigger.GaugeThreshold
            : v <= a.Trigger.GaugeThreshold;
    }

    // ---------------------------------------------------------------------------------
    //  Ready / triggered edge: sound + effect timestamp
    // ---------------------------------------------------------------------------------

    internal static bool UnexpectedRestore(AuraState s, float now) =>
        s.Primed && s.ActionId != 0 && s.ActionId == s.PreviousActionId && s.MaxCharges == s.PrevMaxCharges
        && s.Charges > s.PrevCharges && (s.Charges > s.PrevCharges + 1 ||
            s.PrevRemaining > Math.Clamp(now - s.LastSample, 0f, 2f) + 0.5f);

    internal static bool UpdateCooldown(TriggerConfig t, AuraState s, float now, bool suppress = false)
    {
        if (s.ActionId == 0 || s.MaxCharges < 1)
        {
            s.ClearHistory();
            return false;
        }

        bool alerts = t.EarlyHighlight || t.ShowWhen == ShowWhen.NearReadyAlert;
        float lead = Math.Clamp(t.LeadSeconds, 0f, 60f);
        float hold = Math.Clamp(t.HoldSeconds, 0f, 60f);
        if (s.PreviousActionId != s.ActionId || s.PrevMaxCharges != s.MaxCharges)
            s.ClearHistory();

        // Reject bulk restores and jumps to ready well before the previous timer was due.
        var dt = now - s.LastSample;
        var gained = s.Primed && s.Charges > s.PrevCharges;
        var natural = gained && s.Charges == s.PrevCharges + 1 && s.PrevRemaining > 0f
            && dt >= 0f && dt <= 2f && s.PrevRemaining <= dt + 0.12f;
        var spent = s.Primed && s.Charges < s.PrevCharges;
        var restarted = s.Primed && s.Charges == s.PrevCharges && s.Remaining > s.PrevRemaining + 0.12f;
        // Spending a spare charge can leave the current recharge timer running.
        // Cancel the hold, but don't replay the burst for the same timer.
        if (spent) s.ReadyUntil = 0f;
        if (restarted || (spent && (!s.InLead || s.Remaining > s.PrevRemaining + 0.12f)) || (gained && !natural))
        {
            s.ReadyUntil = 0f;
            s.InLead = false;
            s.TriggerTime = -1000f;
        }

        if (suppress)
        {
            s.ReadyUntil = 0f;
            s.TriggerTime = -1000f;
            s.InLead = false;
        }
        var ready = !suppress && natural && (!alerts || t.EveryCharge || s.PrevCharges == 0);
        var wasEarly = s.InLead;
        var near = !suppress && alerts && s.Charges < s.MaxCharges && (t.EveryCharge || s.Charges == 0)
            && s.Remaining > 0f && s.Remaining <= lead;
        if (!alerts) s.ReadyUntil = 0f;
        else if (ready) s.ReadyUntil = now + hold;

        // A charge gained while the next one is already near starts a new window.
        // Do not restart the same burst at zero. WhenInactive couldn't show it earlier.
        if ((s.Primed && near && (!wasEarly || gained)) ||
            (ready && (!wasEarly || t.ShowWhen == ShowWhen.WhenInactive)))
            s.TriggerTime = now;
        s.InLead = near;
        s.CooldownAlert = near || (hold > 0f && s.ReadyUntil > 0f && now <= s.ReadyUntil);
        s.PreviousActionId = s.ActionId;
        s.PrevMaxCharges = s.MaxCharges;
        s.PrevRemaining = s.Remaining;
        s.PrevCharges = s.Charges;
        s.LastSample = now;
        s.Primed = true;
        return ready;
    }

    private static bool CheckTriggerEdge(Aura a, AuraState s, TriggerConfig rules, float now, bool suppress)
    {
        bool fired;
        if (a.Trigger.Type == TriggerType.ActionCooldown)
        {
            fired = UpdateCooldown(rules, s, now, suppress);
            if (rules.ShowWhen == ShowWhen.NearReadyAlert && s.CooldownAlert && !s.InLead)
            {
                // During the hold show the recovered charge, not the next long recharge.
                // UpdateCooldown has already saved the actual timer for the next tick.
                s.Label = Loc.T("alert.ready");
                s.Remaining = 0f;
                s.Progress = 1f;
            }
        }
        else
        {
            fired = s.Primed && s.Active && !s.PrevActive;
            s.PrevActive = s.Active;
            s.Primed = true;
            if (fired) s.TriggerTime = now;
        }
        return fired;
    }

    // ---------------------------------------------------------------------------------
    //  Highlight conditions
    // ---------------------------------------------------------------------------------
    private bool EvalHighlight(Aura a, AuraState s, HighlightConfig h, in Ctx c)
    {
        if (h.Conditions.Count == 0) return false;

        foreach (var cond in h.Conditions)
        {
            var ok = cond.Kind switch
            {
                HighlightKind.RemainingBelow => s.Active && s.Remaining > 0f && s.Remaining < cond.Value,
                HighlightKind.ChargesAtMax   => s.MaxCharges > 1 && s.Charges >= s.MaxCharges,
                HighlightKind.TargetHpBelow  => c.HasTarget && c.TargetHpPct < cond.Value,
                HighlightKind.ActionUsable   => IsUsable(cond.SpellId != 0 ? cond.SpellId : a.Trigger.Id, in c, s),
                HighlightKind.TargetCasting  => c.TargetCasting && (cond.SpellId == 0 || c.CastId == cond.SpellId),
                HighlightKind.StacksAtLeast  => s.Stacks >= cond.Value,
                _ => false,
            };
            if (h.MatchAll && !ok) return false;
            if (!h.MatchAll && ok) return true;
        }
        return h.MatchAll;   // AND: all passed. OR: none passed.
    }

    private bool IsUsable(uint actionId, in Ctx c, AuraState s)
    {
        if (actionId == 0) return false;
        var am = ActionManager.Instance();
        if (am == null) return false;
        var id = am->GetAdjustedActionId(actionId);
        return am->GetActionStatus(ActionType.Action, id, c.HasTarget ? c.TargetId : 0xE0000000UL) == 0;
    }

    // ---------------------------------------------------------------------------------
    //  Unlock / test mode: every enabled aura with animated dummy values
    // ---------------------------------------------------------------------------------
    private void FillDummy(Aura a, AuraState s, float now, AuraGroup? group)
    {
        const float cycle = 10f;
        // Every 4 s flip "ready/active" and replay the ready effects, so flash / pop / dimming can be previewed.
        var step = (int)(now / 4f);
        var phase = (step & 1) == 0;
        if (step != s.DummyCycle) { s.DummyCycle = step; s.TriggerTime = now; }

        s.SetVisible(true, now);
        s.Active = phase;
        s.Duration = cycle;
        s.Remaining = cycle - now % cycle;
        s.Progress = s.Remaining / cycle;
        s.Stacks = 3; s.StackBadge = true;
        s.MaxCharges = 2;
        s.Charges = phase ? 1 : 0;
        s.Usable = true;
        s.IconId = a.Trigger.Type switch
        {
            TriggerType.ActionCooldown => CooldownIcon(a, a.Trigger.Id),
            TriggerType.TargetCast => data.ActionIcon(a.Trigger.Id),
            TriggerType.TargetDebuff or TriggerType.PlayerStatus => StatusIcon(a.Trigger),
            _ => data.ActionIcon(a.Trigger.IconActionId),
        };
        if (a.Trigger.Type is TriggerType.TargetHp) s.Label = $"{s.Progress * 100:0}%";
        if (a.Trigger.Type == TriggerType.JobGauge && FindGauge(a.Trigger.GaugeKey)?.Kind == GaugeKind.Flag)
        {
            s.IsFlag = true;
            s.Stacks = phase ? 1 : 0;
            s.Label = s.Stacks.ToString();
            s.Remaining = 0;
            s.Progress = s.Stacks;
        }
        var rules = group?.Rules ?? a.Trigger;
        s.CooldownAlert = a.Trigger.Type == TriggerType.ActionCooldown
            && (rules.EarlyHighlight || rules.ShowWhen == ShowWhen.NearReadyAlert) && phase;
        s.Highlight = s.CooldownAlert || ((group?.Highlight ?? a.Highlight).Enabled && (int)(now / 3f) % 2 == 0);
    }
}
