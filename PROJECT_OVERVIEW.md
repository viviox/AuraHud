# AuraHud: Technical Overview

A WeakAuras-inspired visual alert / HUD overlay plugin for Final Fantasy XIV, built on the Dalamud plugin framework.

| | |
|---|---|
| Target | Dalamud **API 15** (`"DalamudApiLevel": 15`), `Dalamud.NET.Sdk/15.0.0`, `net10.0-windows` (selected by the SDK) |
| Language | C# (nullable + implicit usings enabled, `AllowUnsafeBlocks` for ClientStructs) |
| UI | `Dalamud.Bindings.ImGui` |
| Game interop | `FFXIVClientStructs` (`ActionManager`, `UIGlobals`), Dalamud service wrappers (`IBattleChara`, `IStatus`, `IJobGauges`, …) |
| Game data | `Lumina.Excel.Sheets` (`Action`, `Status`, `ClassJob`, `ClassJobCategory`) |
| Languages | `en-US`, `zh-CN` (UI), CJK font merge |

> **Verification.** The .NET 10 build uses Dalamud API 15. The registry was checked against Dalamud 15.0.4.3 metadata. Live timing, status variants and the local client build still require in-game verification.

---

## 1. High-level architecture and data flow

**Navigation convention.** See §6.2 for the order and naming rules. Keep the existing tab IDs, ImGui suffixes, localization keys and serialized names such as `Aura`, `Auras` and `AuraGroup` stable when changing labels.

### 1.1 Separation of concerns

| Stage | Thread / entry point | Responsibility | Touches game memory? |
|---|---|---|---|
| **Evaluation** | main thread, `IFramework.Update` → `TriggerEngine.OnUpdate` | Evaluate every aura once per tick into an `AuraState` snapshot; detect ready/trigger edges; fire sounds | **Yes** (only place that does) |
| **Rendering** | main thread, `UiBuilder.Draw` → `OverlayRenderer.Draw` | Draw icons/bars/effects from snapshots; edit-mode drag/resize | No |
| **Config UI** | main thread, `UiBuilder.Draw` → `WindowSystem.Draw` → `ConfigWindow.Draw` | Edit `Configuration`, pickers, presets, import/export | No (reads gauge values via engine for a readout) |
| **Lumina indexing** | worker thread (`Task.Run` in `GameData.BeginIndexing`) | Build search indices, category→job map, client-language ID maps | No (reads Lumina sheets only) |
| **Icon loading** | Dalamud texture provider (async), polled in `GameData.GetIcon` | `ISharedImmediateTexture` references; null until loaded | No |

Evaluation and rendering are decoupled through `AuraState` objects stored in `TriggerEngine`'s dictionary. Both run on the main thread, so no locking is needed. Background indexing publishes its result through volatile writes to `GameData.ActionIndex` / `StatusIndex` (written last, so any reader that sees a non-null index also sees everything built before it).

### 1.2 Directory tree

```
AuraHud/
├── AuraHud.csproj          Build entry point (Dalamud.NET.Sdk/15.0.0)
├── AuraHud.json            Plugin manifest
├── pluginmaster.json       Public plugin repository index
├── packages.lock.json      Locked build dependencies
├── src/
│   ├── Plugin.cs           Plugin services, commands and draw hooks
│   ├── Core/               Configuration, import/export, trigger engine and sound
│   ├── Data/               Lumina index, job presets and gauge icon mappings
│   ├── UI/                 Shared controls, layout, rendering and localization
│   └── Features/
│       ├── SelfStatus/     Personal status bars and tooltips
│       ├── Party/          Party alerts and recent status history
│       ├── PvP/            Samurai threat tracking
│       └── Raid/           Timelines, sync and advance alerts
├── tests/                  Offline regression tests and timeline converter
├── timelines/              JSON presets, attribution and license
├── images/                 Plugin icon and design alternatives
├── scripts/                Packaging and release tools
├── .github/workflows/      GitHub Actions
├── bin/ and obj/           Local build outputs and intermediate files
└── artifacts/              Local test packages, releases and archives
```

Run the build and tests from the repository root. The plugin compiles `src/**/*.cs`. Keep each monitor's model, framework sampling, editor and overlay together under `src/Features/`. The offline project links selected source files directly, so update [its project file](tests/RoundTrip.csproj) when moving them.

Keep public links to [the icon](images/icon.png), [gauge mappings](GAUGE_ICONS.md) and [timeline presets](timelines/) stable. Local packages go under `artifacts/AuraHud-<commit>/` for test builds and `artifacts/v<version>/` for releases. Use `artifacts/legacy/` for older packages without a known version or commit.

### 1.3 Data flow

```
                         ┌──────────────────────────────────────────────────────────┐
   Game state            │  IFramework.Update (main thread, every tick)             │
 ActionManager ─────────▶│                                                          │
 IBattleChara (target)──▶│   TriggerEngine.Evaluate()                               │
 IStatus lists ─────────▶│     for each Aura:                                       │
 IJobGauges (reflection)▶│       LoadOk? ─▶ Eval{Cooldown|TargetHp|TargetCast|      │
 ICondition ────────────▶│                    Status|Gauge} ─▶ ShowWhen ─▶ Highlight│
                         │       CheckTriggerEdge ──▶ TriggerTime + SoundService    │
                         │       (edit mode: FillDummy instead of real evaluation)  │
                         └───────────────┬──────────────────────────────────────────┘
                                         │ AuraState snapshots (Dictionary<Guid, AuraState>)
                                         ▼
   Lumina (worker thread) ┌──────────────────────────────────────────────────────────┐
   GameData indices ─────▶│  UiBuilder.Draw (main thread, every frame)               │
   icons (async) ────────▶│   OverlayRenderer.Draw()                                 │
                          │     live:  background draw list (click-through)          │
                          │     edit:  full-viewport canvas + InvisibleButtons       │
                          │   WindowSystem.Draw() → ConfigWindow.Draw()              │
                          └───────────────┬──────────────────────────────────────────┘
                                          │ mutate
                                          ▼
                          Configuration (auras, groups, selection, snap)
                                          │ debounced Save() on mouse release
                                          ▼
                                   plugin config JSON

   Background:  ConfigWindow.OnOpen / picker / presets ──▶ GameData.BeginIndexing() ──▶ Task.Run(BuildIndex)
```

**Draw order matters.** `Plugin.Draw` calls `overlay.Draw()` *before* `windows.Draw()` so the full-screen edit canvas is created beneath the config window in ImGui's z-order; `ConfigWindow.PreDraw` additionally calls `SetNextWindowFocus()` on the frame edit mode is entered.

---

## 2. File-by-file breakdown

### `AuraHud.csproj`
`Dalamud.NET.Sdk/15.0.0` project. The SDK picks the target framework, references Dalamud/ImGui/Lumina/ClientStructs and wires up the packager. Enables nullable, implicit usings and unsafe code. If SDK 15.x is unavailable to you, the manifest's `DalamudApiLevel` is what Dalamud checks, but confirm the generated manifest next to the built DLL.

### `AuraHud.json`
The manifest identifies himarabit as the author, links to the [repository](https://github.com/viviox/AuraHud) and declares API 15. Keep the generated manifest beside the DLL.

### [`Plugin.cs`](src/Plugin.cs)
- `Plugin : IDalamudPlugin`, the composition root. `[PluginService]` static properties (injected before the constructor body runs) supply the Dalamud services; everything else receives its dependencies through constructors.
- Constructs, in order: `Configuration` (loaded) → `Loc.Apply` → `FontManager` → `GameData` → `SoundService` → `TriggerEngine` → `OverlayRenderer` → `ConfigWindow`.
- Hooks `UiBuilder.Draw`, `OpenConfigUi`, `OpenMainUi`; registers `/aurahud` (`unlock`, `lock`, `toggle`, default = config window).
- `Dispose` unhooks everything, disposes windows/engine/fonts and saves the config.

### [`Configuration.cs`](src/Core/Configuration.cs)
- **Enums:** `LanguageSetting`, `TriggerType`, `ShowWhen`, `Comparison`, `DisplayMode`, `SweepStyle`, `GroupDirection`, `CombatRequirement`, `DutyRequirement`, `PvpRequirement`, `GroupSort`, `GlowStyle`, `SoundSource`, `HighlightKind`.
- **Models (public fields, so ImGui can `ref` them and Newtonsoft serializes them without attributes):** `TriggerConfig`, `HighlightCondition`, `HighlightConfig`, `SoundConfig`, `DisplayConfig`, `LoadConditions`, `AuraGroup`, `Aura`.
- **`Configuration : IPluginConfiguration`:** `Enabled`, `Language`, `SnapToGrid`, `GridSize`, `Auras`, `Groups` (persisted); `Unlocked`, `SelectedAura`, `SelectedGroup`, `RequestedTab` (`[JsonIgnore]`, runtime only). `Save()` via `IDalamudPluginInterface`.
- **`AuraIO`:** export/import (`"AH1:"` + Base64(Deflate(JSON))), `Clone`. See [3.5](#35-config-picker-presets-and-localization).
- `HighlightConfig.LegacyGlow` is a write-only private property that maps an old `Glow: false` to `GlowStyle.None` on load and is never written back.

### [`Localization.cs`](src/UI/Localization.cs)
- **`Loc`:** `Apply(setting, clientLanguage)`, `T(key)`, `TF(key, args)`, `Enum<T>(value)` (key = `TypeName.Value`). ~180 keys in one in-code table of `(en, zh)` tuples; missing keys return the key itself.
- **`FontManager`:** builds an `IFontHandle` that merges CJK glyph ranges into Dalamud's default font from the first available system font (`msyh.ttc`, `msyh.ttf`, `simhei.ttf`, `simsun.ttc`, `msjh.ttc`); otherwise keeps the default font. `Push()` returns a scope (no-op if the handle is unavailable). Used by both `ConfigWindow` and `OverlayRenderer`.

### [`JobData.cs`](src/Data/JobData.cs)
- `JobRole` enum, `JobInfo` record (`Id`, `Abbr`, `Role`, English/Chinese names, localized `Name`).
- `JobData.Roster`: 21 combat jobs + BLU, grouped by role. `Find(id)`, `FindAbbr(abbr)`.
- `PresetSet` stores three arrays of row IDs for each role and job. These reference cooldown actions, self statuses and target statuses respectively. Names in comments are for review only.

### [`GameData.cs`](src/Data/GameData.cs)
- `GameEntry(Id, Name, Icon, Category)`, `PresetKind`, `ResolvedPreset`.
- Constructor (main thread): reads `ClassJob` for abbreviations and parent classes.
- `BuildIndex()` reads client-language sheets on a worker. It links GeneralAction to Action, includes PvP follow-ups, and allows verified PvE transformations with no hotbar assignment. Sprint uses Action 3 in PvE and 29057 in PvP.
- `MatchesJob(category, job)` (base-class aware; categories covering > 24 jobs are ignored as non-job-specific), `GetPresets(job)`, `PresetStatusIds(job)`, fallback preset builder, per-id `Action()/Status()` caches, `GetIcon(iconId)`.

### [`TriggerEngine.cs`](src/Core/TriggerEngine.cs)
- **`AuraState`:** per-aura snapshot (visibility, active, highlight, timers, stacks, charges, icon, label) plus edge-detection/effect-timing fields that survive `Reset()` (`Primed`, `PrevCharges`, `PrevActive`, `TriggerTime`, `LastSoundTime`, `DummyCycle`).
- **Gauge system:** `GaugeKind`, `GaugeDef` record, `TriggerEngine.Gauges` registry (90 metrics, 21 jobs), `FindGauge`, reflection-based `TryReadGauge`.
- **Evaluation:** `Evaluate` → `EvalCooldown` / `EvalTargetHp` / `EvalTargetCast` / `EvalStatus` / `EvalGauge`, `EvalHighlight`, `LoadOk`, `CheckTriggerEdge`, `FillDummy` (edit-mode previews), `Now` (engine clock shared with the renderer).
- Dependencies: `GameData`, `SoundService`, Dalamud services, `ActionManager`.

### [`SoundService.cs`](src/Core/SoundService.cs)
`Play(SoundConfig)`, `PlayGame(id)` (`UIGlobals.PlaySoundEffect`, try/catch, disables itself after one failure), `PlayFile(path)` (WinMM `PlaySoundW`, `SND_ASYNC`), `IsValidWav(path)`.

### [`OverlayRenderer.cs`](src/UI/OverlayRenderer.cs)
- **Live mode:** `DrawLive` + `BuildLayout` (group layout) → `DrawAura` → `DrawIcon` / `DrawBar` + effects (`DrawRadialSweep`, `DrawMarchingAnts`, `DrawSparks`, `DrawHalo`, `DrawFlash`).
- **Edit mode:** `DrawEditMode` (canvas window) → interaction pass (`InteractAura`, `InteractGroup`, `HandleHits`) and draw pass (`DrawEditAura`, `DrawEditGroup`, `DrawChrome`, `DrawBanner`). Drag state machine, snapping, aspect locks, selection sync.

### [`ConfigWindow.cs`](src/UI/ConfigWindow.cs)
`Window` subclass. Top bar (edit toggle, snap/grid), manual tab strip (Auras / Groups / Settings), aura list + editor (Trigger, Display, Highlight, Load, Sound tabs), group editor, settings, import/export via clipboard, modal Action/Status **picker** (job filter) and modal **presets drawer**.

---

## 3. Feature inventory

### 3.1 Trigger engine

| Trigger | Behaviour |
|---|---|
| **Action cooldown** | `ActionManager`: adjusted action id (follows combos/upgrades), `IsRecastTimerActive`, `GetRecastTime` (full cycle for all charges), `GetRecastTimeElapsed`, `GetMaxCharges(id, 0)`. Per-charge time = `total / maxCharges`; `Charges = floor(elapsed / per)`; remaining = `per − elapsed % per`. `Usable` = `GetActionStatus(...) == 0` evaluated against the current target (so it includes range, and is false while on cooldown). Multi-charge actions show a charge badge. |
| **Target HP threshold** | `IBattleChara.CurrentHp / MaxHp`; active when `% < threshold`; label `"NN%"`; icon from a user-chosen action. |
| **Target cast** | `IsCasting`, `CastActionId` (0 = any), remaining from `TotalCastTime − CurrentCastTime`; icon of the cast action. |
| **Target debuff** | Status on target by id; optional "only mine" (`SourceId == player.EntityId`); optional `Param` filter (full `Param` compared). |
| **Player status** | Status on local player; remaining time (0 = permanent/no timer); stack count = `Param & 0xFF`; `Param` filter for mechanic markers. Progress uses a per-aura peak-remaining tracker. |
| **Job gauge** | 90 metrics across PLD WAR DRK GNB, WHM SCH AST SGE, MNK DRG NIN SAM RPR VPR, BRD MCH DNC, BLM SMN RDM PCT (BLU has none). Kinds: `Value`, `Timer` (ms→s), `Flag`, `BitCount`. Compared with at-least / at-most threshold. BLM Polyglot max = 3. |
| **Show when** | Always / while active / while inactive / near-ready alert. |
| **Highlight conditions** | remaining below, charges at max (overcap), target HP below, action usable, target casting (id or any), stacks/gauge at least; combined with AND or OR. |
| **Load conditions** | ClassJob list (empty = all), area, combat state, duty state (`BoundByDuty`, `BoundByDuty56`, `BoundByDuty95`). |

### 3.2 Visual display and effects

- **Icon mode:** square slot with a centered fitted texture or forced square, radial or vertical cooldown sweep, centered timer, stack/charge badge, border.
- **Bar mode:** optional icon, fill bar with custom color, name left, timer right.
- **Text scaling:** `TextScale` × per-element `TimerTextScale` / `StackTextScale`, also scaled by element size.
- **Glow styles** (`GlowStyle`): *None*; *Marching Ants* (dashes over a faint secondary border); *Orbiting Sparks* (8 AutoCast-style sparks with tails, alternating primary/secondary); *Soft Halo* (6 layered rounded rects, breathing); *Flash Burst* (interior flash + two expanding rings on the ready edge, independent of highlight conditions). Parameters: primary/secondary color, thickness, speed (style-specific), flash duration.
- **Ready Pop:** damped scale bounce on the ready edge (scale, duration).
- **Pulse** (continuous scale while highlighted) and **Tint** (colored overlay / bar color blend while highlighted).
- **Inactive dimming:** brightness multiplier + a gray veil approximating desaturation (no shader is available). "Inactive" = cooldown with no charge available, or any other trigger that is not active.

### 3.3 Audio alerts

- `CheckTriggerEdge` recognizes natural charge gains and inactive-to-active transitions. The first sample primes history without a sound or burst. `VisibleOnly` gates playback after visibility is known. Automatic WAV and game alerts are throttled separately at 250 ms and 100 ms.
- **Game UI sounds:** `UIGlobals.PlaySoundEffect(id)`, dropdown 1–16 plus a custom id box; wrapped in try/catch, disabled for the session after one failure.
- **WAV files:** absolute `.wav` path validated for existence, played with WinMM `SND_ASYNC` (never blocks the game thread). WinMM plays one async sound at a time and offers no volume control.
- **Test button** in the Sound tab always plays.

### 3.4 Layout and edit mode

- **Unlock / Edit Layout:** big toggle in the config window, `/aurahud unlock|lock`, and an on-screen Lock banner. All auras (even disabled ones, bypassing load conditions) are shown with animated dummy timers, charges and periodic ready/flash previews.
- **Canvas:** one transparent full-viewport window with two `InvisibleButton`s per element.
- **Hit-test priority:** ImGui gives hover to the *first submitted* item under the mouse, so (a) the **resize grip is submitted before the body**, (b) the **selected element is submitted before others**, and (c) the banner button is submitted first of all. Because submit order and paint order differ, edit mode runs an *interaction pass* (selected first) and a *draw pass* (selected last / on top).
- **Grip:** 16×16 hit square centered on the bottom-right corner (extends outside the box), visible corner handle, `ResizeNwse` cursor; body shows `ResizeAll`. While the grip is hovered or active, move logic is skipped entirely.
- **Mechanics:** movement and resize accumulate `io.MouseDelta` into raw values; snapping (1 px, or the grid size) is applied to the result, so no sub-pixel drift is lost. Positions are clamped to keep ≥ 24 px on screen.
- **Aspect:** icons stay square; bars resize freely, **Shift** locks the starting aspect ratio.
- **Groups:** dragging the group box moves its anchor; dragging its grip scales every member's icon/bar size by one factor computed from the members' *starting* sizes (no compounding). Empty groups show a small grabbable box.
- **Selection sync:** clicking an element selects it in `ConfigWindow` (shared `Configuration.SelectedAura/SelectedGroup`) and requests the matching tab; clicking a member inside a group selects both. Numeric fields (X/Y, sizes) read the same fields and stay live.
- **Dynamic groups** support fixed, FIFO and remaining-time order. Only visible members take space. Hiding clears `ShownAt`. Live movement interpolates over 0.12 s by default. Editing shows every member in fixed order. Managed groups supply rules and appearance at runtime, with optional sound overrides.
- **Persistence:** saved once the mouse is released.

### 3.5 Config, picker, presets and localization

- **Load tab:** toggle buttons for every combat job grouped by role (Tank, Healer, Melee DPS, Physical Ranged DPS, Magical Ranged DPS) with localized names, "Add current job", "Clear", plus area, combat and duty combos.
- **Picker** searches by localized name or ID, with 80 results per page. Filter by job, include shared actions and choose PvE, PvP or both. In PvP-only scope, an empty action slot defaults to setting the aura to PvP only. Status filtering combines categories with validated `PresetStatusIds`.
- **Presets drawer:** job list by role → entries grouped as cooldowns / self buffs & procs / target DoTs & debuffs, plus the job's gauges. One click creates an aura loaded only on that job; "Add all" per group. Flags default to lit/dim icons. Other new gauges use small bars with icons.
  - The PvE-only checkbox also applies to gauge presets. Rows resolve by ID on the current client. Missing names, missing IDs, PvP actions and placeholder icons are skipped with a warning once per sheet and ID.
  - An incomplete index or missing job set activates the fallback. It retains validated entries and adds up to 20 longer PvE actions (at least 25 s, cooldown group other than 58) with matching self-status names where available.
- **Localization:** `en-US` / `zh-CN`, Auto uses `IClientState.ClientLanguage` (`ChineseSimplified` → zh-CN, otherwise en-US), manual override in Settings. Plugin UI labels are bilingual; **game data names follow the client's data language** (a global client has no Chinese names). CJK glyphs via `FontManager`.
- **Import/export:** `"AH1:" + Base64(Deflate(JSON))` of a `Bundle { Auras, Groups, StatusBars, PartyAlerts, Settings }`. Full backup includes empty groups, status bars, party panels and preferences. A single export carries only its referenced group. Import appends in list order and restores preferences only into an empty layout. The schema stays local. WAV paths are omitted on export. Copy to clipboard / paste from clipboard.
  - Safety: Newtonsoft default `TypeNameHandling.None`; 4 MB decompression cap; all aura/group ids regenerated; group links remapped; **sound file paths cleared** and `File` sources reset on import.
- **Persistence:** config saved debounced on mouse release (`ConfigWindow`, `OverlayRenderer`) and on dispose.

---

### 3.6 Status bars, icons and selection

- `StatusSnapshots.cs` extends the engine. It enumerates the local status list once for all eligible bars per update. The renderer receives values and cached strings, never a game object or status pointer. `SourceId` is matched directly to `EntityId`. Unknown source names fall back to the numeric ID.
- `StatusBars.cs` holds filters, sorting, wrapping, hover timing and icon fitting. Application order is first observed per status, source and duplicate occurrence. Refreshes between ticks cannot be distinguished. Permanent statuses sort as infinite duration. Food (Status 48) and FC statuses have a separate filter. Stack badges use the low parameter byte only for stackable rows, bounded by MaxStacks.
- `PartySnapshots.cs` polls at most eight IPartyList members every 100 ms while any panel is loaded. It checks both HP readings, entity identity, territory and the IBattleChara before reading StatusList. Role numbering follows the party service order. The [ClassJob sheet](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/en/ClassJob.csv) maps 1 to tank, 2 and 3 to DPS and 4 to healer.
- `PartyAlerts.cs` counts distinct live recipients before filtering each panel. The [Chinese](https://github.com/thewakingsands/ffxiv-datamining-cn/blob/master/Status.csv) and [English](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/en/Status.csv) sheets identify 811 as Walking Dead (cumulative healing), and 1769 and 5473 as full-heal Doom. Other Doom IDs require CanDispel or an explicit rule. Multiple applications on one member use the highest stack count, then shortest timer.
- `PartyEditor.cs` edits panel rules and reads a bounded in-memory history. `PartyOverlay.cs` renders on the background list and shares the hover window. Only a live row intersecting the screen can consume a new sound edge. Baselines reset on context changes and duty start, wipe or recommence. Sampling cannot distinguish removal and reapplication between polls.
- `StatusText.cs` extracts plain text from Lumina SeStrings, including line breaks. `StatusOverlay.cs` draws live rows on the background list. Only edit mode uses invisible buttons. Hover uses screen coordinates, suppresses while dragging and presents a no-input, non-focusing window. The state resets on hover target changes.
- `GaugeIcons.cs` and the [mapping table](GAUGE_ICONS.md) cover all 90 metrics. `GameData.ResolveIcon` handles replacements without changing trigger IDs. `IconArt.cs` shares fitted drawing, texture fallback and semantic vector symbols across lists and overlays.
- `ConfigManagement.cs` shares a confirmation modal across context menus and cross-tab selections. `RemovalPlan` separates explicitly selected auras from remaining group members. Removal also invalidates selection, peak timers, snapshots, hover and interpolation caches.
- Two-row mode is opt-in for the All filter. `Collect` sorts and caps positive and negative statuses independently, then stores buffs followed by debuffs. `StatusLayout` maps that snapshot into two blocks with a common frame, per-line wrapping and a measured timer strip. Reversing the visual order leaves the snapshot intact. Empty blocks reserve one line by default. The same layout feeds edit dragging and live rendering. Hover uses the final fitted icon rectangle.
- `tests/RoundTrip.csproj` links the production models, icon mapping and plain-text extractor for offline regression checks with the actual Lumina and Newtonsoft.Json dependencies. It covers mixed legacy and split bars, sorting, wrapping, alignment, empty rows, timer spacing and hover bounds.

## 4. Design decisions, constraints and known quirks

### 4.1 Targets and conventions
- Dalamud API 15, `Dalamud.Bindings.ImGui` (not `ImGuiNET`), ClientStructs for `ActionManager`/`UIGlobals`, Lumina `Sheets` row structs.
- Public **fields** in config models (rather than properties) so `ref aura.Display.IconSize` works in ImGui code; Newtonsoft serializes them directly. `System.Numerics` vectors are serialized as `{X,Y(,Z,W)}`; System.Text.Json is deliberately not used (it ignores fields by default).
- ImGui id hygiene: every localized label gets an explicit `##id` suffix, because labels change with language.
- Tabs in the config window are a manual button strip (so on-screen clicks can switch tabs); the editor's inner tabs use the native tab bar.
- `Unlocked` and selection are never persisted; edit mode always starts locked.

### 4.2 Performance
- Lumina lookups, icons and filtered picker results are cached; indices are built once off-thread.
- Evaluation samples all eligible auras before emitting alerts so multiple simultaneous resets can suppress the entire frame.
- Reflection gauge reads (`MethodInfo.Invoke` + `PropertyInfo.GetValue`) happen per tick only for auras that use a gauge trigger; boxing allocations are small but non-zero.
- Edit mode allocates a little per frame (dictionary clear, list rebuilds); acceptable for a configuration mode.

### 4.3 Area rules, data provenance and limits

`LoadConditions.Area` and `AuraGroup.Area` default to `Any` (0). An explicit group area wins even when group management is off. An unrestricted group inherits the member filter. Other load conditions still apply. The API 15 implementation of `IsPvPExcludingDen` excludes territory 250 from `IsPvP`. AuraHud uses `IsPvP` to include Wolves' Den Pier. Player, job, territory, duty, PvP and edit-mode changes reset snapshots. A rejected load condition clears that aura's edge history.

`NearReadyAlert` admits a charging skill inside its lead window or immediately after a natural recharge for the configured hold. The first sample can display an already approaching cooldown without a burst. A fully charged baseline cannot start a hold. By default only the first usable charge triggers an alert. Abrupt restores suppress alerts for 0.8 s, with group-wide suppression on multiple distinct restores in one frame.

**Data sources.** The [Chinese tables](https://github.com/thewakingsands/ffxiv-datamining-cn) and [international tables](https://github.com/xivapi/ffxiv-datamining) were cross-checked for row identity and icon validity. The 21 job and five role sets contain 293 distinct actions, 274 self statuses and 42 target statuses. No English sheet is required at runtime. Level and traits can change which row applies. A valid sheet entry does not prove the live status ID.

| Deferred status variants | What to verify before adding |
|---|---|
| DRG Nastrond Ready, SMN Crimson Strike Ready | Observe the actual proc ID among same-name rows. |
| RPR Crest of Time Borrowed, DNC Flourishing Fan Dance | Check the shield and proc variants. DNC already includes Threefold Fan Dance. |
| WHM Asylum, SCH Sacred Soil, AST Collective Unconscious, DRK Salted Earth | Distinguish field, caster and recipient statuses. |
| BRD songs and NIN Suiton | Separate historical status rows from current mechanics. Use the song gauge for timing. |

**Gauge registry.** Settings checks reflected getters, return types, enum values and bit masks without reading inactive jobs. The [API](https://dalamud.dev/api/Dalamud.Game.ClientState.JobGauge.Types/Classes/ASTGauge/) defines properties and types. Durations and resource caps depend on game actions and traits. Timers convert milliseconds to seconds. The caps below are display scales, which can exceed the current limit at lower levels or outside a specific buff.

| Job | Metrics | API 15 notes |
|---|---:|---|
| PLD / WAR | 1 / 1 | Oath and Beast use byte values up to 100. |
| DRK | 5 | Darkside uses a 60 s timer for both time and activity. Added Dark Arts. Shadow uses 22 s. |
| GNB | 2 | Ammo caps at 3. The [raw combo state](https://github.com/awgil/ffxiv_bossmod/blob/master/BossMod/Autorotation/Standard/akechi/Tank/AkechiGNB.cs#L440-L446) uses 1 / 2 for Gnashing Fang and 3 / 4 for Reign of Beasts. |
| WHM / SCH / SGE | 3 / 3 / 4 | Signed timers for lily, Seraph and Addersgall use 20 / 22 / 20 s. Addersgall counts up. |
| AST | 14 | Three card slots and crown occupancy, eight individual cards, Astral and Umbral draw states. Astral is zero. |
| MNK / SAM | 3 / 3 | Count the two Nadi and three Sen flags. Chakra can reach 10 during Brotherhood. |
| DRG | 4 | `LOTDTimer` uses 20 s. `EyeCount` is retained for compatibility. |
| NIN / RPR / VPR | 2 / 5 / 3 | Verified Ninki and Kazematoi, shroud resources and 30 s Enshroud, coils and offerings. |
| BRD / MCH / DNC | 3 / 6 / 4 | Repertoire reaches 4 in Army's Paeon. Queen uses 12 s. Robot activity is available. Dancer includes completed steps. |
| BLM | 10 | Polyglot caps at 3. Added fire, ice and Enochian flags. Retired `BLM.Element` has no matching timer. Reselect the metric on old auras. |
| SMN / RDM / PCT | 4 / 3 / 7 | Uses `AttunementTimerRemaining`, byte mana and stacks, and the API spelling `PalleteGauge`. |

**Other limits.** Status stacks use the low byte of `Param`, while filtering compares the full value. Status bar duration is estimated from the highest remaining time observed and pruned on removal. WinMM plays one async WAV at a time with no volume control. Verify game SE numbering locally. Dimming uses a gray overlay. Editing captures the viewport. Chinese glyph coverage depends on installed fonts.

### 4.4 Extension points

| To add… | Touch these places |
|---|---|
| **A trigger type** | `TriggerType` enum + `Loc` enum key → `TriggerConfig` fields → `TriggerEngine.Evaluate` switch + a new `Eval…` method (set `Active`, timers, `IconId`, `Label`, charges if relevant) → `TriggerEngine.FillDummy` icon switch → `ConfigWindow.DrawTriggerTab` case → (edge detection works automatically via `Active`). |
| **A glow style** | `GlowStyle` enum + `Loc` key → a `Draw…` method in `OverlayRenderer` → case in `DrawAura`'s `switch (h.Style)` (or an age-based call like `DrawFlash` for event effects) → parameters in `HighlightConfig` + `ConfigWindow.DrawHighlightTab`. |
| **A sound option** | `SoundSource` enum + `Loc` key → `SoundConfig` fields → `SoundService.Play` switch → `ConfigWindow.DrawSoundTab` case. |
| **A gauge metric / job** | Register the key, exact API type and property, unit, maximum and both display names in `TriggerEngine.Gauges`. Run the gauge check in Settings. |
| **Job presets** | Verify both client sheets, then update ID arrays in `JobData.ByAbbr` or `RolePresets`. Check status targets and the local action variant. |
| **A highlight condition** | `HighlightKind` enum + `Loc` key → `TriggerEngine.EvalHighlight` switch → `ConfigWindow.DrawHighlightTab` switch. |
| **A language** | `UiLanguage` enum, `Loc.Apply`, and a third element in each `Table` tuple (or move the table to resource files; the `Loc.T`/`Loc.Enum` call sites would not change). |

### 4.5 Suggested first checks after a rebuild
1. Drag a small icon by its outside-corner grip: it must resize without moving; overlapping auras must give the click to the selected one.
2. A cooldown aura with a sound: plays once as the cooldown finishes, not at login, never in edit mode.
3. Each glow style, Ready Pop and dimming in edit-mode previews (they cycle every 4 s).
4. Presets drawer and gauge readout for the job you play; `/xllog` for "Gauge metric … unavailable" warnings.
5. zh-CN labels and CJK rendering in the config window and on bar-mode auras.
6. Switch between a town, Wolves’ Den Pier and a PvP match with paired groups. Check visibility, no entry sounds and both groups in edit mode.

## 5. PvP monitors

- `SamuraiThreat.cs` holds the opt-in settings and a pure EntityId-based tracker. Only `Preferences.Samurai` is shared in a full backup. Existing layout append and partial export semantics apply. Sound paths are stripped. A session never enters configuration.
- `SamuraiSnapshots.cs` samples the selected player directly on Framework.Update, then supplements the sample from PlayerObjects. Game target classification, hostile-only target eligibility, flags and Kuzushi sources inform the opponent check. Unknown non-allied selections receive a conservative warning in matches and the duel area. The diagnostics panel shows the evidence, live status IDs and local Lumina rows.
- Chiten is read from StatusList. A first sighting mid-buff displays the active status without inventing a fresh cast. LB observations use typed, read-only BattleChara CastInfo responses and incoming effects on visible players. Source entity and global sequence deduplicate multi-target hits. Initial snapshots establish a baseline. There are no hooks, packet changes, chat parsing, targeting or input changes.
- Missing observations and expired timers are unsafe. The observer cannot read an enemy LB gauge. A missed instant or an early refill can invalidate estimates. Death does not remove an existing LB timestamp. Only [DutyStarted](https://dalamud.dev/api/Dalamud.Plugin.Services/Interfaces/IDutyState/) in the same non-Den PvP territory can start an opening estimate. Neither zoning nor an already active duty qualifies.
- IDs checked in the Chinese and English ClassJob, Action and Status sheets. SAM 34, PvP Chiten 29533 (240 tenths, status 1240), Zantetsuken 29537 (instant), Kuzushi 3202. The [PvP job guide](https://na.finalfantasyxiv.com/jobguide/samurai/) documents Chiten. The configurable LB reference is independent of the Action row recast.
- `PvpEditor.cs` and `SamuraiOverlay.cs` provide independent silent previews, center-relative drag anchors and click-through draw-list effects. Extend the PvP domain with sub-tabs. Keep the Settings navigation item last.

## 6. 长期维护约定

### 6.1 玩家文档与更新日志

- README 正文和 GitHub Release 都写给玩家。每条用一句日常用语讲清改了什么、玩家会看到什么变化或需要做什么。界面名称与插件最新中文文案一致，只有解释改名时才引用旧称。
- README 先讲功能、安装、命令与上手，再放更新记录和备份迁移。最近 3～5 版按新到旧排列，旧版引导至 GitHub Releases。正式发版时移除测试提示和草稿。
- 在 `## 更新记录` 下用 `### 四段版本号` 单独起行，按顺序使用 `#### 新增`、`#### 优化`、`#### 修复`、`#### 升级注意`，没有内容的分类省略。发布前先提交文案，脚本按版本提取该段作为 Release 正文。发布后对照两处内容，切勿用提交列表代替玩家说明。
- 玩家正文和 Release 不放 commit 哈希、类名、方法名、枚举名、JSON 字段名、断言数量、交叉编译过程、SHA256、NuGet 锁文件、NU1004、内部像素公式或本地化键数量。开发校验结果只放交付回复或 README 底部的 `<details>` 开发者折叠区。

### 6.2 导航栏命名与排序

- 监控入口按「功能域 + 监控」命名，一个大类容纳一组相关功能，具体职业或机制放进该类的子区。
- 当前顺序为「自定义监控 → 分组 → 自身状态监控 → 队友监控 → PvP 监控 → 高难监控 → 设置」。新增入口插在「设置」之前，**「设置」永远是最后一项**。调整显示顺序时保留已有页面标识，检查编辑跳转、中文和英文标签。

## 7. 高难监控（导航 ID 6）

- `RaidTimeline.cs` 读取单轴 JSON 和 Cactbot 文本子集，按阶段、事件、ID（无 ID 时用标题）和出现序号生成局部键。基础节点与自定义提示分开保存。更新基础轴时保留提醒、布局和补过的锚点，重复锚点数量变化时将不确定的绑定留给用户核对。全量备份和单轴分享都限制为 4 MiB，重新生成时间轴和提示的 GUID，保留轴内引用并清理 WAV 路径。一个副本同时启用一条轴。
- `RaidClock.cs` 只处理时间、窗口、跳转与提醒边沿。单参数窗口为总宽度，缺省为前后各 2.5 秒。整体偏移只改变显示及提醒时间。普通校准不重复播放，明确回跳可重开一轮。拖动模拟进度不补播跨过的提醒。
- `RaidSnapshots.cs` 在匹配副本进入战斗时启动，每约 80 毫秒轮询可见战斗对象，包括不可选中单位。只读读条、动作回执、命中效果和状态变化，另收取进入 NPC 聊天频道的台词。以动作序列和短时间窗口去重。仅保留最近 200 条内存记录。副本团灭、重新开始、完成、切图或手动重置时清理计时，转场和脱战本身不清零。
- `RaidEditor.cs` 负责导入、选择方案与模拟，`RaidOverlay.cs` 仅用绘制列表显示提醒，只有布局解锁时使用现有拖动和吸附逻辑。普通战斗没有点击交互或场地标记。
- 高难时间轴的机制、锚点、底表提示和个人提醒统一在网页编辑。完整 JSON 通过“导入新时间轴”加载，AH1 只同步个人方案和跳过范围。本机卡片与音效保留在设置中。
- `RaidReplay.cs` 按选中的跳过段构造临时读条与结算，交由实战使用的 `RaidClock.Sync` 和卡片时钟处理。回放不写入战斗记录和存档。双分支用例见 [演练样例](tests/fixtures/FRU-Rehearsal.json) 和 `tests/ReplayTests.cs`。
- 原轴出处、转换说明和授权见 [timelines/NOTICE.md](timelines/NOTICE.md)。更新预设时核对上游版本后运行 `dotnet run --project tests/RoundTrip.csproj -- --convert-raid dragonsongs_reprise_ultimate.txt futures_rewritten.txt timelines`，检查待补行，重跑不带参数的离线测试。正式版更新说明按第 6 节编写。
