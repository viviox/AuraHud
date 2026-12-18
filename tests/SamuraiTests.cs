using AuraHud;
using Newtonsoft.Json;

internal static class SamuraiTests
{
    public static void Run(Action<bool, string> check, Action<object?, object?, string> compare,
        Func<string, AuraIO.Bundle> parse, Func<string, string> encode)
    {
        var c = new SamuraiConfig();
        check(!c.Enabled && c.IncludeDen && c.LbSeconds == 120 && c.OpeningSeconds == 120 &&
              c.BufferSeconds == 25 && c.ChitenSeconds == 24 && !c.WarnDuringCooldown, "SAM safe defaults");
        check(!c.Loaded(true, true), "disabled in all areas by default");
        c.Enabled = true;
        check(!c.Loaded(false, false) && c.Loaded(true, false) && c.Loaded(true, true), "PvP areas include Den");
        c.IncludeDen = false;
        check(!c.Loaded(true, false) && c.Loaded(true, true), "Den opt-out");
        const uint sam = 101, second = 202, area = 77;
        static SamuraiGate Gate(uint id = sam, bool player = true, uint job = 34, bool alive = true,
            bool enemy = false, bool hostile = false, bool mark = false, bool grouped = false,
            bool friendly = false, bool fallback = false, bool attackTarget = false) =>
            SamuraiGate.Check(id, 42, player, job, alive, enemy, attackTarget, hostile, mark, grouped, friendly, fallback);
        check(Gate(attackTarget: true).Accepted && !Gate(attackTarget: true, player: false).Accepted,
            "positive hostile-only target check works independently and requires a player");
        check(!Gate(0, enemy: true).Accepted && !Gate(0xE0000000, hostile: true).Accepted &&
              !Gate(42, enemy: true).Accepted, "invalid and self targets excluded");
        check(!Gate(player: false, enemy: true).Accepted && !Gate(job: 33, hostile: true).Accepted &&
              !Gate(alive: false, enemy: true).Accepted, "NPC, other job and defeated targets excluded");
        check(!Gate(grouped: true, fallback: true).Accepted && !Gate(friendly: true, fallback: true).Accepted &&
              !Gate().Accepted, "do not treat teammates or neutral Den visitors as enemies");
        check(Gate(hostile: true).Accepted && Gate(mark: true, friendly: true).Accepted &&
              Gate(enemy: true, grouped: true).Accepted, "independent hostility evidence and explicit duel override");
        var duel = new SamuraiTracker();
        var opponent = Gate(enemy: true, hostile: false);
        var den = new SamuraiConfig { Enabled = true };
        duel.BeginFrame(250, true, 0);
        if (opponent.Accepted) duel.Observe(sam, true, false);
        check(duel.Evaluate(den, sam, []) is { Target: sam, Level: SamuraiLevel.Red, Lb: LbEstimate.Unknown },
            "direct duel target without Hostile or background sample displays a red unknown LB");
        duel.BeginFrame(250, true, 1);
        if (Gate(fallback: true).Accepted) duel.Observe(sam, true, true);
        check(duel.Evaluate(den, sam, []) is { Target: sam, Level: SamuraiLevel.Lethal, ChitenLeft: 24 },
            "unknown PvP relationship with no Hostile in duel area still detects instant Chiten");
        duel.BeginFrame(250, true, 2);
        check(duel.Evaluate(den, sam, []) is { Target: 0, Level: SamuraiLevel.Hidden } &&
              duel.Evaluate(den, sam, [sam]).Level == SamuraiLevel.Kuzushi, "lost target never leaves a stale tag");
        duel.BeginFrame(area, false, 3);
        if (Gate(enemy: true).Accepted) duel.Observe(sam, true, true);
        check(duel.Evaluate(den, sam, []) is { Level: SamuraiLevel.Lethal, Active: true, ChitenLeft: 0 },
            "Frontline first sight mid-Chiten alerts without inventing a cast time");
        duel.BeginFrame(area, false, 4);
        duel.Observe(sam, true, null);
        check(duel.Evaluate(den, sam, []).Level == SamuraiLevel.Red, "missing StatusList keeps unknown LB visible");
        duel.BeginFrame(area, false, 5);
        duel.Observe(sam, true, true);
        check(duel.Evaluate(den, sam, []) is { Level: SamuraiLevel.Lethal, ChitenLeft: 0 },
            "recovered StatusList does not fabricate another Chiten cast");
        var tracker = new SamuraiTracker();
        SamuraiView View(uint target = sam, params uint[] sources) => tracker.Evaluate(c, target, sources);
        void Frame(float now, bool chiten = false, bool alive = true)
        {
            tracker.BeginFrame(area, false, now);
            tracker.Observe(sam, alive, chiten);
        }

        Frame(0);
        check(View() is { Level: SamuraiLevel.Red, Active: false, ChitenLeft: 0, Lb: LbEstimate.Unknown },
            "late arrival has no opening protection");
        check(View(0).Level == SamuraiLevel.Hidden && View(555).Level == SamuraiLevel.Hidden, "no samurai selected");
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 1);
        check(View().Level == SamuraiLevel.Red, "old response on initial sighting does not turn green");
        Frame(1, true);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 1);
        check(View() is { Level: SamuraiLevel.Lethal, ChitenLeft: 24 }, "unknown LB and rising Chiten");
        check(View(sam, sam).Level == SamuraiLevel.Lethal, "lethal takes priority over Kuzushi");
        Frame(2, true);
        check(View().ChitenLeft == 23, "sustained Chiten does not reset estimate");
        tracker.Effect(sam, SamuraiTracker.ChitenAction, 5);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 0);
        check(View().Level == SamuraiLevel.Lethal, "other actions and invalid sequence ignored");
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 6);
        check(View() is { Level: SamuraiLevel.Green, Active: true, LbLeft: 120 }, "silent Chiten on known cooldown");
        check(View(sam, sam).Level == SamuraiLevel.Green, "safe source of Kuzushi");
        c.WarnDuringCooldown = true;
        check(View().Level == SamuraiLevel.Lethal, "opt-in override");
        c.WarnDuringCooldown = false;
        Frame(3, alive: false);
        check(View().Level == SamuraiLevel.Hidden && tracker.Count == 1, "defeat hides, retains identity");
        Frame(6);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 6);
        check(View() is { Level: SamuraiLevel.Green, LbLeft: 116, ChitenLeft: 19 }, "respawn preserves LB and timing");
        tracker.Observe(second, true, false);
        check(View(second).Level == SamuraiLevel.Red && View().Level == SamuraiLevel.Green, "target switch isolates entities");
        check(View(sam, second).Level == SamuraiLevel.Kuzushi, "different dangerous source despite green target");
        check(View(second, sam).Level == SamuraiLevel.Red, "known safe off-target applier");
        check(View(0, 0).Level == SamuraiLevel.Kuzushi && View(0, second).Target == 0, "Kuzushi without target");
        c.FallbackKuzushi = false;
        check(View(0, second).Level == SamuraiLevel.Hidden && View(sam, second).Level == SamuraiLevel.Green,
            "strict unknown/mismatch fallback disabled");
        check(View(second, second).Level == SamuraiLevel.Kuzushi, "matching EntityId survives strict mode");
        c.FallbackKuzushi = true;
        tracker.BeginFrame(area, false, 7);
        tracker.Observe(second, true, false);
        tracker.Effect(second, SamuraiTracker.Zantetsuken, 9);
        check(View(second).LbLeft == 120 && View().Level == SamuraiLevel.Hidden, "off-target observation, lost vision");
        check(View(0, sam).Level == SamuraiLevel.Kuzushi, "blind source is not trusted");
        Frame(96);
        check(View() is { Level: SamuraiLevel.Green, LbLeft: 26, ChitenLeft: 0 }, "prior observation preserved, Chiten expired");
        Frame(97);
        check(View() is { Level: SamuraiLevel.Yellow, LbLeft: 25 }, "inclusive buffer boundary");
        check(View(sam, sam).Level == SamuraiLevel.Kuzushi, "yellow is not safe");
        Frame(98, true);
        check(View().Level == SamuraiLevel.Lethal, "yellow with Chiten");
        Frame(122);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 6);
        check(View() is { Level: SamuraiLevel.Red, LbLeft: 0, ChitenLeft: 0 }, "expired and duplicate LB response");
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 7, false);
        check(View().Level == SamuraiLevel.Red, "newly visible recipient not evidence of fresh damage");
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 7, true);
        check(View().LbLeft == 120, "continuous recipient can confirm the same-frame hit");
        Frame(125);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 7);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 6);
        check(View().LbLeft == 117, "replayed and older observations do not extend the timer");
        tracker.BeginFrame(88, false, 150);
        check(tracker.Count == 0 && View().Level == SamuraiLevel.Hidden, "territory reset");
        tracker.BeginFrame(area, false, 200, 200);
        tracker.Observe(sam, true, false);
        check(View() is { Lb: LbEstimate.Opening, LbLeft: 120, ChitenLeft: 0, Level: SamuraiLevel.Green },
            "confirmed opening applies only to LB");
        Frame(310, true);
        check(View() is { Level: SamuraiLevel.Green, Active: true, LbLeft: 10 }, "opening quiet even in final seconds");
        Frame(320, true);
        check(View().Level == SamuraiLevel.Lethal, "opening boundary");
        tracker.BeginFrame(area, false, 350, 350);
        tracker.Observe(sam, true, false);
        Frame(380);
        tracker.Effect(sam, SamuraiTracker.Zantetsuken, 123);
        check(View() is { Lb: LbEstimate.Cooling, LbLeft: 120 }, "observed cast overrides opening estimate");
        tracker.BeginFrame(area, true, 400, 400);
        tracker.Observe(sam, true, false);
        check(View().Level == SamuraiLevel.Red, "den skips opening even with signal");
        c.OpeningSeconds = 0;
        tracker.BeginFrame(area, false, 410, 410);
        tracker.Observe(sam, true, false);
        check(View().Level == SamuraiLevel.Red, "opening disabled");
        tracker.Clear();
        check(tracker.Count == 0 && View().Level == SamuraiLevel.Hidden, "manual clear and exit");
        Frame(420, true);
        check(View().Active && View().ChitenLeft == 0, "first sighting mid-buff does not invent full cooldown");

        var cues = new SamuraiCues();
        c.LethalSound = new() { Source = SoundSource.Game, GameSoundId = 7, MinInterval = 2 };
        c.KuzushiSound = new() { Source = SoundSource.File, FilePath = "secret.wav" };
        check(cues.Enter(View(), c, 1) == c.LethalSound && cues.Enter(View(), c, 4) == null, "one cue per danger");
        check(cues.Enter(View(0, sam), c, 4) == c.KuzushiSound && cues.Enter(View(0, sam), c, 5) == null,
            "independent one-shot Kuzushi cue");
        check(cues.Enter(View(), c, 6) != null && cues.Enter(default, c, 6.1f) == null &&
              cues.Enter(View(), c, 6.2f) == null, "minimum interval");
        c.Enabled = c.LowFlash = c.WarnDuringCooldown = true;
        c.ShowKuzushiText = c.IncludeDen = c.FallbackKuzushi = false;
        c.LbSeconds = 97; c.BufferSeconds = 17; c.ChitenSeconds = 33;
        c.WarningOffset = new(101, -45); c.TagOffset = new(-251, 279);
        c.WarningSize = 56; c.TagSize = 23; c.Opacity = .64f;
        c.EdgeWidth = 85; c.EdgeAlpha = .73f; c.Frequency = 1.7f;
        var cfg = new Configuration { Samurai = c };
        var target = new Configuration();
        var text = AuraIO.Export(cfg);
        parse(text).AppendTo(target);
        check(!JsonConvert.SerializeObject(target).Contains("secret.wav") && c.KuzushiSound.FilePath == "secret.wav",
            "share strips WAV without changing original");
        var expected = JsonConvert.DeserializeObject<SamuraiConfig>(JsonConvert.SerializeObject(c))!;
        expected.KuzushiSound.Source = SoundSource.None;
        expected.KuzushiSound.FilePath = "";
        compare(expected, target.Samurai, "Samurai full backup");
        check(!JsonConvert.SerializeObject(cfg).Contains("LastLbAt") && !JsonConvert.SerializeObject(cfg).Contains("LastChitenAt"),
            "no encounter tracking in saved JSON");
        var existing = new Configuration { PartyAlerts = [new()] };
        parse(text).AppendTo(existing);
        check(!existing.Samurai.Enabled && parse(AuraIO.Export(cfg, [new Aura()])).Settings == null,
            "append and partial shares preserve existing settings");
        var old = parse(encode("""{"Auras":[],"Groups":[],"Settings":{}}"""));
        old.AppendTo(target);
        check(target.Samurai.LbSeconds == 97 && !JsonConvert.DeserializeObject<Configuration>("{}")!.Samurai.Enabled,
            "older backups do not override SAM preferences");
        parse(encode("""{"Auras":[],"Groups":[],"Settings":{"Samurai":{"LethalSound":{"Source":2,"FilePath":"bad.wav"}}}}"""))
            .AppendTo(target);
        check(target.Samurai.LethalSound is { Source: SoundSource.None, FilePath: "" }, "sanitize incoming file paths");
    }
}
