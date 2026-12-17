// Run with DALAMUD_HOME set, using dotnet run --project tests/RoundTrip.csproj.
// Link the production configuration code. Only the two unused plugin persistence interfaces are stubbed.
using System.Collections;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text;
using AuraHud;
using Newtonsoft.Json;

var checks = 0;
void Check(bool valid, string message)
{
    if (!valid) throw new InvalidOperationException(message);
    checks++;
}

void Compare(object? expected, object? actual, string path)
{
    if (expected is null || actual is null || expected is string || expected.GetType().IsValueType)
    {
        Check(Equals(expected, actual), $"{path}: {expected} != {actual}");
        return;
    }
    if (expected is IList list)
    {
        var result = (IList)actual;
        Check(result.Count == list.Count, path);
        for (int i = 0; i < list.Count; i++) Compare(list[i], result[i], $"{path}[{i}]");
        return;
    }
    foreach (var f in expected.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        if (!f.IsDefined(typeof(JsonIgnoreAttribute)))
            Compare(f.GetValue(expected), f.GetValue(actual), path + "." + f.Name);
}

AuraIO.Bundle Parse(string input)
{
    Check(AuraIO.TryImport(input, out var result, out var message), message);
    return result!;
}

string Encode(string json)
{
    using var buffer = new MemoryStream();
    using (var zip = new DeflateStream(buffer, CompressionLevel.Fastest, true)) zip.Write(Encoding.UTF8.GetBytes(json));
    return "AH1:" + Convert.ToBase64String(buffer.ToArray());
}

var fifo = new AuraGroup { Name = "Queue", Position = new(942.25f, 393), Area = PvpRequirement.PvEOnly };
fifo.MakeReadyQueue();
fifo.Spacing = 11.25f;
fifo.TransitionSeconds = .34f;
fifo.OverrideSound = true;
fifo.Sound = new() { Source = SoundSource.Game, GameSoundId = 16, VisibleOnly = true, MinInterval = 2 };
fifo.Rules.LeadSeconds = 4.25f;
fifo.Rules.HoldSeconds = 1.5f;
fifo.Rules.EveryCharge = true;
fifo.Display = new()
{
    Mode = DisplayMode.Bar, IconSize = 73, Sweep = SweepStyle.Vertical, BarWidth = 300, BarHeight = 44,
    BarColor = new(.2f, .8f, .4f, .9f), ShowName = false, ShowBorder = false, ShowStacks = false,
    ShowTimer = false, TextScale = 1.23f, TimerTextScale = 1.4f, StackTextScale = .8f,
    DimWhenInactive = true, InactiveBrightness = .3f, InactiveDesaturate = .9f,
};
fifo.Highlight = new()
{
    Style = GlowStyle.OrbitingSparks, Enabled = true, MatchAll = true,
    Conditions = [new() { Kind = HighlightKind.ActionUsable, SpellId = 3, Value = 2.5f }, new()],
    GlowColor = new(.2f, .3f, .4f, .5f), GlowColor2 = new(.1f, .4f, .8f, 1), GlowSpeed = 80, GlowThickness = 4,
    FlashDuration = .75f, ReadyPop = true, PopScale = 1.2f, PopDuration = .7f, Pulse = true,
    PulseSpeed = 3, PulseAmount = .24f, Tint = true, TintColor = new(.3f, .1f, .2f, .55f),
};
var pvp = new AuraGroup
{
    Name = "PvP", Area = PvpRequirement.PvPOnly, Reverse = true, Sort = GroupSort.Remaining,
    Position = new(110, 231), Spacing = 8, TransitionSeconds = 0, OverrideSound = true,
    Sound = new() { Source = SoundSource.File, FilePath = "private.wav" },
};
var original = new Configuration
{
    Enabled = false, SnapToGrid = true, GridSize = 25, Language = LanguageSetting.ChineseSimplified,
    DefaultLeadSeconds = 2.4f, DefaultHoldSeconds = 5, DefaultEveryCharge = true, Unlocked = true,
    Groups = [fifo, new() { Name = "空组", Position = new(12, 84) }, pvp],
    Auras =
    [
        new() { Name = "冲刺", GroupId = fifo.Id, Trigger = new() { Id = 3, ShowWhen = ShowWhen.NearReadyAlert,
            LeadSeconds = 5, HoldSeconds = 2, EveryCharge = true, EarlyHighlight = true } },
        new() { Name = "Buff", Position = new(-10, 72.25f), Trigger = new() { Type = TriggerType.PlayerStatus,
            Id = 1191, ParamFilter = 513, ShowWhen = ShowWhen.WhenActive }, Display = new() { Mode = DisplayMode.Bar,
            ShowIcon = false, BarWidth = 333, BarHeight = 42 }, Sound = new() { Source = SoundSource.File, FilePath = "private.wav" } },
        new() { Name = "PvP 冲刺", GroupId = pvp.Id, Trigger = new() { Id = 29057 }, Load = new() {
            Area = PvpRequirement.PvPOnly, ClassJobIds = [27, 33], Combat = CombatRequirement.InCombat,
            Duty = DutyRequirement.InDuty }, Sound = new() { Source = SoundSource.Game, GameSoundId = 9, VisibleOnly = true } },
        new() { Name = "焚灼", Trigger = new() { Type = TriggerType.TargetDebuff, Id = 1881, OnlyOwnStatus = false },
            Load = new() { Area = PvpRequirement.PvEOnly, ClassJobIds = [33] } },
        new() { Name = "铁壁", GroupId = fifo.Id, Trigger = new() { Id = 7531 }, Display = new() { IconSize = 67 } },
        new() { Name = "占星", Trigger = new() { Type = TriggerType.JobGauge, GaugeKey = "AST.Astral",
            GaugeComparison = Comparison.AtMost, GaugeThreshold = 1, IconActionId = 37017 } },
        new() { Enabled = false, Trigger = new() { Type = TriggerType.TargetHp, HpThresholdPct = 33 } },
        new() { GroupId = pvp.Id, Trigger = new() { Type = TriggerType.TargetCast, Id = 29057 } },
    ],
};
var text = AuraIO.Export(original, null, out var bytes);
using (var reader = new StreamReader(new DeflateStream(new MemoryStream(Convert.FromBase64String(text[4..])), CompressionMode.Decompress)))
{
    var json = reader.ReadToEnd();
    Check(!json.Contains("private.wav") && !json.Contains("Unlocked"), "clipboard leak");
    Check(Encoding.UTF8.GetByteCount(json) == bytes, "byte count");
}
Check(pvp.Sound.FilePath == "private.wav" && JsonConvert.SerializeObject(original).Contains("private.wav"), "local file path");
var copy = new Configuration();
Parse(text).AppendTo(copy);
Check(!copy.Unlocked && copy.Version == original.Version, "runtime state or schema");
var allIds = original.Groups.Select(g => g.Id).Concat(original.Auras.Select(a => a.Id)).ToHashSet();
var expected = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(original))!;
var map = new Dictionary<Guid, Guid>();
for (var i = 0; i < expected.Groups.Count; i++)
{
    var id = copy.Groups[i].Id;
    Check(id != Guid.Empty && allIds.Add(id), "group ID");
    map.Add(expected.Groups[i].Id, id);
    expected.Groups[i].Id = id;
}
for (var i = 0; i < expected.Auras.Count; i++)
{
    var id = copy.Auras[i].Id;
    Check(id != Guid.Empty && allIds.Add(id), "aura ID");
    var a = expected.Auras[i];
    a.Id = id;
    if (a.GroupId is Guid key) a.GroupId = map[key];
}
foreach (var sound in expected.Auras.Select(a => a.Sound).Concat(expected.Groups.Select(g => g.Sound)))
{
    sound.FilePath = "";
    if (sound.Source == SoundSource.File) sound.Source = SoundSource.None;
}
Compare(expected, copy, "full");
var partial = Parse(AuraIO.Export(original, [original.Auras[0]]));
Check(partial.Auras.Count == 1 && partial.Groups.Count == 1 && partial.Settings == null, "single export");
var existing = new Configuration { Auras = [new()] };
Parse(text).AppendTo(existing);
Parse(text).AppendTo(existing);
Check(existing.Enabled && existing.GridSize == 10 && existing.Groups.Count == 6 && existing.Auras.Count == 17 &&
      existing.Auras[1].GroupId != existing.Auras[9].GroupId, "append and remap");
var legacy = Parse(Encode("""{"Auras":[{"Sound":{"Source":2,"FilePath":"private.wav"}}],"Groups":[]}"""));
Check(legacy.Settings == null && legacy.Auras[0].Sound.FilePath == "" && legacy.Auras[0].Sound.Source == SoundSource.None, "legacy");
Check(!AuraIO.TryImport(Encode(JsonConvert.SerializeObject(new { Groups = new[] { fifo, fifo } })), out _, out _), "duplicate IDs");
Check(!AuraIO.TryImport(Encode(new string('x', AuraIO.MaxDecompressedBytes + 1)), out _, out var error)
      && error.Contains("too large"), "inflate cap");
var large = new Configuration { Auras = Enumerable.Range(0, 1000).Select(_ => new Aura()).ToList() };
AuraIO.Export(large, null, out var largeBytes);
large.Auras[0].Name = new string('x', AuraIO.MaxDecompressedBytes);
try { AuraIO.Export(large); throw new Exception("missing export cap"); }
catch (InvalidDataException) { checks++; }
Console.WriteLine($"PASS {checks} checks. Fixture {bytes} bytes. 1000 default auras {largeBytes} bytes.");

namespace Dalamud.Configuration { public interface IPluginConfiguration { int Version { get; set; } } }
namespace Dalamud.Plugin { public interface IDalamudPluginInterface { void SavePluginConfig(object config); } }
