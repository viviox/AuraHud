using System.Numerics;

namespace AuraHud;

public enum PartyRole { Any, Tank, Healer, Dps }
public enum PartyTier { Ignore, T1, T2 }
public enum PartyStyle { Compact, Icons }
internal enum PartyReason { Matched, Unclassified, Blocked, Crowd, Permanent, Role, Self, Stacks, Limit, Inactive }

public sealed class PartyRule
{
    public uint StatusId;
    public uint Territory; // 0 = all territories for this panel
    public PartyTier Tier;
    public PartyRole Role;
}

public sealed class PartyAlertConfig
{
    public Guid Id = Guid.NewGuid();
    public string Name = "Party";
    public bool Enabled = true;
    public PvpRequirement Area = PvpRequirement.PvEOnly;
    public CombatRequirement Combat;
    public DutyRequirement Duty;
    public bool Tanks = true, Healers = true, Dps = true, IncludeSelf = true;
    public bool Dispel = true, Emergency = true, Vulnerability = true, Damage;
    public string VulnerabilityWords = "易伤,受伤加重,Vulnerability";
    public string VulnerabilityExclude = "抗性降低,指定,Resistance Down,Marked for";
    public string DamageWords = "出血,中毒,治疗效果降低,治疗魔法效果降低,Bleeding,Poison,HP Recovery Down,Healing Magic Down";
    public string DamageExclude = "指定,Marked for";
    public int VulnerabilityStacks = 1, DamageStacks = 1;
    public int SuppressAt = 4, Limit = 5;
    public bool HidePermanent = true;
    public List<PartyRule> Rules = new();
    public PartyStyle Style;
    public Vector2 Position = new(480, 320);
    public float Size = 36, Spacing = 4, Transition = .12f;
    public bool GrowUp, ShowName, WarnT2;
    public bool Flash = true;
    public StatusHover Hover = new();
    public SoundConfig Sound = new() { VisibleOnly = true };

    public static PartyAlertConfig TankPreset() => new()
    {
        Healers = false, Dps = false, Dispel = false, Emergency = false,
    };

    public void SetRule(uint id, uint territory, PartyTier tier, PartyRole role = PartyRole.Any)
    {
        if (id == 0) return;
        Rules.RemoveAll(r => r.StatusId == id && r.Territory == territory);
        Rules.Add(new() { StatusId = id, Territory = territory, Tier = tier,
            Role = tier == PartyTier.Ignore ? PartyRole.Any : role });
    }

    // Split without allocations while evaluating up to eight party members.
    private static bool Matches(string text, string words)
    {
        var rest = words.AsSpan();
        while (!rest.IsEmpty)
        {
            int end = rest.IndexOfAny(",，;；\n");
            var word = (end < 0 ? rest : rest[..end]).Trim();
            if (!word.IsEmpty && text.AsSpan().Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            if (end < 0) break;
            rest = rest[(end + 1)..];
        }
        return false;
    }

    public bool Loaded(bool pvp, bool combat, bool duty) =>
        Enabled && (Area == PvpRequirement.Any || pvp == (Area == PvpRequirement.PvPOnly)) &&
        (Combat == CombatRequirement.Any || combat == (Combat == CombatRequirement.InCombat)) &&
        (Duty == DutyRequirement.Any || duty == (Duty == DutyRequirement.InDuty));

    internal PartyVerdict Judge(in PartyHit hit, int count)
    {
        var status = hit.Sample;
        var info = status.Info;
        if (info.Category != 2) return new(PartyReason.Unclassified);
        if (!IncludeSelf && hit.Member.Self) return new(PartyReason.Self);
        if (!(hit.Member.Role switch { PartyRole.Tank => Tanks, PartyRole.Healer => Healers, PartyRole.Dps => Dps, _ => false }))
            return new(PartyReason.Role);

        PartyRule? allow = null;
        foreach (var r in Rules)
        {
            if (r.StatusId != info.Id || r.Territory != 0 && r.Territory != hit.Territory) continue;
            if (r.Tier == PartyTier.Ignore) return new(PartyReason.Blocked);
            if (allow == null || r.Territory != 0) allow = r;
        }
        if (HidePermanent && status.Permanent) return new(PartyReason.Permanent);
        if (SuppressAt > 0 && count >= SuppressAt) return new(PartyReason.Crowd);
        if (allow != null)
        {
            if (allow.Role != PartyRole.Any && allow.Role != hit.Member.Role) return new(PartyReason.Role);
            return new(PartyReason.Matched, allow.Tier);
        }
        // xivapi/ffxiv-datamining csv/en/Status.csv: Walking Dead and full-heal Doom only.
        if (Dispel && info.Dispellable || Emergency && info.Id is 811 or 1769 or 5473)
            return new(PartyReason.Matched, PartyTier.T1);
        bool vuln = Vulnerability && Matches(info.Name, VulnerabilityWords) && !Matches(info.Name, VulnerabilityExclude);
        bool dot = Damage && Matches(info.Name, DamageWords) && !Matches(info.Name, DamageExclude);
        if (vuln && status.Stacks >= VulnerabilityStacks || dot && status.Stacks >= DamageStacks)
            return new(PartyReason.Matched, PartyTier.T2);
        return new(vuln || dot ? PartyReason.Stacks : PartyReason.Unclassified);
    }
}

internal readonly record struct PartyVerdict(PartyReason Reason, PartyTier Tier = PartyTier.Ignore);
internal readonly record struct PartyMemberInfo(uint Entity, PartyRole Role, string Label, string Job, string Nick, bool Self)
{
    // ClassJob.Role: tanks 1, melee 2, ranged/casters 3, healers 4.
    public static PartyRole FromRow(byte role) => role switch
    {
        1 => PartyRole.Tank, 2 or 3 => PartyRole.Dps, 4 => PartyRole.Healer, _ => PartyRole.Any,
    };

    public static bool Available(uint entity, uint? objectEntity, uint hp, uint memberHp, uint area, uint memberArea) =>
        entity is not (0 or 0xE0000000) && objectEntity == entity && hp > 0 && memberHp > 0 &&
        (memberArea == 0 || memberArea == area);
}

internal readonly record struct PartyHit(PartyMemberInfo Member, StatusSample Sample, uint Territory)
{
    public (uint Entity, uint Id) Key => (Member.Entity, Sample.Info.Id);
}

// One entry per character and status, even when multiple casters applied it.
internal sealed class PartyFrame
{
    public readonly HashSet<uint> Members = new();
    public readonly List<PartyHit> Hits = new();
    public readonly Dictionary<uint, int> Counts = new();
    private readonly Dictionary<(uint, uint), int> indices = new();

    public void Clear()
    {
        Members.Clear();
        Hits.Clear();
        Counts.Clear();
        indices.Clear();
    }

    public void Add(in PartyHit hit)
    {
        if (hit.Sample.Info.Category != 2) return;
        if (indices.TryGetValue(hit.Key, out int i))
        {
            var old = Hits[i].Sample;
            if (hit.Sample.Stacks > old.Stacks ||
                hit.Sample.Stacks == old.Stacks && StatusSample.Shortest(hit.Sample, old) < 0) Hits[i] = hit;
            return;
        }
        indices.Add(hit.Key, Hits.Count);
        Hits.Add(hit);
        Counts[hit.Key.Id] = Counts.GetValueOrDefault(hit.Key.Id) + 1;
    }
}

internal readonly record struct PartyRow(PartyHit Hit, PartyTier Tier, float EdgeAt)
{
    public static int Compare(PartyRow a, PartyRow b)
    {
        int tier = ((int)a.Tier).CompareTo((int)b.Tier);
        if (tier != 0) return tier;
        int time = StatusSample.Shortest(a.Hit.Sample, b.Hit.Sample);
        return time != 0 ? time : a.Hit.Key.Id.CompareTo(b.Hit.Key.Id);
    }
}

// Track all applications, including temporarily suppressed or truncated ones.
// Changing a filter or freeing a slot cannot manufacture a new sound edge.
internal sealed class PartyPanelState
{
    public readonly List<PartyRow> Rows = new();
    private readonly HashSet<uint> members = new();
    private Dictionary<(uint, uint), (int Stacks, float Edge)> previous = new(), next = new();
    private bool primed;
    private float lastSound = -1000, attempted = -1000;
    public bool Loaded { get; private set; }

    public void Reset()
    {
        Rows.Clear();
        previous.Clear();
        members.Clear();
        Loaded = primed = false;
        lastSound = attempted = -1000;
    }

    public bool TryCue(PartyRow row, float now, float interval)
    {
        if (row.EdgeAt <= attempted || now - row.EdgeAt > .20f) return false;
        attempted = row.EdgeAt;
        if (now - lastSound < Math.Clamp(interval, 0, 10)) return false;
        lastSound = now;
        return true;
    }

    public void Evaluate(PartyAlertConfig panel, PartyFrame frame, float now, bool suppress)
    {
        Loaded = true;
        Rows.Clear();
        next.Clear();
        foreach (var hit in frame.Hits)
        {
            var verdict = panel.Judge(hit, frame.Counts[hit.Key.Id]);
            bool existed = previous.TryGetValue(hit.Key, out var old);
            bool edge = primed && !suppress && members.Contains(hit.Member.Entity) &&
                        (!existed || hit.Sample.Stacks > old.Stacks);
            float at = existed && !suppress ? old.Edge : -1000;
            next[hit.Key] = (hit.Sample.Stacks, -1000);
            if (verdict.Tier == PartyTier.Ignore) continue;
            if (edge && (verdict.Tier == PartyTier.T1 || panel.WarnT2)) at = now;
            var display = panel.ShowName ? hit : hit with { Member = hit.Member with { Nick = "" } };
            Rows.Add(new(display, verdict.Tier, at));
        }
        Rows.Sort(PartyRow.Compare);
        var limit = Math.Clamp(panel.Limit, 1, 24);
        if (Rows.Count > limit) Rows.RemoveRange(limit, Rows.Count - limit);
        foreach (var row in Rows) next[row.Hit.Key] = (row.Hit.Sample.Stacks, row.EdgeAt);
        (previous, next) = (next, previous);
        members.Clear();
        foreach (var entity in frame.Members) members.Add(entity);
        primed = true;
    }
}

internal sealed class PartyHistory
{
    internal sealed class Entry
    {
        public PartyHit Hit;
        public int Peak, Count;
        public long Last;
    }

    private readonly Dictionary<(uint Territory, uint Status), Entry> lookup = new();
    public readonly List<Entry> Items = new();
    private long tick;
    public bool IsCurrent(Entry entry) => entry.Last == tick;
    public void EndSample() => tick++;

    public void Clear()
    {
        lookup.Clear();
        Items.Clear();
    }

    public void Record(PartyFrame frame)
    {
        tick++;
        foreach (var h in frame.Hits)
        {
            var key = (h.Territory, h.Key.Id);
            if (!lookup.TryGetValue(key, out var entry))
            {
                if (Items.Count >= 200)
                {
                    // Prefer evicting an expired record. More than 200 distinct IDs in one
                    // scan must not cause continuous eviction and allocation on every poll.
                    int slot = Items.Count - 1;
                    for (int i = slot; i >= 0; i--)
                        if (Items[i].Last < Items[slot].Last) slot = i;
                    var oldest = Items[slot];
                    if (oldest.Last == tick) continue;
                    lookup.Remove((oldest.Hit.Territory, oldest.Hit.Key.Id));
                    Items.RemoveAt(slot);
                    entry = oldest;
                    entry.Peak = 0;
                }
                entry ??= new();
                lookup.Add(key, entry);
                Items.Insert(0, entry);
            }
            // Move a returning status once. Continuously present records must not shuffle
            // under the mouse while the healer is clicking an ignore button.
            else if (entry.Last < tick - 1)
            {
                Items.Remove(entry);
                Items.Insert(0, entry);
            }
            entry.Hit = h with { Member = h.Member with { Nick = "" } };
            entry.Count = frame.Counts[h.Key.Id];
            entry.Peak = Math.Max(entry.Peak, entry.Count);
            entry.Last = tick;
        }
    }
}
