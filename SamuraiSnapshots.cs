using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.DutyState;
using FFXIVClientStructs.FFXIV.Client.Game;
using NativeBattleChara = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;

namespace AuraHud;

public sealed unsafe partial class TriggerEngine
{
    private readonly SamuraiTracker samurai = new();
    private readonly List<IPlayerCharacter> recipients = new(80);
    private HashSet<uint> previouslyVisible = new(), visibleNow = new();
    private readonly List<uint> kuzushiSources = new();
    private (uint Territory, float Time)? opening;
    private bool trackingSamurai, samuraiError;
    internal SamuraiView Samurai { get; private set; }
    internal int SamuraiCount => samurai.Count;

    internal void ClearSamurai()
    {
        samurai.Clear();
        Samurai = default;
        trackingSamurai = false;
        previouslyVisible.Clear();
        visibleNow.Clear();
        opening = null;
    }

    internal void SamuraiCue(SoundConfig soundConfig) => sound.TryAlert(soundConfig, Now);

    private void SamuraiDutyStart(IDutyStateEventArgs args)
    {
        // API 15 fires this for the real Duty Start, never for a late arrival/reconnect.
        if (cfg.Enabled && cfg.Samurai.Enabled && client.IsPvPExcludingDen)
            opening = (args.TerritoryType.RowId, Now);
    }

    private void UpdateSamurai(IPlayerCharacter? self, bool loading)
    {
        var c = cfg.Samurai;
        if (!cfg.Enabled || !c.Enabled || !c.Loaded(client.IsPvP, client.IsPvPExcludingDen))
        {
            if (trackingSamurai || opening.HasValue) ClearSamurai();
            return;
        }

        Samurai = default;
        bool den = !client.IsPvPExcludingDen;
        uint area = client.TerritoryType;
        var start = opening is { } signal && signal.Territory == area && !den ? signal.Time : (float?)null;
        opening = null;
        trackingSamurai = true;
        samurai.BeginFrame(area, den, Now, start);
        visibleNow.Clear();
        if (loading || self == null)
        {
            previouslyVisible.Clear();
            return;
        }

        try
        {
            uint selected = targets.Target?.EntityId ?? 0;
            bool haveEnemy = false;
            foreach (var obj in objects.PlayerObjects)
            {
                if (obj is not IPlayerCharacter player || player.Address == 0) continue;
                uint id = player.EntityId;
                if (id is 0 or 0xE0000000 || !visibleNow.Add(id)) continue;
                // Keep wrappers for this framework tick only. A defeated recipient can still
                // carry the effect of the hit that just killed them.
                recipients.Add(player);
                if (id == self.EntityId || player.ClassJob.RowId != SamuraiTracker.Job ||
                    (player.StatusFlags & StatusFlags.Hostile) == 0) continue;
                bool alive = player.CurrentHp != 0 && !player.IsDead;
                if (alive && !player.IsTargetable) continue;
                bool active = false;
                if (alive)
                {
                    var list = player.StatusList;
                    for (int i = 0; i < list.Length; i++)
                        if (list[i]?.StatusId == SamuraiTracker.Chiten) { active = true; break; }
                }
                haveEnemy = true;
                samurai.Observe(id, alive, active);
                // CastActionId alone misses instants. Read the completed response, never
                // the start of a cast, and leave all native data untouched.
                var actor = (NativeBattleChara*)player.Address;
                ref readonly var cast = ref actor->CastInfo;
                if (IsZantetsuken(cast.ResponseActionType, cast.ResponseActionId, cast.ResponseSpellId))
                    samurai.Effect(id, SamuraiTracker.Zantetsuken, cast.ResponseGlobalSequence);
            }

            if (haveEnemy)
            {
                foreach (var player in recipients)
                {
                    var actor = (NativeBattleChara*)player.Address;
                    if (actor == null) continue;
                    uint recipient = player.EntityId;
                    bool continuous = previouslyVisible.Contains(recipient);
                    foreach (ref readonly var effect in actor->ActionEffectHandler.IncomingEffects)
                    {
                        if (effect.GlobalSequence == 0 || effect.Target.ObjectId != recipient ||
                            !IsZantetsuken((ActionType)effect.ActionType, effect.ActionId, effect.SpellId)) continue;
                        samurai.Effect(effect.Source.ObjectId, SamuraiTracker.Zantetsuken, effect.GlobalSequence, continuous);
                    }
                }
            }

            kuzushiSources.Clear();
            var statuses = self.StatusList;
            for (int i = 0; i < statuses.Length; i++)
                if (statuses[i] is { StatusId: SamuraiTracker.Kuzushi } mark)
                    kuzushiSources.Add(mark.SourceId);
            Samurai = samurai.Evaluate(c, selected, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(kuzushiSources));
            (previouslyVisible, visibleNow) = (visibleNow, previouslyVisible);
        }
        catch (Exception ex)
        {
            // A transient object-table failure must not interrupt unrelated monitors.
            previouslyVisible.Clear();
            if (samuraiError) return;
            samuraiError = true;
            log.Warning(ex, "AuraHud PvP observation unavailable. Retrying on the next framework tick.");
        }
        finally { recipients.Clear(); }
    }

    private static bool IsZantetsuken(ActionType type, uint action, uint spell) =>
        spell == SamuraiTracker.Zantetsuken ||
        (type is ActionType.Action or ActionType.PvPAction && action == SamuraiTracker.Zantetsuken);
}
