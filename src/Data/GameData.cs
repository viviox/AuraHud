using System.Reflection;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using LAction = Lumina.Excel.Sheets.Action;
using LGeneralAction = Lumina.Excel.Sheets.GeneralAction;
using LClassJob = Lumina.Excel.Sheets.ClassJob;
using LClassJobCategory = Lumina.Excel.Sheets.ClassJobCategory;
using LStatus = Lumina.Excel.Sheets.Status;

namespace AuraHud;

/// <param name="Category">ClassJobCategory row id (0 = none). Used for job filtering.</param>
public readonly record struct GameEntry(uint Id, string Name, uint Icon, uint Category = 0,
    bool General = false, bool Shared = false, string Alias = "", bool PvP = false, bool Special = false);

public enum PresetKind { Cooldown, SelfBuff, TargetDebuff }

/// <summary>A preset after Lumina validation: real ID, real client-language name, real icon.</summary>
public readonly record struct ResolvedPreset(PresetKind Kind, uint Id, string Name, uint Icon);

/// <summary>
/// Cached access to Lumina sheets and game icons.
/// Per-id lookups are memoised, the searchable indices (plus the ClassJobCategory -> jobs map and the
/// per-ID tables used for preset resolution) are built once on a worker thread, and icon textures are
/// kept as <see cref="ISharedImmediateTexture"/> references. Names are returned in the game client's language.
/// </summary>
public sealed partial class GameData
{
    /// <summary>Categories covering more jobs than this (e.g. "All Classes") are not treated as job-specific.</summary>
    private const int JobSpecificMax = 24;
    private const byte GcdCooldownGroup = 58;

    private readonly IDataManager dataManager;
    private readonly ITextureProvider textures;
    private readonly IPluginLog log;

    private readonly Dictionary<(uint, bool), ISharedImmediateTexture> iconCache = new();
    private readonly Dictionary<uint, (int Attempts, long Next)> failures = new();
    private readonly Dictionary<(uint, bool), long> pending = new();
    private readonly HashSet<uint> standardOnly = new();
    private const int MaxAttempts = 4;
    public const uint SprintId = 3; // PvE Action, not the GeneralAction row number.
    public const uint PvPSprintId = 29057;
    public static bool ValidActionIcon(uint id) => id is not (0 or 405);
    public bool IconFailed(uint id) => failures.TryGetValue(id, out var f) && f.Attempts >= MaxAttempts;
    private readonly Dictionary<uint, GameEntry> actionCache = new();
    private readonly Dictionary<uint, GameEntry> statusCache = new();

    // ClassJob data (built in the constructor on the framework thread).
    private readonly Dictionary<uint, string> classJobAbbr = new();
    private readonly Dictionary<uint, uint> jobParent = new();

    // Built on the worker thread, published through the volatile ActionIndex / StatusIndex writes (last).
    private Dictionary<uint, HashSet<uint>> categoryJobs = new();
    private Dictionary<uint, GameEntry> actionById = new();
    private Dictionary<uint, GameEntry> statusById = new();
    private Dictionary<uint, (ushort Recast, byte Group)> actionMeta = new();
    private readonly HashSet<(bool Action, uint Id)> missingPresets = new();
    private readonly HashSet<uint> fallbackJobs = new();
    private bool incompleteIndex;

    // UI-thread caches.
    private readonly Dictionary<uint, List<ResolvedPreset>> presetCache = new();
    private readonly Dictionary<uint, HashSet<uint>> presetStatusCache = new();

    /// <summary>Searchable actions from both modes. Preset selection remains PvE-only.</summary>
    public volatile IReadOnlyList<GameEntry>? ActionIndex;
    /// <summary>Searchable statuses. Null until the background build finishes.</summary>
    public volatile IReadOnlyList<GameEntry>? StatusIndex;

    public bool UsingFallback(uint job) => fallbackJobs.Contains(job);
    public bool IndexReady => ActionIndex != null && StatusIndex != null;

    public GameData(IDataManager dm, ITextureProvider tp, IPluginLog log)
    {
        dataManager = dm; textures = tp; this.log = log;

        foreach (var row in dm.GetExcelSheet<LClassJob>())
        {
            var abbr = row.Abbreviation.ExtractText();
            if (row.RowId == 0 || abbr.Length == 0) continue;
            classJobAbbr[row.RowId] = abbr;
            jobParent[row.RowId] = row.ClassJobParent.RowId;
        }
    }

    /// <summary>Kick off index building off the framework thread (safe for Lumina reads).</summary>
    public void BeginIndexing()
    {
        if (ActionIndex != null || StatusIndex != null || indexing) return;
        indexing = true;
        Task.Run(() =>
        {
            try { BuildIndex(); }
            catch (Exception ex) { log.Error(ex, "Failed to build search index."); }
            finally { indexing = false; }
        });
    }
    private volatile bool indexing;

    private void BuildIndex()
    {
        // ---- ClassJobCategory -> set of jobs. The sheet exposes one bool property per job abbreviation,
        //      so we read them by reflection (once) instead of hand-writing 40 accessors.
        var incomplete = false;
        var props = new List<(uint JobId, PropertyInfo Prop)>();
        foreach (var (id, abbr) in classJobAbbr)
        {
            var p = typeof(LClassJobCategory).GetProperty(abbr);
            if (p != null && p.PropertyType == typeof(bool)) props.Add((id, p));
        }
        var cats = new Dictionary<uint, HashSet<uint>>();
        var broad = new HashSet<uint>();
        try
        {
            foreach (var row in dataManager.GetExcelSheet<LClassJobCategory>())
            {
                object boxed = row;
                var set = new HashSet<uint>();
                foreach (var (id, p) in props)
                    if (p.GetValue(boxed) is true) set.Add(id);
                if (set.Count > 0 && set.Count <= JobSpecificMax) cats[row.RowId] = set;
                if (set.Count > JobSpecificMax) broad.Add(row.RowId);
            }
        }
        catch (Exception ex)
        {
            incomplete = true;
            log.Warning(ex, "AuraHud: incomplete ClassJobCategory sheet. Keeping available rows.");
        }

        // GeneralAction IDs are not Action IDs. Only expose rows with a real linked Action.
        var general = new Dictionary<uint, (string Name, uint Icon)>();
        try
        {
            foreach (var ga in dataManager.GetExcelSheet<LGeneralAction>())
            {
                var id = ga.Action.RowId;
                var name = ga.Name.ExtractText().Trim();
                if (LocalAccess.Active && (Probe(name) || id == SprintId))
                    log.Information("AuraHud GeneralAction ID={0} Name={1} IconId={2} ActionId={3}", ga.RowId, name, ga.Icon, id);
                if (id != 0 && name.Length != 0) general.TryAdd(id, (name, (uint)Math.Max(0, ga.Icon)));
            }
        }
        catch (Exception ex) { log.Warning(ex, "GeneralAction unavailable. Falling back to the PvE Action sheet."); }

        var actions = new List<GameEntry>();
        // Some verified PvE transformations (e.g. Umbral Draw) cannot be assigned to a hotbar.
        // Restrict the exception to the curated IDs. Never open the picker to all NPC actions.
        var curated = JobData.RolePresets.Values.Concat(JobData.ByAbbr.Values)
            .SelectMany(set => set.Cooldowns).ToHashSet();
        var aById = new Dictionary<uint, GameEntry>();
        var meta = new Dictionary<uint, (ushort, byte)>();
        try
        {
            foreach (var row in dataManager.GetExcelSheet<LAction>())
            {
                var name = row.Name.ExtractText().Trim();
                var category = row.ClassJobCategory.RowId;
                if (LocalAccess.Active && (Probe(name) || row.RowId == SprintId))
                    log.Information("AuraHud Action ID={0} Name={1} IconId={2} IsPlayerAction={3} IsPvP={4} ClassJobCategory={5}",
                        row.RowId, name, row.Icon, row.IsPlayerAction, row.IsPvP, category);
                var common = general.TryGetValue(row.RowId, out var ga) || row.RowId == SprintId;
                // Keep PvP follow-ups and special actions even when they aren't assignable to a hotbar.
                if (row.RowId == 0 || (!row.IsPvP && !row.IsPlayerAction && !common && !curated.Contains(row.RowId))) continue;
                var icon = ValidActionIcon(row.Icon) ? (uint)row.Icon : ga.Icon;
                if (string.IsNullOrEmpty(name)) name = ga.Name ?? "";
                if (!ValidActionIcon(icon) || name is "" or "?" or "？" or "???") continue;
                var e = new GameEntry(row.RowId, name, icon, category, common,
                    common || broad.Contains(category) || row.IsRoleAction || (row.IsPvP && row.RowId == PvPSprintId),
                    ga.Name ?? "", row.IsPvP,
                    !common && (!row.IsPlayerAction || category == 0));
                actions.Add(e);
                aById[row.RowId] = e;
                meta[row.RowId] = ((ushort)row.Recast100ms, (byte)row.CooldownGroup);
            }
        }
        catch (Exception ex)
        {
            incomplete = true;
            log.Warning(ex, "AuraHud: incomplete Action sheet. Keeping available rows.");
        }

        // ---- Statuses
        var statuses = new List<GameEntry>();
        var sById = new Dictionary<uint, GameEntry>();
        try
        {
            foreach (var row in dataManager.GetExcelSheet<LStatus>())
            {
                if (!ValidActionIcon(row.Icon)) continue;
                var name = row.Name.ExtractText();
                if (name.Length == 0) continue;
                var e = new GameEntry(row.RowId, name, row.Icon, row.ClassJobCategory.RowId);
                statuses.Add(e);
                sById[row.RowId] = e;
            }
        }
        catch (Exception ex)
        {
            incomplete = true;
            log.Warning(ex, "AuraHud: incomplete Status sheet. Keeping available rows.");
        }

        categoryJobs = cats;
        actionById = aById; statusById = sById; actionMeta = meta;
        incompleteIndex = incomplete;

        // Volatile writes last: readers that see a non-null index also see everything above.
        StatusIndex = statuses;
        ActionIndex = actions;
    }

    private static bool Probe(string name) => name is "冲刺" or "前冲刺" or "疾跑" or "Sprint" or "Lance Barrage";

    // =================================================================================
    //  Job matching
    // =================================================================================

    /// <summary>Does a ClassJobCategory include this job (or the base class it upgrades from)?</summary>
    public bool MatchesJob(uint category, uint jobId)
    {
        if (category == 0 || jobId == 0 || !categoryJobs.TryGetValue(category, out var set)) return false;
        return set.Contains(jobId) || (jobParent.TryGetValue(jobId, out var p) && p != jobId && set.Contains(p));
    }

    public bool PickerMatch(GameEntry e, uint job, bool includeShared)
    {
        if (e.Shared && !includeShared) return false;
        if (job == 0 || e.General || (e.PvP && e.Id == PvPSprintId)) return true;
        if (e.Shared && !categoryJobs.ContainsKey(e.Category)) return true;
        return MatchesJob(e.Category, job);
    }

    /// <summary>Status IDs of the curated presets for a job (used to widen the status job filter).</summary>
    public HashSet<uint> PresetStatusIds(uint jobId)
    {
        if (presetStatusCache.TryGetValue(jobId, out var cached)) return cached;
        var set = new HashSet<uint>();
        var presets = GetPresets(jobId);
        if (presets == null) return set;                 // index not ready yet; do not cache
        foreach (var p in presets)
            if (p.Kind != PresetKind.Cooldown) set.Add(p.Id);
        return presetStatusCache[jobId] = set;
    }

    // =================================================================================
    //  Presets
    // =================================================================================

    // Use typed row IDs only. A status shares neither its action ID nor necessarily its name.
    public IReadOnlyList<ResolvedPreset>? GetPresets(uint jobId)
    {
        if (!IndexReady) return null;
        if (presetCache.TryGetValue(jobId, out var cached)) return cached;

        var list = new List<ResolvedPreset>();
        var seen = new HashSet<(PresetKind, uint)>();
        if (JobData.Find(jobId) is { } job)
        {
            void Append(PresetSet set)
            {
                foreach (var id in set.Cooldowns) AddPreset(list, seen, PresetKind.Cooldown, id);
                foreach (var id in set.SelfBuffs) AddPreset(list, seen, PresetKind.SelfBuff, id);
                foreach (var id in set.TargetDebuffs) AddPreset(list, seen, PresetKind.TargetDebuff, id);
            }

            if (JobData.RolePresets.TryGetValue(job.Role, out var role)) Append(role);
            var roleCount = list.Count;
            if (JobData.ByAbbr.TryGetValue(job.Abbr, out var specific)) Append(specific);
            if (incompleteIndex || list.Count == roleCount)
            {
                fallbackJobs.Add(jobId);
                BuildFallback(list, seen, jobId);
            }
        }
        return presetCache[jobId] = list;
    }

    private void AddPreset(List<ResolvedPreset> list, HashSet<(PresetKind, uint)> seen, PresetKind kind, uint id)
    {
        var action = kind == PresetKind.Cooldown;
        var table = action ? actionById : statusById;
        if (!table.TryGetValue(id, out var e) || e.PvP || !ValidActionIcon(e.Icon) || string.IsNullOrWhiteSpace(e.Name))
        {
            if (missingPresets.Add((action, id)))
                log.Warning("AuraHud: skipped missing or invalid PvE preset {0} #{1} (icon {2}).",
                    action ? "Action" : "Status", id, e.Icon);
            return;
        }
        if (seen.Add((kind, id))) list.Add(new ResolvedPreset(kind, id, e.Name, e.Icon));
    }

    private void BuildFallback(List<ResolvedPreset> list, HashSet<(PresetKind, uint)> seen, uint jobId)
    {
        var cooldowns = new List<GameEntry>();
        foreach (var e in ActionIndex!)
        {
            if (e.PvP || !MatchesJob(e.Category, jobId)) continue;
            if (!actionMeta.TryGetValue(e.Id, out var m)) continue;
            if (m.Group == GcdCooldownGroup || m.Recast < 250) continue;     // skip GCDs and cooldowns < 25 s
            cooldowns.Add(e);
            if (cooldowns.Count >= 20) break;
        }
        foreach (var e in cooldowns) AddPreset(list, seen, PresetKind.Cooldown, e.Id);

        var byName = new Dictionary<string, uint>();
        foreach (var s in StatusIndex!) byName.TryAdd(s.Name, s.Id);
        foreach (var e in cooldowns)
            if (byName.TryGetValue(e.Name, out var sid)) AddPreset(list, seen, PresetKind.SelfBuff, sid);
    }

    // =================================================================================
    //  Per-id lookups & icons
    // =================================================================================
    public GameEntry Action(uint id)
    {
        if (IndexReady && actionById.TryGetValue(id, out var indexed)) return indexed;
        if (actionCache.TryGetValue(id, out var e)) return e;
        e = dataManager.GetExcelSheet<LAction>().TryGetRow(id, out var r)
            ? new GameEntry(id, r.Name.ExtractText(), r.Icon, PvP: r.IsPvP)
            : new GameEntry(id, "", 0);
        return actionCache[id] = e;
    }

    public GameEntry Status(uint id)
    {
        if (statusCache.TryGetValue(id, out var e)) return e;
        if (IndexReady && statusById.TryGetValue(id, out e)) return statusCache[id] = e;
        e = dataManager.GetExcelSheet<LStatus>().TryGetRow(id, out var r)
            ? new GameEntry(id, r.Name.ExtractText(), r.Icon)
            : new GameEntry(id, "", 0);
        if (e.Icon != 0) statusCache[id] = e;
        return e;
    }

    public uint ActionIcon(uint id)
    {
        var icon = id == 0 ? 0u : Action(id).Icon;
        return ValidActionIcon(icon) ? icon : 0;
    }
    public uint StatusIcon(uint id) => id == 0 ? 0 : StatusDetails(id).Icon;

#if AURAHUD_ADMIN
    private string? samuraiRows;
    internal string SamuraiSheetRows()
    {
        if (!LocalAccess.Active) return "";
        if (samuraiRows != null) return samuraiRows;
        try
        {
            // Bypass selector filters and aliases. Show the installed client's own sheet rows.
            string ActionRow(uint id) => dataManager.GetExcelSheet<LAction>().TryGetRow(id, out var a)
                ? $"Action {id}  {a.Name.ExtractText()}  PvP={a.IsPvP}  ClassJob={a.ClassJob.RowId}"
                : $"Action {id}  —";
            string StatusRow(uint id) => dataManager.GetExcelSheet<LStatus>().TryGetRow(id, out var s)
                ? $"Status {id}  {s.Name.ExtractText()}  Icon={s.Icon}" : $"Status {id}  —";
            var job = dataManager.GetExcelSheet<LClassJob>().TryGetRow(SamuraiTracker.Job, out var j)
                ? j.Abbreviation.ExtractText() : "—";
            return samuraiRows = string.Join("\n", $"ClassJob {SamuraiTracker.Job}  {job}",
                ActionRow(SamuraiTracker.ChitenAction), ActionRow(SamuraiTracker.Zantetsuken),
                StatusRow(SamuraiTracker.Chiten), StatusRow(SamuraiTracker.Kuzushi));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Unable to read Samurai diagnostic rows");
            return samuraiRows = "Lumina  —";
        }
    }

#endif
    internal string RaidDutyName(uint id)
    {
        try
        {
            if (dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().TryGetRow(id, out var area)
                && area.ContentFinderCondition.ValueNullable is { } duty)
                return duty.Name.ExtractText();
        }
        catch (Exception ex) { log.Warning(ex, "Could not resolve timeline territory {Territory}", id); }
        return "—";
    }

    private readonly Dictionary<uint, string> territoryNames = new();
    internal string TerritoryName(uint id)
    {
        if (territoryNames.TryGetValue(id, out var name)) return name;
        try
        {
            if (dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().TryGetRow(id, out var row))
                return territoryNames[id] = row.PlaceName.Value.Name.ExtractText();
        }
        catch (Exception ex) { log.Warning(ex, "Could not read TerritoryType {0}", id); }
        return territoryNames[id] = "";
    }

    private readonly Dictionary<uint, StatusInfo> details = new();

    public StatusInfo StatusDetails(uint id)
    {
        if (details.TryGetValue(id, out var info)) return info;
        try
        {
            if (dataManager.GetExcelSheet<LStatus>().TryGetRow(id, out var row))
            {
                var description = "";
                try
                {
                    // Lumina converts newline macros and skips formatting payloads.
                    description = StatusText.Plain(row.Description);
                }
                catch (Exception ex) { log.Warning(ex, "Could not extract Status {0} description", id); }
                return details[id] = new(id, row.Name.ExtractText(), ValidActionIcon(row.Icon) ? row.Icon : 0,
                    row.StatusCategory, row.CanDispel, row.MaxStacks, description, row.IsPermanent, id == 48 || row.IsFcBuff);
            }
        }
        catch (Exception ex) { log.Warning(ex, "Could not read Status {0}", id); }
        return details[id] = new(id, $"#{id}", 0, 0, false, 0, "");
    }

    /// <summary>All icons are cosmetic. A replacement never changes the monitored action/status.</summary>
    public uint ResolveIcon(Aura aura, uint observed = 0)
    {
        var t = aura.Trigger;
        var icon = aura.IconSource switch
        {
            IconSource.Action => ActionIcon(aura.ReplacementId),
            IconSource.Status => StatusIcon(aura.ReplacementId),
            _ => 0u,
        };
        if (ValidActionIcon(icon) && !IconFailed(icon)) return icon;
        if (ValidActionIcon(observed) && !IconFailed(observed)) return observed;
        if (t.Type == TriggerType.JobGauge && t.IconActionId != 0)
        {
            var legacy = ActionIcon(t.IconActionId);
            if (ValidActionIcon(legacy) && !IconFailed(legacy)) return legacy;
        }
        return t.Type switch
        {
            TriggerType.ActionCooldown or TriggerType.TargetCast => ActionIcon(t.Id),
            TriggerType.PlayerStatus or TriggerType.TargetDebuff => StatusIcon(t.Id),
            TriggerType.JobGauge => GaugeIcons.Lookup(t.GaugeKey),
            _ => ActionIcon(t.IconActionId),
        };
    }

    /// <summary>Returns the loaded icon, or null while it is still loading / missing.</summary>
    public IDalamudTextureWrap? GetIcon(uint iconId)
    {
        if (!ValidActionIcon(iconId)) return null;
        var now = Environment.TickCount64;
        if (failures.TryGetValue(iconId, out var f) && (f.Attempts >= MaxAttempts || now < f.Next)) return null;
        // Cache only shared handles. A null wrap with no error is still loading;
        // poll again next frame. Try the other resolution on a missing/failed asset.
        for (var i = standardOnly.Contains(iconId) ? 1 : 0; i < 2; ++i)
        {
            var hiRes = i == 0;
            if (!iconCache.TryGetValue((iconId, hiRes), out var tex))
            {
                if (!textures.TryGetFromGameIcon(new GameIconLookup(iconId, hiRes: hiRes), out tex))
                {
                    if (hiRes) standardOnly.Add(iconId);
                    continue;
                }
                iconCache[(iconId, hiRes)] = tex;
            }
            if (tex.TryGetWrap(out var wrap, out var error))
            {
                failures.Remove(iconId);
                pending.Remove((iconId, hiRes));
                return wrap;
            }
            if (error == null)
            {
                pending.TryAdd((iconId, hiRes), now);
                if (now - pending[(iconId, hiRes)] < 5000) return null;
            }
            pending.Remove((iconId, hiRes));
            if (hiRes) standardOnly.Add(iconId);
            iconCache.Remove((iconId, hiRes));
        }
        standardOnly.Remove(iconId);
        failures[iconId] = (f.Attempts + 1, now + (500L << f.Attempts));
        if (f.Attempts + 1 == MaxAttempts)
            log.Warning("AuraHud: game icon {0} unavailable in both resolutions.", iconId);
        return null;
    }
}
