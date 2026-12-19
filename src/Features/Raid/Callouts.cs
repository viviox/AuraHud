using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AuraHud;

// The wire names are also the field names used by the local Newtonsoft configuration.
public sealed class CalloutDoc
{
    public required int v;
    public required Guid tid;
    public required uint ter;
    public required string job;
    // Optional in AH1 v1. The unnamed legacy bucket is shared by all clients.
    public const string DefaultName = "默认时间轴";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? planName;
    public string NameKey() => string.IsNullOrWhiteSpace(planName) ? DefaultName : planName.Trim();
    public static bool ValidName(string? name) => name == null ||
        (ValidText(name, 64) && !name.Contains("##") && !string.IsNullOrWhiteSpace(name));
    public required List<CalloutItem> items;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RaidSkip>? skips;

    public bool Matches(RaidTimeline chart) => tid == chart.Identity && ter == chart.Territory;

    public void Validate(RaidTimeline chart, bool requireKeys)
    {
        if (!ValidName(planName)) throw new InvalidDataException("planName");
        if (v != 1 || tid == Guid.Empty || !Matches(chart)) throw new InvalidDataException("tid / ter / v");
        if (job is not { Length: 3 } || !job.All(char.IsAsciiLetterUpper) || items == null || items.Count > 1000)
            throw new InvalidDataException("job / items");
        if (skips != null) RaidRoute.Validate(chart, skips);
        var ids = new HashSet<string>();
        foreach (var x in items)
        {
            if (x == null || !ValidText(x.id, 64) || string.IsNullOrWhiteSpace(x.id) || !ids.Add(x.id) ||
                !ValidText(x.txt, 160) || !ValidText(x.p, 2048) || !ValidText(x.src, 24) || !ValidText(x.slot, 12) ||
                x.act == null || x.act.Length > 32 || x.act.Contains(0u) || !float.IsFinite(x.lead) || x.lead is < 0 or > 120 ||
                x.cd is < 0 or > 10 || x.tier is < 0 or > 3 || x.fl is < 0 or > 1 || x.orig is < 0 or > 1 ||
                x.src is not ("usr" or "mit") || x.snd is not ("321" or "none" or "tick" or "se1") || x.col is not { Length: 7 } ||
                x.col[0] != '#' || !x.col[1..].All(char.IsAsciiHexDigit))
                throw new InvalidDataException("items");
            if (x.k != null)
            {
                if (!ValidText(x.k, 256) || x.k.Length == 0 || x.ev != null || requireKeys && chart.Find(x.k) == null)
                    throw new InvalidDataException("k");
            }
            else if (x.ev is not { ids.Length: > 0 and <= 64, type: "action" or "status" } || x.ev.ids.Contains(0u))
                throw new InvalidDataException("ev");
        }
    }

    public int Filter(RaidTimeline chart, Func<uint, bool> valid) =>
        items.RemoveAll(x => x.k != null && chart.Find(x.k) == null || x.act.Any(id => !valid(id)));

    public void Apply(RaidTimeline chart, bool merge)
    {
        Validate(chart, true);
        var previous = chart.FindPlan(NameKey(), job);
        if (merge && previous != null)
        {
            var incoming = items.Select(x => x.id).ToHashSet();
            var combined = previous.items.Where(x => !incoming.Contains(x.id)).Concat(items).ToList();
            if (combined.Count > 1000) throw new InvalidDataException();
            previous.items = combined;
            // A route is a complete schedule. Merging two sets of cuts risks overlap.
            if (skips != null) previous.skips = skips;
        }
        else
        {
            if (previous != null) chart.Plans.Remove(previous);
            chart.Plans.Add(this);
        }
        chart.SelectPlan(NameKey(), job);
    }

    private static bool ValidText(string s, int limit) => s != null && s.Length <= limit && !s.Any(char.IsControl);
}

public sealed class CalloutItem
{
    public required string id, src, slot, txt, p, col, snd;
    public required string? k;
    public required CalloutEvent? ev;
    public required float lead;
    public required int cd, orig, tier, fl;
    public required uint[] act;

    // AH1 keeps lead relative to the mechanic. Only a team-generated note can move the countdown.
    internal float PressOffset()
    {
        const string prefix = "提前 ", suffix = "s 释放";
        if (src != "mit" || !p.StartsWith(prefix, StringComparison.Ordinal)) return 0;
        int end = p.IndexOf(suffix, StringComparison.Ordinal);
        if (end <= prefix.Length || (end + suffix.Length != p.Length &&
            !p.AsSpan(end + suffix.Length).StartsWith(" · ", StringComparison.Ordinal))) return 0;
        return float.TryParse(p.AsSpan(prefix.Length, end - prefix.Length),
            System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture,
            out float value) && value is > 0 and <= 30 ? value : 0;
    }
}

public sealed class CalloutEvent
{
    public required string type;
    public required uint[] ids;
}

internal static class CalloutCode
{
    private const int MaxBytes = AuraIO.MaxDecompressedBytes;
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, AllowDuplicateProperties = false, MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Encode(CalloutDoc doc)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("4 MiB");
        using var buffer = new MemoryStream();
        using (var zip = new DeflateStream(buffer, CompressionLevel.Optimal, true)) zip.Write(bytes);
        return "AH1:" + Url(buffer.ToArray());
    }

    public static CalloutDoc Decode(string code, RaidTimeline chart)
    {
        var doc = ReadPayload(code);
        doc.Validate(chart, false);
        return doc;
    }

    internal static CalloutDoc ReadPayload(string code)
    {
        code = code.Trim();
        if (code.Length is < 6 or > MaxBytes * 2 || !code.StartsWith("AH1:", StringComparison.Ordinal))
            throw new InvalidDataException("AH1");
        string s = code[4..];
        if (!s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw new FormatException();
        var bytes = Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
        if (Url(bytes) != s) throw new FormatException();
        using var input = new MemoryStream(bytes);
        using var zip = new DeflateStream(input, CompressionMode.Decompress);
        using var result = new MemoryStream();
        byte[] block = new byte[8192];
        int count;
        while ((count = zip.Read(block)) != 0)
        {
            if (result.Length + count > MaxBytes) throw new InvalidDataException("4 MiB");
            result.Write(block, 0, count);
        }
        return JsonSerializer.Deserialize<CalloutDoc>(result.ToArray(), Options) ?? throw new InvalidDataException();
    }
}


public sealed class CardSettings
{
    public System.Numerics.Vector2 Position = new(640, 220);
    public float Scale = 1, Opacity = .88f;
    public Dictionary<string, SoundConfig> Slots = new()
    {
        ["tick"] = new() { Source = SoundSource.Game, GameSoundId = 1 },
        ["se1"] = new() { Source = SoundSource.Game, GameSoundId = 1 },
        ["3"] = new() { Source = SoundSource.Game, GameSoundId = 3 },
        ["2"] = new() { Source = SoundSource.Game, GameSoundId = 2 },
        ["1"] = new() { Source = SoundSource.Game, GameSoundId = 1 },
    };
}

internal readonly record struct ActiveCard(CalloutItem Item, RaidNode Node, float Left, int Digit);

internal sealed class CardClock
{
    public readonly List<ActiveCard> Active = new();
    public readonly List<string> Ticks = new();
    private readonly HashSet<(string key, float offset, int second)> played = new();

    // Direct events run on the real clock, independent of timeline corrections.
    private sealed class LiveEvent
    {
        public required RaidNode Node;
        public float Due;
        public bool Casting;
        public int Played;
    }
    private readonly Dictionary<(bool status, uint id), LiveEvent> events = new();

    internal void Observe(RaidTimeline chart, RaidEvent kind, uint id, float remaining, float now)
    {
        if (id == 0 || kind is not (RaidEvent.StartsUsing or RaidEvent.Ability or RaidEvent.GainsEffect or RaidEvent.Cancel)) return;
        bool status = kind == RaidEvent.GainsEffect;
        var key = (status, id);
        events.TryGetValue(key, out var old);
        if (kind == RaidEvent.Cancel)
        {
            if (old?.Casting == true) events.Remove(key);
            return;
        }
        if (!chart.ShowPlans) return;
        foreach (var plan in chart.Plans)
        {
            if (!chart.IsActive(plan)) continue;
            foreach (var item in plan.items)
            {
                if (item.ev is not { } ev || (ev.type == "status") != status || Array.IndexOf(ev.ids, id) < 0) continue;
                bool cast = kind == RaidEvent.StartsUsing;
                if (!cast && old != null)
                {
                    if (old.Casting && now <= old.Due + 1)
                    {
                        old.Casting = false;
                        old.Due = now;
                        return;
                    }
                    if (now - old.Due < .6f) return;
                }
                if (events.Count >= 256) events.Clear();
                events[key] = new()
                {
                    Node = new RaidNode { Name = "#" + id, Kind = kind },
                    Casting = cast,
                    Due = now + (cast && remaining is > 0 and <= 120 ? remaining : 0),
                };
                return;
            }
        }
    }

    private void SampleEvent(CalloutItem item, float time, float now, bool audible)
    {
        if (item.ev is not { } ev) return;
        foreach (uint id in ev.ids)
        {
            if (!events.TryGetValue((ev.type == "status", id), out var hit)) continue;
            float left = hit.Due - now;
            if (left > item.lead || left < -2) continue;
            int second = (int)MathF.Ceiling(left);
            int digit = second > 0 && second <= item.cd ? second : 0;
            hit.Node.Time = time + left;
            Active.Add(new(item, hit.Node, left, digit));
            if (audible && item.snd != "none" && (item.cd == 0 || digit > 0 || left <= 0 && hit.Played == 0) &&
                (hit.Played & (1 << digit)) == 0)
            {
                hit.Played |= 1 << digit;
                Ticks.Add(Tone(item.snd, digit));
            }
            return;
        }
    }

    private static string Tone(string sound, int digit) =>
        sound == "321" ? digit is >= 1 and <= 3 ? digit.ToString() : "tick" : sound;

    internal void WithdrawForecast(HashSet<string> keys)
    {
        played.RemoveWhere(x => keys.Contains(x.key));
        Active.Clear();
        Ticks.Clear();
    }

    public void Clear()
    {
        events.Clear();
        Active.Clear();
        Ticks.Clear();
        played.Clear();
    }

    public void Sample(RaidTimeline chart, float time, string job, bool ignore, bool audible, float? now = null)
    {
        Active.Clear();
        Ticks.Clear();
        if (!chart.ShowPlans) return;
        foreach (var plan in chart.Plans)
        {
            if (!chart.IsActive(plan) || !(ignore || plan.job == "ALL" || job == plan.job)) continue;
            foreach (var item in plan.items)
            {
                if (item.k == null)
                {
                    if (now.HasValue) SampleEvent(item, time, now.Value, audible);
                    continue;
                }
                if (chart.Find(item.k) is not { } node) continue;
                float offset = item.PressOffset();
                float left = Math.Max(0, node.Time - offset) - time;
                if (node.Time - time > item.lead || left < -.55f) continue;
                int second = (int)MathF.Ceiling(left);
                int digit = second > 0 && second <= item.cd ? second : 0;
                Active.Add(new(item, node, left, digit));
                if (!audible || item.snd == "none") continue;
                if (item.cd > 0 && digit == 0) continue;
                if (!played.Add((item.k, offset, digit))) continue;
                Ticks.Add(Tone(item.snd, digit));
            }
        }
        if (Active.Count > 1) Active.Sort(static (a, b) =>
            a.Item.tier == b.Item.tier ? a.Left.CompareTo(b.Left) : b.Item.tier.CompareTo(a.Item.tier));
    }
}
