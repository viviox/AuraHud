using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace AuraHud;

public enum RaidEvent { None, StartsUsing, Ability, GainsEffect, Dialogue, Cancel, Combat, Reset, Unresolved, EventObject }
public enum RaidIcon { None, Action, Status }

public sealed class RaidNode
{
    // Local to one timeline. Unlike the timeline GUID this key survives a new export.
    public string Key = "", Name = "", Phase = "P1", Original = "", Phrase = "";
    public float Time, Duration, Before = 2.5f, After = 2.5f;
    public float? Jump;
    public bool Force, Hidden, Patched;
    public RaidEvent Kind;
    public uint[] Ids = [];

    [JsonIgnore] public bool NeedsAnchor => Kind == RaidEvent.Unresolved ||
        Kind == RaidEvent.Dialogue && string.IsNullOrWhiteSpace(Phrase) ||
        Kind is RaidEvent.Ability or RaidEvent.StartsUsing or RaidEvent.GainsEffect or RaidEvent.Cancel or RaidEvent.EventObject && Ids.Length == 0;

    internal RaidNode Project(float time, float? jump)
    {
        var copy = (RaidNode)MemberwiseClone();
        copy.Time = time;
        copy.Jump = jump;
        return copy;
    }

    private bool MatchesDialogue(string text)
    {
        if (Patched || !(Original.Contains("NpcYell") || Original.Contains("BattleTalk2")))
            return text.Contains(Phrase, StringComparison.OrdinalIgnoreCase);
        // The client may combine lines or insert whitespace when formatting a yell.
        static string Compact(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        var line = Compact(text);
        return Phrase.Split('|').Any(p => Compact(p) is { Length: > 0 } q &&
            line.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public bool Matches(RaidEvent type, uint id, string text) =>
        Kind == type && !NeedsAnchor && (type == RaidEvent.Dialogue
            ? MatchesDialogue(text)
            : id != 0 && Array.IndexOf(Ids, id) >= 0);
}

public sealed class RaidCue
{
    public Guid Id = Guid.NewGuid();
    public string NodeKey = "", Text = "";
    public float Time, Lead = 3;
    public bool Enabled = true, Center = true, Flash, LowFlash;
    public PartyRole Role;
    public uint Job, IconId;
    public RaidIcon Icon;
    public SoundConfig Sound = new();
    internal RaidCue Project(float time)
    {
        var copy = (RaidCue)MemberwiseClone();
        copy.Time = time;
        return copy;
    }

    public bool Allows(uint job, PartyRole role) => Enabled &&
        (Job != 0 ? job == Job : Role == PartyRole.Any || Role == role);
}

public sealed class RaidTimeline
{
    public Guid Id = Guid.NewGuid();
    public string Name = "", Source = "";
    [JsonProperty(Required = Required.Always)] public uint Territory = 968;
    public bool Enabled = true, Debug;
    public Vector2 Position = new(70, 250);
    public float Scale = 1, Opacity = .95f, Offset, Highlight = 5;
    public int Rows = 5;
    [JsonProperty(Required = Required.Always)] public List<RaidNode> Nodes = new();
    public List<RaidCue> Cues = new();

    // A local instance is always re-keyed on import. The base UUID is portable.
    public Guid BaseId;
    [JsonIgnore] public Guid Identity => BaseId == Guid.Empty ? Id : BaseId;
    public List<CalloutDoc> Plans = new();
    public bool ShowPlans = true, KeepCues;
    public string ActivePlanName = CalloutDoc.DefaultName;
    public string SelectedJob = "";
    public bool ReferenceCues;

    internal bool SameBase(RaidTimeline other) =>
        other.Identity == Identity && other.Territory == Territory && Nodes.Count == other.Nodes.Count &&
        Nodes.Zip(other.Nodes).All(pair =>
        {
            var (a, b) = pair;
            return a.Key == b.Key && a.Time == b.Time && a.Name == b.Name && a.Phase == b.Phase &&
                a.Kind == b.Kind && a.Ids.SequenceEqual(b.Ids) && a.Phrase == b.Phrase && a.Hidden == b.Hidden &&
                a.Duration == b.Duration && a.Before == b.Before && a.After == b.After &&
                a.Jump == b.Jump && a.Force == b.Force;
        });

    internal bool IsActive(CalloutDoc doc) => doc.Matches(this) && doc.NameKey() == ActivePlanName;
    internal CalloutDoc? FindPlan(string name, string job) =>
        Plans.Find(p => p.NameKey() == name && p.job == job);

    internal void SelectPlan(string name, string job)
    {
        ActivePlanName = name;
        SelectedJob = job;
    }

    internal void RestoreSelection()
    {
        // An explicitly selected blank default is valid even if only named jobs have been imported.
        if (Plans.Count > 0 && !Plans.Exists(IsActive) &&
            (ActivePlanName != CalloutDoc.DefaultName || string.IsNullOrEmpty(SelectedJob)))
            ActivePlanName = Plans[0].NameKey();
        if (Plans.Count == 0) ActivePlanName = CalloutDoc.DefaultName;
        if (SelectedJob is not { Length: 3 } || !SelectedJob.All(char.IsAsciiLetterUpper)) SelectedJob = "";
    }

    public bool Covers(string key, string job, bool ignore)
    {
        if (KeepCues || !ShowPlans || key.Length == 0) return false;
        foreach (var plan in Plans)
            if (IsActive(plan) && (ignore || plan.job == "ALL" || plan.job == job))
                foreach (var item in plan.items)
                    if (item.k == key) return true;
        return false;
    }


    internal RaidTimeline Project(List<RaidNode> nodes, List<RaidCue> cues)
    {
        var copy = (RaidTimeline)MemberwiseClone();
        copy.Nodes = nodes;
        copy.Cues = cues;
        copy.byKey = null;
        copy.indexed = null;
        return copy;
    }

    private Dictionary<string, RaidNode>? byKey;
    private List<RaidNode>? indexed;
    public RaidNode? Find(string key)
    {
        if (indexed != Nodes || byKey == null || byKey.Count != Nodes.Count)
        {
            byKey = Nodes.ToDictionary(n => n.Key);
            indexed = Nodes;
        }
        return byKey.GetValueOrDefault(key);
    }
    public float? Due(RaidCue cue) => (cue.NodeKey.Length == 0 ? cue.Time : Find(cue.NodeKey)?.Time) - cue.Lead;

    // Updating the base chart never imports another player's cues or layout.
    public void ReplaceBase(RaidTimeline next)
    {
        if (Territory != next.Territory) throw new InvalidDataException();
        if (Plans.Count > 0 && Identity != next.Identity) throw new InvalidDataException("tid");
        var incoming = next.Nodes.ToDictionary(n => n.Key);
        var counts = next.Nodes.GroupBy(n => n.Key.Split('#')[0]).ToDictionary(g => g.Key, g => g.Count());
        foreach (var group in Nodes.GroupBy(n => n.Key.Split('#')[0]))
        {
            bool ambiguous = group.Count() != counts.GetValueOrDefault(group.Key);
            foreach (var old in group)
            {
                if (!incoming.TryGetValue(old.Key, out var node)) continue;
                if (ambiguous && group.Key.StartsWith("txt-", StringComparison.Ordinal))
                {
                    // A repeated anchor has been added/removed. Don't silently move a callout to another hit.
                    foreach (var cue in Cues.Where(c => c.NodeKey == old.Key)) cue.NodeKey = "?" + old.Key;
                    continue;
                }
                if (!old.Patched) continue;
                node.Kind = old.Kind;
                node.Ids = old.Ids;
                node.Phrase = old.Phrase;
                node.Patched = true;
            }
        }
        BaseId = next.Identity;
        Nodes = next.Nodes;
        Source = next.Source;
    }

    internal void PrepareImport()
    {
        if (Territory == 0 || Nodes == null || Cues == null || Nodes.Count > 10000 || Cues.Count > 2000)
            throw new InvalidDataException();
        if (!LocalAccess.Visible(this)) throw new InvalidDataException();
        if (LocalAccess.Practice(this)) Enabled = false;
        BaseId = Identity;
        Id = Guid.NewGuid();
        Plans ??= new();
        var jobs = new HashSet<(string, string)>();
        foreach (var plan in Plans)
        {
            if (plan == null || !jobs.Add((plan.NameKey(), plan.job))) throw new InvalidDataException();
        }
        Name ??= "";
        Source ??= "";
        Rows = Math.Clamp(Rows, 1, 15);
        static float Valid(float v, float low = 0, float high = 1000000) =>
            float.IsFinite(v) && v >= low && v <= high ? v : throw new InvalidDataException();
        Valid(Scale, .5f, 3); Valid(Opacity, .1f, 1); Valid(Offset, -120, 120); Valid(Highlight, 0, 60);
        Valid(Position.X, -100000, 100000); Valid(Position.Y, -100000, 100000);
        var keys = new HashSet<string>();
        foreach (var n in Nodes)
        {
            if (n == null || string.IsNullOrWhiteSpace(n.Key) || !keys.Add(n.Key) ||
                n.Ids == null || n.Ids.Length > 256 || !Enum.IsDefined(n.Kind)) throw new InvalidDataException();
            n.Name ??= ""; n.Phase ??= ""; n.Original ??= ""; n.Phrase ??= "";
            Valid(n.Time); Valid(n.Duration); Valid(n.Before); Valid(n.After);
            if (n.Jump.HasValue) Valid(n.Jump.Value);
        }
        Nodes = Nodes.OrderBy(n => n.Time).ToList();
        foreach (var plan in Plans) plan.Validate(this, false);
        RestoreSelection();
        foreach (var c in Cues)
        {
            if (c == null || !Enum.IsDefined(c.Role) || !Enum.IsDefined(c.Icon)) throw new InvalidDataException();
            c.Id = Guid.NewGuid();
            c.NodeKey ??= ""; c.Text ??= "";
            Valid(c.Time); Valid(c.Lead, -120, 120);
            c.Sound = AuraIO.ImportedSound(c.Sound);
            if (!Enum.IsDefined(c.Sound.Source) || c.Sound.GameSoundId > 9999) c.Sound.Source = SoundSource.None;
            Valid(c.Sound.MinInterval, 0, 60);
        }
    }
}

internal static class RaidIO
{
    internal static void CheckSize(string input)
    {
        if (Encoding.UTF8.GetByteCount(input) > AuraIO.MaxDecompressedBytes) throw new InvalidDataException("4 MiB");
    }

    public static string Export(RaidTimeline chart)
    {
        if (!LocalAccess.Visible(chart)) throw new InvalidDataException();
        var portable = Newtonsoft.Json.Linq.JObject.FromObject(chart, JsonSerializer.Create(AuraIO.ShareSettings));
        portable["Id"] = chart.Identity;
        portable.Remove(nameof(chart.BaseId));
        var result = portable.ToString(Formatting.None);
        CheckSize(result);
        return result;
    }

    public static RaidTimeline Import(string input)
    {
        CheckSize(input);
        var chart = JsonConvert.DeserializeObject<RaidTimeline>(input, new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None, MaxDepth = 32, MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
        });
        if (chart == null || chart.Id == Guid.Empty) throw new InvalidDataException();
        chart.BaseId = chart.Id;
        chart.PrepareImport();
        return chart;
    }
}

// Parse a bounded, declarative subset. Never execute regular expressions from an imported file.
internal static class RaidParser
{
    private const string Seconds = @"\d+(?::\d+)?(?:\.\d+)?";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Line = new("^(" + Seconds + ")\\s+(?:(label)\\s+)?\"((?:[^\"\\\\]|\\\\.)*)\"(.*)$", Opt);
    private static readonly Regex Phase = new(@"^#+\s*phase\s+([\w.]+)", Opt);
    private static readonly Regex Hide = new("^hideall\\s+\"([^\"]+)\"", Opt);
    private static readonly Regex Window = new(@"\bwindow\s+([\d.]+)(?:\s*,\s*([\d.]+))?", Opt);
    private static readonly Regex Duration = new(@"\bduration\s+([\d.]+)", Opt);
    private static readonly Regex Jump = new("\\b(forcejump|jump)\\s+(?:\"([^\"]+)\"|(" + Seconds + "))", Opt);
    private static readonly Regex Event = new(@"\b(StartsUsing|Ability|GainsEffect|NetworkCancelAbility|InCombat|ActorControl|NpcYell|GameLog)\b", Opt);
    private static readonly Regex Field = new("""\b(?:id|effectId)["']?\s*:\s*(\[(?:"[^"]+"|'[^']+'|[\s,])*\]|"[^"]+"|'[^']+'|[a-f0-9]+)""", Opt);
    private static readonly Regex Quoted = new("""["']([^"']+)["']""", Opt);
    private static readonly Regex Legacy = new(@"(?:^|[/^])(14|15|16|1A):[^:]*:[^:]*:([A-F0-9]{2,8}):", Opt);
    private static readonly Regex Class = new(@"^([a-f0-9]*)\[([a-f0-9]+)\]([a-f0-9]*)$", Opt);
    private static float Num(string text)
    {
        int colon = text.IndexOf(':');
        return colon < 0 ? float.Parse(text, CultureInfo.InvariantCulture) : Num(text[..colon]) * 60 + Num(text[(colon + 1)..]);
    }

    private static IEnumerable<uint> Expand(string token)
    {
        token = token.Trim('"', '\'').TrimStart('^').TrimEnd('$').Replace("(?:", "").Trim('(', ')');
        foreach (var part in token.Split('|'))
        {
            var group = Class.Match(part);
            var options = group.Success ? group.Groups[2].Value.Select(c => group.Groups[1].Value + c + group.Groups[3].Value) : [part];
            foreach (string value in options)
                if (uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id != 0)
                    yield return id;
        }
    }

    private static void Anchor(RaidNode n, string args)
    {
        var kind = Event.Match(args);
        var field = Field.Match(args);
        var legacy = Legacy.Match(args);
        var type = kind.Value.ToLowerInvariant();
        if (legacy.Success) type = legacy.Groups[1].Value switch { "14" => "startsusing", "1A" => "gainseffect", _ => "ability" };
        n.Kind = type switch
        {
            "startsusing" => RaidEvent.StartsUsing, "ability" => RaidEvent.Ability,
            "gainseffect" => RaidEvent.GainsEffect, "networkcancelability" => RaidEvent.Cancel,
            "incombat" when args.Contains("\"1\"") => RaidEvent.Combat,
            "actorcontrol" when args.Contains("4000000F") => RaidEvent.Reset,
            _ => RaidEvent.Unresolved,
        };
        if (n.Kind is RaidEvent.Combat or RaidEvent.Reset) return;
        if (field.Success)
        {
            string value = field.Groups[1].Value;
            var tokens = value.StartsWith('[') ? Quoted.Matches(value).Select(m => m.Groups[1].Value) : [value];
            n.Ids = tokens.SelectMany(Expand).Distinct().Take(257).ToArray();
        }
        else if (legacy.Success) n.Ids = Expand(legacy.Groups[2].Value).ToArray();
        if (n.NeedsAnchor) n.Kind = RaidEvent.Unresolved;
    }

    public static RaidTimeline Parse(string text, uint territory, string name)
    {
        RaidIO.CheckSize(text);
        var chart = new RaidTimeline { Territory = territory, Name = name };
        var hide = new HashSet<string>();
        var labels = new Dictionary<string, float>();
        var pending = new List<(RaidNode Node, string Label)>();
        var counts = new Dictionary<string, int>();
        string phase = "P1";
        int lineNo = 0;
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 8192) throw new InvalidDataException($"L{lineNo}");
            if (line.StartsWith('#'))
            {
                var match = Phase.Match(line);
                if (match.Success) phase = "P" + (match.Groups[1].Value.ToLowerInvariant() switch
                {
                    "one" => "1", "two" => "2", "three" => "3", "four" => "4", "five" => "5",
                    var p => p.TrimEnd('.'),
                });
                continue;
            }
            if (Hide.Match(line) is { Success: true } h) { hide.Add(h.Groups[1].Value); continue; }
            var row = Line.Match(line);
            if (!row.Success)
            {
                if (char.IsDigit(line[0])) throw new InvalidDataException($"L{lineNo}");
                continue;
            }
            float time = Num(row.Groups[1].Value);
            string title = row.Groups[3].Value.Replace("\\\"", "\"");
            if (row.Groups[2].Success) { labels.Add(title, time); continue; }
            var node = new RaidNode { Time = time, Name = title, Phase = phase };
            var args = row.Groups[4].Value.Split('#')[0].Trim();
            if (Duration.Match(args) is { Success: true } dur) node.Duration = Num(dur.Groups[1].Value);
            if (Window.Match(args) is { Success: true } w)
            {
                if (w.Groups[2].Success) { node.Before = Num(w.Groups[1].Value); node.After = Num(w.Groups[2].Value); }
                else node.Before = node.After = Num(w.Groups[1].Value) / 2;
            }
            if (Jump.Match(args) is { Success: true } j)
            {
                node.Force = j.Groups[1].Value.Equals("forcejump", StringComparison.OrdinalIgnoreCase);
                if (j.Groups[2].Success) pending.Add((node, j.Groups[2].Value));
                else node.Jump = Num(j.Groups[3].Value);
            }
            if (args.Contains('{') || args.Contains("sync", StringComparison.OrdinalIgnoreCase))
            {
                Anchor(node, args);
                if (node.NeedsAnchor) node.Original = raw.Trim();
            }
            string identity = phase + ":" + (node.Ids.Length > 0 ? node.Kind + ":" + string.Join(',', node.Ids) : title);
            var prefix = "txt-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
            counts[prefix] = counts.GetValueOrDefault(prefix) + 1;
            node.Key = prefix + "#" + counts[prefix];
            chart.Nodes.Add(node);
        }
        foreach (var pair in pending) pair.Node.Jump = labels[pair.Label];
        if (chart.Nodes.Count == 0) throw new InvalidDataException();
        foreach (var n in chart.Nodes) n.Hidden = hide.Contains(n.Name);
        chart.PrepareImport();
        chart.BaseId = Guid.Empty;
        return chart;
    }
}
