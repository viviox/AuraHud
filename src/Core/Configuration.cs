using System.IO.Compression;
using System.Numerics;
using System.Text;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace AuraHud;

// =====================================================================================
//  Enums
// =====================================================================================

public enum LanguageSetting { Auto, English, ChineseSimplified }

public enum TriggerType
{
    ActionCooldown,   // recast / charges / usable
    TargetHp,         // target HP% below threshold (execute range)
    TargetCast,       // target is casting (optionally a specific action)
    TargetDebuff,     // status on target (optionally only ours)
    PlayerStatus,     // status on local player (buff / mechanic debuff, with Param)
    JobGauge,         // job gauge value condition
}

/// <summary>Whether the aura is shown while its trigger is active, inactive, or always.</summary>
public enum ShowWhen { Always, WhenActive, WhenInactive, NearReadyAlert }

public enum Comparison { AtLeast, AtMost }
public enum DisplayMode { Icon, Bar }
public enum SweepStyle { None, Radial, Vertical }
public enum GroupDirection { Horizontal, Vertical }
public enum GroupSort { Fixed, FirstShown, Remaining }
public enum CombatRequirement { Any, InCombat, OutOfCombat }
public enum DutyRequirement { Any, InDuty, OutOfDuty }
public enum PvpRequirement { Any = 0, PvEOnly = 1, PvPOnly = 2 }

public enum GlowStyle
{
    None,
    MarchingAnts,     // pixel border with travelling dashes
    OrbitingSparks,   // AutoCast-style dots circling the border
    SoftHalo,         // layered, breathing outer glow
    FlashBurst,       // expanding ring / flash that plays when the aura becomes ready
}

public enum SoundSource { None, Game, File }

public enum HighlightKind
{
    RemainingBelow,   // trigger timer < Value seconds
    ChargesAtMax,     // cooldown with >1 charges is full (about to overcap)
    TargetHpBelow,    // target HP% < Value
    ActionUsable,     // action SpellId (0 = trigger's action) can be used right now (incl. range)
    TargetCasting,    // target is casting SpellId (0 = anything)
    StacksAtLeast,    // stacks / gauge value >= Value
}

// =====================================================================================
//  Data models (public FIELDS on purpose: lets ImGui code use `ref aura.Display.IconSize`
//  and Newtonsoft serialises them without extra attributes)
// =====================================================================================

public sealed class TriggerConfig
{
    public TriggerType Type = TriggerType.ActionCooldown;

    /// <summary>Action ID (cooldown / cast) or Status ID (buff / debuff).</summary>
    public uint Id;

    /// <summary>Action whose icon is shown for TargetHp / JobGauge triggers.</summary>
    public uint IconActionId;

    public ShowWhen ShowWhen = ShowWhen.Always;

    // Existing visibility modes opt in. NearReadyAlert always enables the window.
    public bool EarlyHighlight;
    public float LeadSeconds = 3f;
    public float HoldSeconds = 3f;
    public bool EveryCharge;

    /// <summary>TargetDebuff: only count statuses applied by the local player.</summary>
    public bool OnlyOwnStatus = true;

    /// <summary>Status.Param must equal this value; -1 = ignore. Useful for raid mechanic markers.</summary>
    public int ParamFilter = -1;

    public float HpThresholdPct = 20f;

    public string GaugeKey = "";
    public Comparison GaugeComparison = Comparison.AtLeast;
    public int GaugeThreshold = 50;
}

public sealed class HighlightCondition
{
    public HighlightKind Kind = HighlightKind.RemainingBelow;
    public float Value = 3f;
    public uint SpellId;
}

public sealed class HighlightConfig
{
    // --- Condition-driven highlight (glow styles other than FlashBurst, pulse and tint need this) ---
    public bool Enabled;
    /// <summary>true = every condition must hold (AND); false = any (OR).</summary>
    public bool MatchAll;
    public List<HighlightCondition> Conditions = new();

    // --- Glow ---
    public GlowStyle Style = GlowStyle.MarchingAnts;
    public Vector4 GlowColor = new(1f, 0.85f, 0.2f, 1f);     // primary
    public Vector4 GlowColor2 = new(1f, 0.45f, 0.1f, 1f);    // secondary
    public float GlowThickness = 2f;
    public float GlowSpeed = 40f;                             // style-specific "animation speed"

    /// <summary>FlashBurst: how long the expanding ring / flash lasts (seconds).</summary>
    public float FlashDuration = 0.6f;

    // --- Ready pop / scale bounce (plays on the ready / triggered edge, independent of conditions) ---
    public bool ReadyPop;
    public float PopScale = 1.35f;
    public float PopDuration = 0.4f;

    // --- Continuous effects while highlighted ---
    public bool Pulse;
    public float PulseAmount = 0.12f;
    public float PulseSpeed = 1.5f;    // Hz

    public bool Tint;
    public Vector4 TintColor = new(1f, 0.2f, 0.2f, 0.35f);

    /// <summary>Older configs stored a bool "Glow". Map "off" to Style.None on load; never written back.</summary>
    [JsonProperty("Glow")]
    private bool LegacyGlow { set { if (!value) Style = GlowStyle.None; } }
}

public sealed class SoundConfig
{
    public bool VisibleOnly;
    public SoundSource Source = SoundSource.None;
    /// <summary>Game UI sound effect id (FFXIV "SE" 1-16 are the common ones).</summary>
    public uint GameSoundId = 1;
    /// <summary>Absolute path to a local .wav file.</summary>
    public string FilePath = "";
    /// <summary>Minimum seconds between two plays of this aura's sound.</summary>
    public float MinInterval = 0.5f;
}

public sealed class DisplayConfig
{
    public DisplayMode Mode = DisplayMode.Icon;
    public IconAspect Aspect = IconAspect.Fit;
    public bool ShowFlagValue;

    // Icon mode
    public float IconSize = 48f;
    public SweepStyle Sweep = SweepStyle.Radial;

    // Bar mode
    public float BarWidth = 220f;
    public float BarHeight = 26f;
    public Vector4 BarColor = new(0.25f, 0.75f, 0.35f, 1f);
    public bool ShowIcon = true;
    public bool ShowName = true;

    // Shared
    public bool ShowTimer = true;
    public bool ShowStacks = true;
    public bool ShowBorder = true;
    public float TextScale = 1f;
    public float TimerTextScale = 1f;       // countdown text multiplier (on top of TextScale)
    public float StackTextScale = 1f;       // stack / charge badge multiplier (on top of TextScale)

    // Inactive / on-cooldown styling
    public bool DimWhenInactive;
    public float InactiveBrightness = 0.45f;
    public float InactiveDesaturate = 0.5f;
}

public sealed class LoadConditions
{
    /// <summary>ClassJob row IDs. Empty = every job.</summary>
    public List<uint> ClassJobIds = new();
    public CombatRequirement Combat = CombatRequirement.Any;
    public DutyRequirement Duty = DutyRequirement.Any;
    public PvpRequirement Area = PvpRequirement.Any;
}

public sealed class AuraGroup
{
    public Guid Id = Guid.NewGuid();
    public string Name = "Group";
    public Vector2 Position = new(600, 600);
    public GroupDirection Direction = GroupDirection.Horizontal;
    public GroupSort Sort = GroupSort.Fixed;
    public float Spacing = 4f;
    public bool Reverse;
    public float TransitionSeconds = 0.12f;
    public bool ManageMembers;
    // Any inherits each member's area, even in a managed group.
    public PvpRequirement Area = PvpRequirement.Any;
    // Only the visibility and cooldown fields are shared. Trigger identity stays on the aura.
    public TriggerConfig Rules = new() { ShowWhen = ShowWhen.NearReadyAlert, EarlyHighlight = true };
    public DisplayConfig Display = new();
    public HighlightConfig Highlight = new();
    public bool OverrideSound;
    public SoundConfig Sound = new() { VisibleOnly = true };

    public void MakeReadyQueue()
    {
        ManageMembers = true;
        Direction = GroupDirection.Vertical;
        Sort = GroupSort.FirstShown;
        Reverse = false;
        Spacing = 6f;
        Rules.ShowWhen = ShowWhen.NearReadyAlert;
        Rules.EarlyHighlight = true;
        Rules.LeadSeconds = Rules.HoldSeconds = 3f;
        Rules.EveryCharge = false;
        Highlight.Style = GlowStyle.MarchingAnts;
        Highlight.ReadyPop = true;
        Highlight.PopScale = 1.15f;
    }
}

public sealed class Aura
{
    public IconSource IconSource;
    public uint ReplacementId;
    public StatusHover Hover = new();
    public Guid Id = Guid.NewGuid();
    public string Name = "New Aura";
    public bool Enabled = true;
    public TriggerConfig Trigger = new();
    public DisplayConfig Display = new();
    public HighlightConfig Highlight = new();
    public LoadConditions Load = new();
    public SoundConfig Sound = new();
    public Guid? GroupId;
    /// <summary>Screen position (only used when the aura is not in a group).</summary>
    public Vector2 Position = new(600, 500);
}

// =====================================================================================
//  Root configuration
// =====================================================================================

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled = true;
    public LanguageSetting Language = LanguageSetting.Auto;

    /// <summary>Edit mode: snap positions and sizes to <see cref="GridSize"/> pixels.</summary>
    public bool SnapToGrid;
    public float GridSize = 10f;
    public float DefaultLeadSeconds = 3f;
    public float DefaultHoldSeconds = 3f;
    public bool DefaultEveryCharge;
    public List<Aura> Auras = new();
    public List<AuraGroup> Groups = new();
    public List<StatusBarConfig> StatusBars = new();
    public List<PartyAlertConfig> PartyAlerts = new();
    public SamuraiConfig Samurai = new();
    public PvpConfig Pvp = new();
    public CardSettings Cards = new();
    public List<RaidTimeline> Timelines = new();
    public Guid SelectedTimelineId;
    [JsonIgnore] public Guid? SelectedParty;
    [JsonIgnore] public Guid? SelectedBar;

    /// <summary>Unlock / test mode. Intentionally not persisted.</summary>
    [JsonIgnore] public bool Unlocked;

    // Selection shared between the on-screen editor and the config window (not persisted).
    [JsonIgnore] public Guid? SelectedAura;
    [JsonIgnore] public Guid? SelectedGroup;
    /// <summary>Set by the overlay when a click on screen should switch the config tab (0 = auras, 1 = groups).</summary>
    [JsonIgnore] public int RequestedTab = -1;

    [NonSerialized] private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        pluginInterface = pi;
        (Pvp ??= new()).Normalize();
    }
    public void Save() => pluginInterface?.SavePluginConfig(this);

    public void ApplyCooldownDefaults(TriggerConfig trigger)
    {
        trigger.LeadSeconds = DefaultLeadSeconds;
        trigger.HoldSeconds = DefaultHoldSeconds;
        trigger.EveryCharge = DefaultEveryCharge;
    }

    public AuraGroup? FindGroup(Guid? id)
    {
        if (id is null) return null;
        for (var i = 0; i < Groups.Count; i++)
            if (Groups[i].Id == id.Value) return Groups[i];
        return null;
    }

    public AuraGroup? ManagedGroup(Aura a) =>
        FindGroup(a.GroupId) is { ManageMembers: true } g ? g : null;
}

// =====================================================================================
//  Import / export  ("AH1:" + Base64(Deflate(JSON)))
// =====================================================================================

public static class AuraIO
{
    private const string Prefix = "AH1:";
    public const int MaxDecompressedBytes = 4 * 1024 * 1024; // guard against zip bombs

    // Clipboard sharing must not expose local file paths. Normal plugin saves still need them.
    private sealed class ShareResolver : DefaultContractResolver
    {
        protected override JsonProperty CreateProperty(System.Reflection.MemberInfo member, MemberSerialization serialization)
        {
            var property = base.CreateProperty(member, serialization);
            if (member.DeclaringType == typeof(SoundConfig) && member.Name == nameof(SoundConfig.FilePath))
                property.Ignored = true;
            return property;
        }
    }

    internal static readonly JsonSerializerSettings ShareSettings = new()
    {
        TypeNameHandling = TypeNameHandling.None,
        ContractResolver = new ShareResolver(),
    };

    public sealed class Preferences
    {
        public SamuraiConfig? Samurai;
        public PvpConfig? Pvp;
        public bool Enabled = true;
        public LanguageSetting Language;
        public bool SnapToGrid;
        public float GridSize = 10f;
        public float DefaultLeadSeconds = 3f;
        public float DefaultHoldSeconds = 3f;
        public bool DefaultEveryCharge;
    }

    public sealed class Bundle
    {
        public Guid SelectedTimelineId;
        public List<RaidTimeline> Timelines = new();
        public List<StatusBarConfig> StatusBars = new();
        public List<PartyAlertConfig> PartyAlerts = new();
        public List<Aura> Auras = new();
        public List<AuraGroup> Groups = new();
        public Preferences? Settings;

        public void AppendTo(Configuration target)
        {
            // An empty workspace can restore a whole backup. Sharing into an existing
            // layout must not switch the user's language or disable their overlay.
            if (target.Auras.Count == 0 && target.Groups.Count == 0 && target.StatusBars.Count == 0 &&
                target.PartyAlerts.Count == 0 && target.Timelines.Count == 0 && Settings is { } s)
            {
                target.SelectedTimelineId = SelectedTimelineId;
                target.Enabled = s.Enabled;
                target.Language = s.Language;
                target.SnapToGrid = s.SnapToGrid;
                target.GridSize = s.GridSize;
                target.DefaultLeadSeconds = s.DefaultLeadSeconds;
                target.DefaultHoldSeconds = s.DefaultHoldSeconds;
                target.DefaultEveryCharge = s.DefaultEveryCharge;
                if (s.Samurai != null) target.Samurai = s.Samurai;
                if (s.Pvp != null) target.Pvp = s.Pvp;
            }
            target.Groups.AddRange(Groups);
            target.Auras.AddRange(Auras);
            target.StatusBars.AddRange(StatusBars);
            target.PartyAlerts.AddRange(PartyAlerts);
            foreach (var chart in Timelines.Where(LocalAccess.Visible))
            {
                if (LocalAccess.Practice(chart)) chart.Enabled = false;
                if (target.Timelines.Exists(t => t.Enabled && t.Territory == chart.Territory)) chart.Enabled = false;
                target.Timelines.Add(chart);
            }
        }
    }

    public static string Export(Configuration cfg, IEnumerable<Aura>? auras = null) =>
        Export(cfg, auras, out _);

    public static string Export(Configuration cfg, IEnumerable<Aura>? auras, out int bytes)
    {
        var full = auras == null || ReferenceEquals(auras, cfg.Auras);
        var bundle = new Bundle { Auras = (auras ?? cfg.Auras).ToList() };
        if (full)
        {
            bundle.Groups.AddRange(cfg.Groups); // includes empty groups in their saved order
            bundle.StatusBars.AddRange(cfg.StatusBars);
            bundle.PartyAlerts.AddRange(cfg.PartyAlerts);
            bundle.Timelines.AddRange(cfg.Timelines.Where(LocalAccess.Visible));
            if (bundle.Timelines.Exists(t => t.Id == cfg.SelectedTimelineId))
                bundle.SelectedTimelineId = cfg.SelectedTimelineId;
            bundle.Settings = new Preferences
            {
                Samurai = cfg.Samurai,
                Pvp = cfg.Pvp,
                Enabled = cfg.Enabled, Language = cfg.Language,
                SnapToGrid = cfg.SnapToGrid, GridSize = cfg.GridSize,
                DefaultLeadSeconds = cfg.DefaultLeadSeconds, DefaultHoldSeconds = cfg.DefaultHoldSeconds,
                DefaultEveryCharge = cfg.DefaultEveryCharge,
            };
        }
        else
        {
            var groupIds = bundle.Auras.Where(a => a.GroupId.HasValue).Select(a => a.GroupId!.Value).ToHashSet();
            bundle.Groups.AddRange(cfg.Groups.Where(g => groupIds.Contains(g.Id)));
        }

        var raw = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(bundle, ShareSettings));
        bytes = raw.Length;
        if (bytes > MaxDecompressedBytes) throw new InvalidDataException("Export data too large.");
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(raw, 0, raw.Length);
        return Prefix + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Parses an export string. All IDs are regenerated so imports never collide.</summary>
    public static bool TryImport(string text, out Bundle? bundle, out string error)
    {
        bundle = null; error = "";
        try
        {
            text = text.Trim();
            if (!text.StartsWith(Prefix, StringComparison.Ordinal)) { error = "Not an AuraHud string."; return false; }

            using var input = new MemoryStream(Convert.FromBase64String(text[Prefix.Length..]));
            using var ds = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buf = new byte[8192];
            int n;
            while ((n = ds.Read(buf, 0, buf.Length)) > 0)
            {
                output.Write(buf, 0, n);
                if (output.Length > MaxDecompressedBytes) { error = "Import data too large."; return false; }
            }

            var raw = Encoding.UTF8.GetString(output.ToArray());
            using var envelope = System.Text.Json.JsonDocument.Parse(raw);
            if (envelope.RootElement.TryGetProperty("tid", out _) || envelope.RootElement.TryGetProperty("items", out _))
            { error = "Use Raid Monitors for AH1 callouts."; return false; }
            bundle = JsonConvert.DeserializeObject<Bundle>(raw,
                new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None });
            if (bundle?.Groups is null || bundle.Auras is null) { error = "Invalid import."; return false; }

            var map = new Dictionary<Guid, Guid>();
            bundle.Timelines ??= new();
            bundle.Timelines.RemoveAll(t => !LocalAccess.Visible(t));
            var selectedId = bundle.SelectedTimelineId;
            var selected = bundle.Timelines.Find(t => t.Id == selectedId);
            foreach (var chart in bundle.Timelines) chart.PrepareImport();
            bundle.SelectedTimelineId = selected?.Id ?? Guid.Empty;
            if (bundle.Settings?.Pvp is { } pvp)
            {
                pvp.Normalize();
                pvp.AlertSound = ImportedSound(pvp.AlertSound);
            }
            if (bundle.Settings?.Samurai is { } samurai)
            {
                samurai.LethalSound = ImportedSound(samurai.LethalSound);
                samurai.KuzushiSound = ImportedSound(samurai.KuzushiSound);
            }
            bundle.PartyAlerts ??= new();
            foreach (var panel in bundle.PartyAlerts)
            {
                panel.Id = Guid.NewGuid();
                panel.Hover ??= new();
                panel.Sound = ImportedSound(panel.Sound);
                panel.Sound.VisibleOnly = true;
                panel.Rules ??= new();
                panel.Rules.RemoveAll(r => r == null || r.StatusId == 0 || !Enum.IsDefined(r.Tier) || !Enum.IsDefined(r.Role));
                panel.VulnerabilityWords ??= "";
                panel.VulnerabilityExclude ??= "";
                panel.DamageWords ??= "";
                panel.DamageExclude ??= "";
            }
            bundle.StatusBars ??= new();
            foreach (var bar in bundle.StatusBars)
            {
                bar.Id = Guid.NewGuid();
                bar.Hover ??= new();
                bar.Blacklist ??= new();
                bar.Whitelist ??= new();
            }
            foreach (var g in bundle.Groups)
            {
                var old = g.Id;
                g.Id = Guid.NewGuid();
                if (!map.TryAdd(old, g.Id)) { error = "Duplicate group ID."; return false; }
                g.Rules ??= new TriggerConfig { ShowWhen = ShowWhen.NearReadyAlert, EarlyHighlight = true };
                g.Display ??= new DisplayConfig();
                g.Highlight ??= new HighlightConfig();
                g.Highlight.Conditions ??= new();
                g.Sound = ImportedSound(g.Sound);
            }
            foreach (var a in bundle.Auras)
            {
                a.Id = Guid.NewGuid();
                a.Hover ??= new();
                a.Trigger ??= new();
                a.Display ??= new();
                a.Load ??= new();
                a.Load.ClassJobIds ??= new();
                a.Highlight ??= new();
                a.Highlight.Conditions ??= new();
                a.Sound = ImportedSound(a.Sound);
                // Layout is the subsequence of Auras sharing GroupId. Never reorder this list.
                a.GroupId = a.GroupId.HasValue && map.TryGetValue(a.GroupId.Value, out var ng) ? ng : null;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static SoundConfig ImportedSound(SoundConfig? sound)
    {
        sound ??= new SoundConfig();
        sound.FilePath = "";
        if (sound.Source == SoundSource.File) sound.Source = SoundSource.None;
        return sound;
    }

    public static Aura Clone(Aura a)
    {
        var copy = JsonConvert.DeserializeObject<Aura>(JsonConvert.SerializeObject(a))!;
        copy.Id = Guid.NewGuid();
        copy.Position += new Vector2(16, 16);
        return copy;
    }
}

/// <summary>Snapshot the exact IDs presented in the confirmation dialog, including overlapping selections.</summary>
public sealed class RemovalPlan
{
    public readonly HashSet<Guid> Groups;
    public readonly HashSet<Guid> Auras;
    public readonly HashSet<Guid> OtherMembers;
    public readonly HashSet<Guid> Bars;

    public RemovalPlan(Configuration cfg, IEnumerable<Guid> auras, IEnumerable<Guid> groups, IEnumerable<Guid> bars)
    {
        Groups = groups.Intersect(cfg.Groups.Select(g => g.Id)).ToHashSet();
        Auras = auras.Intersect(cfg.Auras.Select(a => a.Id)).ToHashSet();
        Bars = bars.Intersect(cfg.StatusBars.Select(b => b.Id)).ToHashSet();
        OtherMembers = cfg.Auras.Where(a => a.GroupId is Guid id && Groups.Contains(id) && !Auras.Contains(a.Id))
            .Select(a => a.Id).ToHashSet();
    }

    public void Apply(Configuration cfg, bool includeMembers)
    {
        cfg.Groups.RemoveAll(g => Groups.Contains(g.Id));
        cfg.Auras.RemoveAll(a => Auras.Contains(a.Id) || includeMembers && OtherMembers.Contains(a.Id));
        cfg.StatusBars.RemoveAll(b => Bars.Contains(b.Id));
        foreach (var a in cfg.Auras)
            if (a.GroupId is Guid id && Groups.Contains(id)) a.GroupId = null;
        if (cfg.SelectedAura is Guid aId && !cfg.Auras.Exists(a => a.Id == aId)) cfg.SelectedAura = null;
        if (cfg.SelectedGroup is Guid gId && Groups.Contains(gId)) cfg.SelectedGroup = null;
        if (cfg.SelectedBar is Guid bId && Bars.Contains(bId)) cfg.SelectedBar = null;
    }
}
