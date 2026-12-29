// Run with DALAMUD_HOME set, using dotnet run --project tests/RoundTrip.csproj.
// Link the production configuration code. Stub plugin persistence and the UI language used by JobInfo.Name.
using System.Collections;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text;
using AuraHud;
using Newtonsoft.Json;

if (args is ["--convert-raid", var dsr, var fru, var output])
{
    RaidTests.Convert(dsr, fru, output);
    return;
}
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

var rich = new Lumina.Text.SeStringBuilder().PushColorType(5).Append("持续伤害 10%").PopColorType()
    .AppendNewLine().Append("第 2 行").ToReadOnlySeString();
Check(StatusText.Plain(rich) == "持续伤害 10%\n第 2 行", "Lumina formatting and line breaks");
Check(StatusText.Plain(new Lumina.Text.ReadOnly.ReadOnlySeString("测试\r\nABC")) == "测试\nABC", "CRLF");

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
fifo.Display.Aspect = IconAspect.Square;
fifo.Display.ShowFlagValue = true;
original.Auras[1].IconSource = IconSource.Action;
original.Auras[1].ReplacementId = 3;
original.Auras[1].Hover = new() { Modifier = HoverKey.Ctrl, Delay = .9f };
original.Auras[5].IconSource = IconSource.Status;
original.Auras[5].ReplacementId = 1191;
original.Auras[5].Display.Aspect = IconAspect.Square;
original.Auras[5].Display.ShowFlagValue = true;
original.StatusBars =
[
    new() { Name = "正面", Position = new(622, 376), Filter = StatusFilter.Buff, Area = PvpRequirement.PvEOnly,
        SelfOnly = true, HideFoodAndFc = true, HidePermanent = true, Growth = BarGrowth.Left, Order = StatusOrder.Shortest,
        PerLine = 4, Limit = 14, Size = 32, Spacing = 8, Hover = new() { Modifier = HoverKey.Alt, Delay = .7f },
        Whitelist = [1191, 1209, 48], Blacklist = [1209] },
    new() { Name = "负面", Position = new(315, 288), Filter = StatusFilter.Debuff, Area = PvpRequirement.PvPOnly,
        Growth = BarGrowth.Up, Order = StatusOrder.Dispellable, Aspect = IconAspect.Square, Timer = false,
        Stacks = false, HighlightDispel = false, BlinkSeconds = 0, DispellableOnly = true, Enabled = false,
        Hover = new() { Enabled = false, Modifier = HoverKey.Shift }, Blacklist = [1881] },
];
original.SelectedBar = original.StatusBars[1].Id;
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
Check(copy.SelectedBar == null && copy.StatusBars.Count == 2, "bar selection and count");
allIds.UnionWith(original.StatusBars.Select(b => b.Id));
for (int i = 0; i < copy.StatusBars.Count; i++)
{
    var id = copy.StatusBars[i].Id;
    Check(id != Guid.Empty && allIds.Add(id), "status bar ID");
    expected.StatusBars[i].Id = id;
}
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
Check(partial.StatusBars.Count == 0, "partial should not import whole bars");
Check(partial.Auras.Count == 1 && partial.Groups.Count == 1 && partial.Settings == null, "single export");
var existing = new Configuration { Auras = [new()] };
Parse(text).AppendTo(existing);
Parse(text).AppendTo(existing);
Check(existing.Enabled && existing.GridSize == 10 && existing.Groups.Count == 6 && existing.Auras.Count == 17 &&
      existing.Auras[1].GroupId != existing.Auras[9].GroupId, "append and remap");
var legacy = Parse(Encode("""{"Auras":[{"Sound":{"Source":2,"FilePath":"private.wav"}}],"Groups":[]}"""));
Check(legacy.StatusBars.Count == 0 && legacy.Auras[0].Hover.Enabled &&
      legacy.Auras[0].Display.Aspect == IconAspect.Fit && legacy.Auras[0].IconSource == IconSource.Auto, "old defaults");
Check(existing.StatusBars.Select(b => b.Id).Distinct().Count() == 4, "repeat import bar IDs");
var barsOnly = new Configuration { StatusBars = [new()] };
Parse(text).AppendTo(barsOnly);
Check(barsOnly.Enabled && barsOnly.StatusBars.Count == 3, "preserve preferences with existing bars");

foreach (var cascade in new[] { false, true })
{
    var target = new Configuration();
    Parse(text).AppendTo(target);
    var groupId = target.Groups[0].Id;
    var member = target.Auras[0].Id;
    var other = target.Auras[4].Id;
    target.SelectedAura = member;
    target.SelectedGroup = groupId;
    target.SelectedBar = target.StatusBars[0].Id;
    var plan = new RemovalPlan(target, [member, member], [groupId, groupId], [target.SelectedBar.Value]);
    Check(plan.Groups.Count == 1 && plan.Auras.Count == 1 && plan.OtherMembers.SetEquals([other]), "deduplicate");
    plan.Apply(target, cascade);
    Check(target.Groups.Count == 2 && target.Auras.Count == (cascade ? 6 : 7) && target.StatusBars.Count == 1, "remove totals");
    Check(target.SelectedBar == null && target.SelectedGroup == null && target.SelectedAura == null, "stale selection");
    Check(!target.Auras.Any(a => a.GroupId == groupId) && target.Auras.Any(a => a.Id == other) != cascade, "detach or delete");
}

StatusSample Sample(uint id, byte category, float seconds, long order, bool dispel = false, uint source = 5) =>
    new(new(id, "Test", 0, category, dispel, 0, "", false, id == 48), source, 1, seconds, order);
var benefit = Sample(1191, 1, 15, 1);
var shortBuff = Sample(1209, 1, 5, 4);
var harmful = Sample(1871, 2, 10, 3, true);
var eternal = Sample(79, 1, 0, 2);
var hover = new HoverTimer();
var owner = Guid.NewGuid();
Check(!hover.Ready(owner, benefit, Vector2.Zero, 0, .25f), "wait to hover");
Check(hover.Ready(owner, benefit with { Seconds = 14 }, Vector2.One, .3f, .25f), "countdown does not reset hover");
Check(!hover.Ready(owner, benefit, new(10, 0), .4f, .25f), "mouse movement");
Check(!hover.Ready(owner, harmful, new(10, 0), 1, .25f), "different status");
Check(!hover.Ready(owner, harmful with { SourceId = 91 }, new(10, 0), 2, .25f), "different source");
hover.Reset();
Check(!hover.Ready(owner, harmful with { SourceId = 91 }, new(10, 0), 3, .25f), "after mouse drag");
Check(hover.Ready(owner, benefit, Vector2.Zero, 4, 0), "instant hover");
var buffBar = copy.StatusBars[0];
var debuffBar = copy.StatusBars[1];
Check(buffBar.Accepts(benefit, 5) && !buffBar.Accepts(benefit, 6) && !buffBar.Accepts(shortBuff, 5), "source and deny precedence");
Check(!buffBar.Accepts(Sample(48, 1, 1400, 5), 5) && !buffBar.Accepts(Sample(1191, 1, 0, 5), 5), "food and infinite");
Check(!buffBar.Accepts(Sample(999, 1, 10, 5), 5) && !buffBar.Accepts(Sample(1191, 2, 10, 5), 5), "allowlist and type");
Check(debuffBar.Accepts(harmful, 6) && !debuffBar.Accepts(Sample(1871, 2, 1, 2), 5) &&
      !debuffBar.Accepts(Sample(1871, 1, 1, 2, true), 5), "dispel only");
foreach (var order in Enum.GetValues<StatusOrder>())
{
    var bar = new StatusBarConfig { Order = order, Limit = 2 };
    List<StatusSample> rows = [shortBuff, harmful, eternal, benefit];
    bar.Arrange(rows);
    var first = order switch
    {
        StatusOrder.Applied => benefit, StatusOrder.Shortest => shortBuff,
        StatusOrder.Longest => eternal, _ => harmful,
    };
    Check(rows.Count == 2 && rows[0] == first, "sort then limit " + order);
}
var oldBar = Parse(Encode("""{"StatusBars":[{"Growth":3,"PerLine":7,"Limit":18}]}""")).StatusBars.Single();
Check(!oldBar.IsSplit() && oldBar.Growth == BarGrowth.Up && oldBar.PerLine == 7 && oldBar.Limit == 18,
    "old single bar keeps its layout");
var dual = StatusBarConfig.StandardDual();
Check(dual.IsSplit() && dual.TopRow == RowOrder.BuffsFirst && dual.RowGap == 8 && !dual.CollapseEmptyRows &&
      dual.Aspect == IconAspect.Fit && dual.HighlightDispel && dual.BlinkSeconds > 0 && dual.Timer &&
      dual.BuffOrder == StatusOrder.Shortest && dual.DebuffOrder == StatusOrder.Dispellable, "standard dual bar");
var permanentDebuff = Sample(80, 2, 0, 1);
Check(dual.Accepts(permanentDebuff, 5) && !dual.Accepts(eternal, 5) &&
      !dual.Accepts(Sample(48, 1, 1200, 3), 5) && dual.Accepts(Sample(48, 2, 1200, 3), 5) &&
      !dual.Accepts(Sample(99, 0, 3, 1), 5), "only filter food and permanent buffs, ignore unknown types");
dual.DispellableOnly = true;
Check(dual.Accepts(benefit, 5) && dual.Accepts(harmful, 5) && !dual.Accepts(permanentDebuff, 5),
    "dispel filter is scoped to debuffs");
dual.DispellableOnly = false;
dual.Filter = StatusFilter.Debuff;
Check(!dual.IsSplit() && !dual.Accepts(benefit, 5) && !dual.Accepts(permanentDebuff, 5), "single-type ignores split");
dual.Filter = StatusFilter.All;
dual.BuffLimit = dual.DebuffLimit = dual.Limit = 1;
List<StatusSample> split = [], scratch = [];
dual.Collect([benefit, permanentDebuff, harmful, shortBuff], 5, split, scratch);
Check(split.SequenceEqual([shortBuff, harmful]), "sort before independent caps");
dual.Collect([benefit], 5, split, scratch);
Check(split.SequenceEqual([benefit]), "no stale debuffs");
dual.BuffLimit = 7;
dual.DebuffLimit = 5;
dual.BuffPerLine = 3;
dual.DebuffPerLine = 2;
dual.TopRow = RowOrder.DebuffsFirst;
dual.Alignment = RowAlignment.Center;
dual.CollapseEmptyRows = true;
dual.RowGap = 9;
dual.BuffOrder = StatusOrder.Longest;
dual.DebuffOrder = StatusOrder.Shortest;
dual.Spacing = 4;
dual.Position = new(417, 81);
dual.Collect([shortBuff, permanentDebuff, harmful, benefit], 5, split, scratch);
Check(split.SequenceEqual([benefit, shortBuff, harmful, permanentDebuff]), "custom ordering with infinite duration");
var dualBackup = new Configuration { StatusBars = [dual, oldBar] };
var restored = new Configuration();
Parse(AuraIO.Export(dualBackup)).AppendTo(restored);
for (int i = 0; i < 2; i++)
{
    var id = restored.StatusBars[i].Id;
    Check(id != Guid.Empty && dualBackup.StatusBars.All(b => b.Id != id), "fresh bar ID");
    dualBackup.StatusBars[i].Id = id;
}
Compare(dualBackup.StatusBars, restored.StatusBars, "mixed bar backup");

// 40px art + 2px inset + ceil(14.4px text) + 1px shadow = 58px. Each block wraps once.
split = [benefit, benefit, benefit, shortBuff, harmful, harmful, permanentDebuff];
var layout = new StatusLayout(dual, split, 14.4f);
Check(layout.Bounds == new Vector2(128, 249) && layout.DebuffY == 0 && layout.BuffY == 129, "wrapped blocks");
Check(layout.Offset(0) == new Vector2(0, 129) && layout.Offset(3) == new Vector2(44, 191) &&
      layout.Offset(4) == new Vector2(22, 0) && layout.Offset(6) == new Vector2(44, 62), "center each line");
var slot = dual.Position + layout.Offset(3);
var (minHit, maxHit) = IconGeometry.Rect(slot, new(40), 24, 32, dual.Aspect);
Check(minHit == slot + new Vector2(5, 0) && IconGeometry.Contains(minHit, maxHit, minHit) &&
      !IconGeometry.Contains(minHit, maxHit, slot) && !IconGeometry.Contains(minHit, maxHit, maxHit) &&
      !IconGeometry.Contains(minHit, maxHit, slot + new Vector2(20, 43)), "exclude padding and timer from hover");
Check(new StatusLayout(dual, [benefit], 14.4f).Bounds.Y == 58, "collapse top with no gap");
Check(new StatusLayout(dual, [harmful], 14.4f).Bounds.Y == 58, "collapse bottom with no gap");
Check(new StatusLayout(dual, [], 14.4f).Bounds.Y == 0, "both collapsed");
dual.CollapseEmptyRows = false;
Check(new StatusLayout(dual, [benefit], 14.4f).Offset(0).Y == 67, "reserve empty debuff row");
dual.TopRow = RowOrder.BuffsFirst;
Check(new StatusLayout(dual, [harmful], 14.4f).Offset(0).Y == 67, "reserve empty buff row");
dual.Alignment = RowAlignment.Right;
dual.Timer = false;
dual.RowGap = 0;
layout = new(dual, split, 14.4f);
Check(layout.Offset(3) == new Vector2(88, 44) && layout.Offset(4) == new Vector2(44, 84) &&
      layout.Bounds.Y == 168, "right alignment without timer or extra gap");
dual.Alignment = RowAlignment.Left;
Check(new StatusLayout(dual, split, 0).Offset(6) == new Vector2(0, 128), "left alignment");
foreach (var direction in Enum.GetValues<BarGrowth>())
{
    var grid = new BarGrid(new() { Growth = direction, PerLine = 3, Size = 40, Spacing = 4 });
    var (origin, bounds) = grid.Extent(5);
    Check(grid.Offset(0) == Vector2.Zero && grid.Offset(1).Length() == 44 && grid.Offset(3).Length() == 44, "grid wrap");
    for (int i = 0; i < 5; i++)
    {
        var pos = grid.Offset(i) - origin;
        Check(pos.X >= 0 && pos.Y >= 0 && pos.X + 40 <= bounds.X && pos.Y + 40 <= bounds.Y, "grid bounds");
    }
}
Check(IconGeometry.Fit(new(48), 24, 32, IconAspect.Fit) == new Vector2(36, 48), "status aspect");
Check(IconGeometry.Fit(new(20), 24, 32, IconAspect.Square) == new Vector2(20), "forced square");
Check(IconGeometry.Fit(new(28), 64, 32, IconAspect.Fit) == new Vector2(28, 14), "wide texture");
Check(GaugeIcons.Lookup("AST.Astral") == 3564 && GaugeIcons.Lookup("BRD.Song") == 0, "game and vector");
Check(legacy.Settings == null && legacy.Auras[0].Sound.FilePath == "" && legacy.Auras[0].Sound.Source == SoundSource.None, "legacy");
Check(!AuraIO.TryImport(Encode(JsonConvert.SerializeObject(new { Groups = new[] { fifo, fifo } })), out _, out _), "duplicate IDs");
Check(!AuraIO.TryImport(Encode(new string('x', AuraIO.MaxDecompressedBytes + 1)), out _, out var error)
      && error.Contains("too large"), "inflate cap");
var large = new Configuration { Auras = Enumerable.Range(0, 1000).Select(_ => new Aura()).ToList() };
var hugeBars = new Configuration { StatusBars = [new() { Whitelist = Enumerable.Repeat(uint.MaxValue, 400000).ToList() }] };
try { AuraIO.Export(hugeBars); throw new Exception("bar limit"); }
catch (InvalidDataException) { checks++; }
AuraIO.Export(large, null, out var largeBytes);
large.Auras[0].Name = new string('x', AuraIO.MaxDecompressedBytes);
try { AuraIO.Export(large); throw new Exception("missing export cap"); }
catch (InvalidDataException) { checks++; }
PartyTests.Run(Check, Compare, Parse, Encode);
SamuraiTests.Run(Check, Compare, Parse, Encode);
PvpTests.Run(Check, Parse, Encode);
RaidTests.Run(Check, Parse);
AccessTests.Run(Check);
CalloutTests.Run(Check);
Console.WriteLine($"PASS {checks} checks. Fixture {bytes} bytes. 1000 default auras {largeBytes} bytes.");

namespace Dalamud.Configuration { public interface IPluginConfiguration { int Version { get; set; } } }
namespace Dalamud.Plugin { public interface IDalamudPluginInterface { void SavePluginConfig(object config); } }
namespace AuraHud
{
    internal enum UiLanguage { ZhCN }
    internal static class Loc { internal const UiLanguage Current = UiLanguage.ZhCN; }
}
