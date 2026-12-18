using System.Text.Unicode;
using Dalamud.Game;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AuraHud;

public enum UiLanguage { EnUS, ZhCN }

/// <summary>
/// Tiny in-code localisation table (en-US / zh-CN). Swap for .resx/JSON later if the table grows;
/// the call sites (<c>Loc.T("key")</c>, <c>Loc.Enum(value)</c>) would not change.
/// </summary>
public static class Loc
{
    public static UiLanguage Current { get; private set; } = UiLanguage.EnUS;

    /// <summary>Resolve the effective UI language from the user setting and the game client language.</summary>
    public static void Apply(LanguageSetting setting, ClientLanguage client)
    {
        Current = setting switch
        {
            LanguageSetting.English => UiLanguage.EnUS,
            LanguageSetting.ChineseSimplified => UiLanguage.ZhCN,
            // Auto: Simplified Chinese client -> zh-CN, everything else -> en-US.
            // (Compared by name so this also compiles on builds where the enum member differs.)
            _ => client.ToString() == "ChineseSimplified" ? UiLanguage.ZhCN : UiLanguage.EnUS,
        };
    }

    public static string T(string key)
    {
        if (!Table.TryGetValue(key, out var e)) return key;
        return Current == UiLanguage.ZhCN && e.zh.Length > 0 ? e.zh : e.en;
    }

    /// <summary>Localised enum value, key format: <c>TypeName.Value</c>.</summary>
    public static string Enum<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        var key = $"{typeof(TEnum).Name}.{value}";
        return Table.ContainsKey(key) ? T(key) : value.ToString();
    }

    public static string TF(string key, params object[] args) => string.Format(T(key), args);

    private static readonly Dictionary<string, (string en, string zh)> Table = new()
    {
        // Tabs & buttons
        ["tab.auras"] = ("Custom Monitors", "自定义监控"),
        ["tab.groups"] = ("Groups", "分组"),
        ["tab.bars"] = ("Self Status", "自身状态监控"),
        ["tab.party"] = ("Party Monitors", "队友监控"),
        ["tab.pvp"] = ("PvP Monitors", "PvP 监控"),
        ["sam.module"] = ("Enemy Samurai · Chiten / Zantetsuken", "敌方武士 · 地天/斩铁剑威胁"),
        ["sam.enable"] = ("Enable Samurai alerts", "启用武士威胁提醒"),
        ["sam.den"] = ("Include Wolves' Den Pier", "包含狼狱停船场"),
        ["sam.clear"] = ("Clear match history", "清空本局追踪记录"),
        ["sam.tracked"] = ("Samurai observed this match  {0}", "本局已观测武士  {0} 名"),
        ["sam.debug"] = ("Live diagnostics", "实时诊断"),
        ["sam.moduleState"] = ("Monitor · {0}", "模块 · {0}"),
        ["sam.off"] = ("Plugin disabled", "插件总开关关闭"),
        ["sam.disabled"] = ("Samurai monitor disabled", "武士监控未启用"),
        ["sam.outside"] = ("Outside PvP", "当前不在 PvP 区域"),
        ["sam.excluded"] = ("Wolves’ Den excluded", "已排除狼狱停船场"),
        ["sam.loading"] = ("Loading or no local player", "切图中或本地玩家不可用"),
        ["sam.running"] = ("Active", "已激活"),
        ["sam.previewing"] = ("Layout editing or preview is overriding the live display.", "解锁或预览中，屏幕显示与下方实时判定可能不同。"),
        ["sam.readError"] = ("Incomplete sample. Retrying next frame. See /xllog.", "本帧读取不完整，将自动重试，详见 /xllog。"),
        ["sam.table"] = ("Resolved by matching EntityId", "按 EntityId 从对象表补查"),
        ["sam.direct"] = ("Direct target", "直接读取当前目标"),
        ["sam.gate"] = ("Opponent accepted={0} · {1}", "敌方武士通过={0} · {1}"),
        ["sam.noTarget"] = ("No target or unavailable object", "未选中目标或对象不可读"),
        ["sam.noBattle"] = ("Target does not implement IBattleChara", "目标无法转换为 IBattleChara"),
        ["sam.badId"] = ("Invalid EntityId", "实体 ID 无效"),
        ["sam.self"] = ("Local player", "目标是自己"),
        ["sam.notPlayer"] = ("Not a player character", "目标并非玩家角色"),
        ["sam.notSam"] = ("Expected ClassJob 34", "职业不符，武士应为 34"),
        ["sam.dead"] = ("Dead or HP zero", "已倒地或 HP 为 0"),
        ["sam.enemy"] = ("Game target category is Enemy", "游戏目标分类为 Enemy"),
        ["sam.attackTarget"] = ("Eligible for hostile-only targeting", "通过仅敌方技能的目标检查"),
        ["sam.source"] = ("Applied Kuzushi to you", "该目标是自身崩破的来源"),
        ["sam.grouped"] = ("Party or alliance member", "小队或团队成员"),
        ["sam.hostile"] = ("Hostile flag set", "敌对标记成立"),
        ["sam.friendly"] = ("Game reports a friendly target", "游戏目标分类为友方"),
        ["sam.uncertain"] = ("Unconfirmed relation, treating selected PvP Samurai as a potential threat", "阵营未明，按选中的 PvP 武士保守预警"),
        ["sam.noEvidence"] = ("No evidence of hostility here", "当前区域缺少敌对证据"),
        ["sam.ids"] = ("Target StatusId · {0}", "目标 StatusId · {0}"),
        ["sam.marks"] = ("Your Kuzushi StatusId · {0}", "自身崩破 StatusId · {0}"),
        ["sam.result"] = ("Threat · {0} · {1}", "威胁档位 · {0} · {1}"),
        ["sam.forced"] = ("Chiten with cooldown warnings enabled", "地天生效，已开启冷却期强制警告"),
        ["sam.combo"] = ("Chiten active and LB possible or due soon", "地天生效且 LB 可能有或临期"),
        ["sam.mark"] = ("Kuzushi with a potentially dangerous source", "自身崩破的来源仍有威胁或不明"),
        ["sam.suppressed"] = ("Chiten during estimated LB safety window, tag only", "地天处于 LB 估算安全期，仅显示标签"),
        ["sam.estimate"] = ("Based on the LB estimate below", "按下方 LB 估算判定"),
        ["sam.noTag"] = ("No monitored target · no LB or Chiten tag", "无有效监控目标，隐藏 LB 和地天标签"),
        ["sam.sheets"] = ("Installed Lumina rows (— unavailable)", "本机 Lumina 表（— 表示未读到）"),
        ["sam.hint"] = ("Estimates only. The enemy LB gauge is hidden. Out-of-range attacks can be missed and a green timer can end early. Only your target and Kuzushi on you are shown.", "仅供估算，无法读取敌方 LB 槽。远处动作可能漏记，绿灯期间也可能提前充满。仅显示当前目标和自身崩破。"),
        ["sam.preview"] = ("Silent preview · 6 s. Unlock to drag the warning and tag.", "静音预览 6 秒。解锁后可分别拖动警告文字与状态标签。"),
        ["sam.lethal"] = ("Lethal combo", "致命组合"),
        ["sam.kuzushi"] = ("Kuzushi", "崩破警戒"),
        ["sam.silent"] = ("Chiten + LB cooling", "地天生效 + LB 冷却（静默）"),
        ["sam.red"] = ("Unknown", "红灯 · 未知"),
        ["sam.yellow"] = ("Soon", "黄灯 · 临期"),
        ["sam.green"] = ("Cooling", "绿灯 · 冷却"),
        ["sam.stop"] = ("End preview", "结束预览"),
        ["sam.low"] = ("Low flash · slow breathing", "低闪烁模式（缓慢呼吸）"),
        ["sam.always"] = ("Warn on Chiten even during estimated LB cooldown", "LB 估算冷却中仍对地天弹警告"),
        ["sam.fallback"] = ("Check other or unknown Kuzushi sources when target differs", "崩破来源与目标不符或未知时也警戒"),
        ["sam.show"] = ("Show short Kuzushi message", "显示崩破简短提示"),
        ["sam.lb"] = ("LB reference duration", "LB 参考冷却时长"),
        ["sam.open"] = ("Opening window (0 = off)", "开局安全期（0 关闭）"),
        ["sam.buffer"] = ("Amber buffer", "临期变黄缓冲窗口"),
        ["sam.chiten"] = ("Chiten reference duration", "地天参考冷却时长"),
        ["sam.startHint"] = ("The opening estimate requires a live Duty Start outside the Den. Joining late, reloading or clearing history provides no opening window. Chiten is tracked independently.", "仅现场收到正式开战信号才启用开局估算。狼狱、中途加入、重载或清空记录后不补算。地天单独判断。"),
        ["sam.warningPos"] = ("Warning offset from center", "警告相对屏幕中心偏移"),
        ["sam.tagPos"] = ("Tag offset from center", "标签相对屏幕中心偏移"),
        ["sam.warningSize"] = ("Warning font", "警告字号"),
        ["sam.warningHandle"] = ("Samurai warning", "武士威胁警告"),
        ["sam.tagHandle"] = ("Samurai status", "武士状态标签"),
        ["sam.tagSize"] = ("Tag font", "标签字号"),
        ["sam.opacity"] = ("Text and tag opacity", "文字与标签透明度"),
        ["sam.width"] = ("Edge width", "边框宽度"),
        ["sam.alpha"] = ("Maximum edge opacity", "边框最大透明度"),
        ["sam.hz"] = ("Lethal pulse frequency", "致命闪框频率"),
        ["sam.lethalSound"] = ("Lethal combo sound", "致命闪框音"),
        ["sam.kuzushiSound"] = ("Kuzushi sound", "崩破轻提示音"),
        ["sam.soundHint"] = ("Plays once on entering this alert. Preview and edit mode are silent.", "进入该警戒时播放一次，预览和编辑期间不自动播放。"),
        ["sam.dangerText"] = ("CHITEN! Stop attacking · LB possible", "地天！停手 · 可能有斩铁剑"),
        ["sam.overrideText"] = ("CHITEN! Stop attacking · LB cooling", "地天！停手 · LB 估算冷却中"),
        ["sam.markedText"] = ("Kuzushi · Watch for Zantetsuken", "你有崩破 · 警惕斩铁剑"),
        ["LbEstimate.Unknown"] = ("LB · Possible", "LB · 可能有"),
        ["LbEstimate.Soon"] = ("LB · Soon ~{0}s", "LB · 临期 ~{0}秒"),
        ["LbEstimate.Cooling"] = ("LB · Cooldown ~{0}s", "LB · 冷却 ~{0}秒"),
        ["LbEstimate.Opening"] = ("LB · Opening ~{0}s", "LB · 开局安全 ~{0}秒"),
        ["sam.active"] = ("Chiten · Active", "地天 · 生效"),
        ["sam.ready"] = ("Chiten · Possible", "地天 · 可能有"),
        ["sam.cooling"] = ("Chiten · Cooldown ~{0}s", "地天 · 冷却 ~{0}秒"),
        ["SamuraiLevel.Hidden"] = ("Hidden", "隐藏"),
        ["SamuraiLevel.Lethal"] = ("Lethal", "致命组合"),
        ["SamuraiLevel.Kuzushi"] = ("Kuzushi", "崩破警戒"),
        ["SamuraiLevel.Red"] = ("Possible", "可能有"),
        ["SamuraiLevel.Yellow"] = ("Soon", "临期"),
        ["SamuraiLevel.Green"] = ("Cooling", "冷却"),
        ["PartyRole.Any"] = ("All roles", "全部职能"),
        ["PartyRole.Tank"] = ("Tank", "坦克"),
        ["PartyRole.Healer"] = ("Healer", "治疗"),
        ["PartyRole.Dps"] = ("DPS", "输出"),
        ["PartyTier.Ignore"] = ("Ignore", "忽略"),
        ["PartyTier.T1"] = ("T1 Critical", "T1 危急"),
        ["PartyTier.T2"] = ("T2 Warning", "T2 预警"),
        ["PartyStyle.Compact"] = ("Compact list", "紧凑提醒条"),
        ["PartyStyle.Icons"] = ("Icons", "图标"),
        ["PartyReason.Matched"] = ("Matched", "命中"),
        ["PartyReason.Unclassified"] = ("No matching rule", "未命中规则"),
        ["PartyReason.Blocked"] = ("Blocked by ID", "黑名单"),
        ["PartyReason.Crowd"] = ("Group suppression", "同状态多人降噪"),
        ["PartyReason.Permanent"] = ("Permanent", "永久状态"),
        ["PartyReason.Role"] = ("Role excluded", "职能不符"),
        ["PartyReason.Self"] = ("Self excluded", "排除自己"),
        ["PartyReason.Stacks"] = ("Below stack threshold", "未达层数"),
        ["PartyReason.Limit"] = ("Beyond display limit", "超出显示上限"),
        ["PartyReason.Inactive"] = ("Panel inactive", "面板未加载"),
        ["party.new"] = ("Create from a preset", "从预设新建面板"),
        ["party.general"] = ("Party emergencies", "全队急救通用"),
        ["party.tanks"] = ("Tank vulnerability", "仅看坦克易伤"),
        ["party.delete"] = ("Delete panel “{0}” and its rules?", "删除面板“{0}”及其规则？"),
        ["party.monitor"] = ("Monitor", "监控"),
        ["party.rules"] = ("ID rules", "黑白名单"),
        ["party.history"] = ("Recent statuses", "近期记录"),
        ["party.style"] = ("Layout", "显示模式"),
        ["party.up"] = ("Grow upwards", "向上扩展"),
        ["party.nick"] = ("Show short names", "显示简短昵称"),
        ["party.cues"] = ("Cues", "闪光与音效"),
        ["party.flash"] = ("Flash on new applications and stack increases", "新增或升层时闪光"),
        ["party.warn"] = ("Also flash and play sounds for T2", "T2 也触发闪光和音效"),
        ["party.soundHint"] = ("Only visible new alerts and stack increases can play a sound. Editing, loading and reset baselines are silent.", "仅实际显示的新提醒或层数升高时可响。编辑、加载及重置时不响。"),
        ["party.intro"] = ("Create a panel and unlock to position it. Only your party is sampled. Hidden when empty. T/H/D numbers follow party order, not assignments.", "新建面板后解锁定位，无命中时完全隐藏。仅采集本小队。T/H/D 编号按小队顺序生成，不代表实际分工。"),
        ["party.self"] = ("Include self", "包含自己"),
        ["party.dispel"] = ("T1 · Dispellable debuffs (cyan border)", "T1 · 可驱散减益（青色描边）"),
        ["party.emergency"] = ("T1 · Walking Dead and full-heal Doom (811, 1769, 5473)", "T1 · 暗骑濒死与需奶满的死宣（811、1769、5473）"),
        ["party.vuln"] = ("T2 · Vulnerability", "T2 · 易伤"),
        ["party.damage"] = ("T2 · Damage over time / reduced healing", "T2 · 持续掉血 / 治疗降低"),
        ["party.crowd"] = ("Suppress at (0 = off)", "同状态人数阈值（0 关闭）"),
        ["party.countHint"] = ("Count distinct living party members before role filtering. Unmatched statuses are hidden. Red signals T1, amber T2.", "按全队可见存活人数去重计数，再筛选职能。未命中规则的状态不显示。红色代表 T1，琥珀色代表 T2。"),
        ["party.words"] = ("Name contains (comma-separated)", "名称关键词（逗号分隔）"),
        ["party.exclude"] = ("Exclude words", "排除词"),
        ["party.stacks"] = ("Minimum stacks", "最小层数"),
        ["party.global"] = ("All zones", "全部区域"),
        ["party.ruleHint"] = ("Rules belong to this panel. Blocks always win. A zone allow rule replaces the global tier and may restrict roles. Permanent and crowd filters still apply.", "规则仅用于本面板。黑名单优先，副本白名单优先于全局白名单，可限定职能。永久及多人过滤仍生效。"),
        ["party.area"] = ("Territory ID (0 = all)", "副本 ID（0 为全局）"),
        ["party.statusId"] = ("Status ID", "状态 ID"),
        ["party.here"] = ("Use current zone", "填入当前副本"),
        ["party.tier"] = ("Priority", "判定"),
        ["party.role"] = ("Only for", "限定职能"),
        ["party.save"] = ("Add / replace rule", "添加或覆盖规则"),
        ["party.edit"] = ("Edit", "编辑"),
        ["party.historyHint"] = ("Last 200 status and zone pairs, held in memory while monitoring. Verdict uses this panel and the last observed target. Zone actions use the recorded zone even after leaving.", "仅在内存中记录最近 200 条状态与区域组合。按本面板规则和最近命中者判定。副本操作绑定记录中的区域，离开后仍有效。"),
        ["party.search"] = ("Name / ID / zone", "名称 / ID / 副本"),
        ["party.clear"] = ("Clear history", "清空记录"),
        ["party.local"] = ("Scope T1/T2 to recorded zone", "T1/T2 仅限记录副本"),
        ["party.fixed"] = ("Not dispellable", "不可驱散"),
        ["party.peak"] = ("Peak {0} · {1} {2} · {3}", "峰值 {0} 人 · {1} {2} · {3}"),
        ["party.t1"] = ("Set T1", "设为 T1 高危"),
        ["party.t2"] = ("Set T2", "设为 T2 预警"),
        ["party.block"] = ("Block globally", "全局忽略"),
        ["party.blockHere"] = ("Block in this zone", "仅该副本忽略"),
        ["party.territory"] = ("Territory ID  {0}", "副本 ID  {0}"),
        ["IconAspect.Fit"] = ("Fit original ratio", "自适应原图比例"),
        ["IconAspect.Square"] = ("Force square", "强制正方形"),
        ["IconSource.Auto"] = ("Automatic", "自动使用原图标"),
        ["IconSource.Action"] = ("Action ID", "指定技能 ID"),
        ["IconSource.Status"] = ("Status ID", "指定状态 ID"),
        ["icon.aspect"] = ("Icon proportions", "图标比例模式"),
        ["icon.source"] = ("Icon source", "图标来源"),
        ["icon.replace"] = ("Replacement icon", "自定义替代图标"),
        ["icon.flag"] = ("Show 0/1 on gauge flags", "开关类量谱显示 0/1 数值角标"),
        ["manage.mode"] = ("Multi-select", "多选管理"),
        ["manage.all"] = ("Select list", "全选当前列表"),
        ["manage.none"] = ("Clear all", "取消全选"),
        ["manage.group"] = ("Current group only", "仅选当前分组"),
        ["manage.delete"] = ("Delete selected ({0})", "删除所选 ({0})"),
        ["manage.count"] = ("Selected {0} groups and {1} monitors across tabs.", "已跨页选中 {0} 个分组、{1} 个监控项。"),
        ["manage.title"] = ("Confirm deletion", "确认删除"),
        ["manage.summary"] = ("Delete {0} group(s) and {1} explicitly selected monitor(s)?", "将删除 {0} 个分组、{1} 个已勾选监控项。"),
        ["manage.bars"] = ("Delete {0} status bar(s)?", "将删除 {0} 条自身状态监控。"),
        ["manage.other"] = ("These groups also contain {0} unselected monitor(s).", "所选分组中另有 {0} 个未勾选的监控项。"),
        ["manage.keep"] = ("Keep unselected members as standalone monitors", "仅删分组并保留未勾选成员为独立监控项"),
        ["manage.include"] = ("Delete members too ({0} monitors total)", "连同组内成员一并删除（共 {0} 个监控项）"),
        ["manage.cancel"] = ("Cancel", "取消"),
        ["StatusFilter.All"] = ("All", "全部"),
        ["StatusFilter.Buff"] = ("Buff", "正面增益"),
        ["StatusFilter.Debuff"] = ("Debuff", "负面减益"),
        ["BarGrowth.Right"] = ("Right", "向右"),
        ["BarGrowth.Left"] = ("Left", "向左"),
        ["BarGrowth.Down"] = ("Down", "向下"),
        ["BarGrowth.Up"] = ("Up", "向上"),
        ["StatusOrder.Applied"] = ("First observed", "施加顺序（首次观测）"),
        ["StatusOrder.Shortest"] = ("Shortest remaining first", "剩余时间升序"),
        ["StatusOrder.Longest"] = ("Longest remaining first", "剩余时间降序"),
        ["StatusOrder.Dispellable"] = ("Dispellable first", "可驱散优先"),
        ["StatusOrder.Debuff"] = ("Debuffs first", "减益优先"),
        ["HoverKey.None"] = ("None", "无需按键"),
        ["HoverKey.Ctrl"] = ("Ctrl", "Ctrl"),
        ["HoverKey.Shift"] = ("Shift", "Shift"),
        ["HoverKey.Alt"] = ("Alt", "Alt"),
        ["bar.new"] = ("New status bar", "新建状态监控栏"),
        ["bar.newDual"] = ("New standard two-row bar", "一键创建标准双行监控栏"),
        ["bar.dualName"] = ("Two-row bar {0}", "双行监控栏 {0}"),
        ["bar.split"] = ("Separate Buff and Debuff rows", "Buff / Debuff 双行显示"),
        ["bar.buffLabel"] = ("Buff", "增益"),
        ["bar.debuffLabel"] = ("Debuff", "减益"),
        ["bar.buffHide"] = ("Hide permanent buffs", "增益行隐藏永久状态"),
        ["bar.buffFood"] = ("Hide food and FC buffs", "增益行隐藏进食与部队特效"),
        ["bar.debuffOnly"] = ("Debuff row only shows dispellable effects", "减益行仅显示可驱散状态"),
        ["bar.top"] = ("Row order", "上下顺序"),
        ["RowOrder.BuffsFirst"] = ("Buffs above debuffs", "上行 Buff / 下行 Debuff"),
        ["RowOrder.DebuffsFirst"] = ("Debuffs above buffs", "上行 Debuff / 下行 Buff"),
        ["bar.align"] = ("Alignment", "行内对齐"),
        ["RowAlignment.Left"] = ("Left", "左对齐"),
        ["RowAlignment.Center"] = ("Center", "居中对齐"),
        ["RowAlignment.Right"] = ("Right", "右对齐"),
        ["bar.gap"] = ("Row gap", "两区行间距"),
        ["bar.collapse"] = ("Collapse empty rows", "自动收起空行"),
        ["bar.dualHint"] = ("Empty rows reserve one line by default. The gap starts below the timer. Each row wraps within its own limit.", "默认空行保留一行高度。行间距从倒计时下方开始计算。两类状态各自换行，互不占用名额。"),
        ["bar.buffOrder"] = ("Buff order", "增益排序"),
        ["bar.buffWrap"] = ("Buffs per line", "增益每行数量"),
        ["bar.buffLimit"] = ("Buff limit", "增益总数上限"),
        ["bar.debuffOrder"] = ("Debuff order", "减益排序"),
        ["bar.debuffWrap"] = ("Debuffs per line", "减益每行数量"),
        ["bar.debuffLimit"] = ("Debuff limit", "减益总数上限"),
        ["bar.name"] = ("Status bar {0}", "自身状态栏 {0}"),
        ["bar.hint"] = ("Create or select a bar to track your statuses. Unlock the layout to move a preview.", "新建或选中状态栏即可监控自身状态。解锁后可拖动模拟预览进行定位。"),
        ["bar.hover"] = ("Show details on hover", "启用鼠标悬浮详情"),
        ["bar.key"] = ("Required modifier", "悬浮修饰键"),
        ["bar.delay"] = ("Hover delay", "悬浮延迟秒数"),
        ["bar.dispel"] = ("Dispellable", "可驱散"),
        ["bar.time"] = ("Stacks {0}  ·  Remaining {1}", "层数 {0}  ·  剩余 {1}"),
        ["bar.permanent"] = ("Permanent", "永久"),
        ["bar.seconds"] = ("{0:0.00} s", "{0:0.00} 秒"),
        ["bar.nodesc"] = ("No description available.", "当前状态没有可用说明。"),
        ["bar.source"] = ("Source {0}  (0x{1:X8})", "来源 {0}  (0x{1:X8})"),
        ["status.self"] = ("Self", "自己"),
        ["bar.filter"] = ("Status type", "状态类型"),
        ["bar.self"] = ("Applied by me only (direct source, excludes pets)", "仅自己直接施加（不含宠物来源）"),
        ["bar.hide"] = ("Hide permanent statuses", "隐藏无限时长或常驻状态"),
        ["bar.food"] = ("Hide food and free company effects", "隐藏进食与部队特效"),
        ["bar.onlyDispel"] = ("Only dispellable debuffs", "仅显示可驱散减益"),
        ["bar.conflict"] = ("Buffs cannot match this filter. Select All or Debuff to show dispellable effects.",
                            "正面增益无法满足此筛选。要显示可驱散减益，请将类型改为全部或负面减益。"),
        ["bar.listhint"] = ("Enter status IDs separated by commas. An empty allowlist allows all. Blocklist wins.", "输入状态 ID，多个用逗号分隔。白名单留空时允许全部，黑名单优先。"),
        ["bar.allow"] = ("Allowlist", "白名单"),
        ["bar.block"] = ("Blocklist", "黑名单"),
        ["bar.add"] = ("Add", "添加"),
        ["bar.growth"] = ("Growth direction", "扩展方向"),
        ["bar.order"] = ("Sort order", "排列顺序"),
        ["bar.wrap"] = ("Icons per row or column", "每行或每列数量"),
        ["bar.limit"] = ("Maximum icons", "最大显示数量"),
        ["bar.outline"] = ("Outline dispellable debuffs", "高亮可驱散减益边框"),
        ["bar.blink"] = ("Blink below (0 disables)", "到期闪烁秒数（0 关闭）"),
        ["tab.settings"] = ("Settings", "设置"),
        ["btn.new"] = ("New monitor", "新建监控"),
        ["btn.import"] = ("Append", "追加导入"),
        ["btn.duplicate"] = ("Duplicate", "复制"),
        ["btn.delete"] = ("Delete", "删除"),
        ["btn.export"] = ("Export to clipboard", "导出到剪贴板"),
        ["btn.add"] = ("Add", "添加"),
        ["btn.remove"] = ("Remove", "移除"),
        ["btn.search"] = ("Search...", "搜索..."),
        ["btn.close"] = ("Close", "关闭"),

        // Edit mode
        ["edit.unlock"] = ("Unlock / Edit Layout", "解锁 / 编辑布局"),
        ["edit.lock"] = ("Editing layout - click to lock", "正在编辑布局 - 点击锁定"),
        ["edit.lockbtn"] = ("Lock layout", "锁定布局"),
        ["edit.hint"] = ("Drag to move  |  drag the corner grip to resize  |  Shift = keep aspect ratio (bars)",
                         "拖动移动  |  拖动右下角缩放  |  按住 Shift 保持比例（进度条）"),
        ["edit.snap"] = ("Snap to grid", "吸附网格"),

        // Aura
        ["aura.new"] = ("New monitor", "新监控项"),
        ["aura.name"] = ("Name", "名称"),
        ["aura.enabled"] = ("Enabled", "启用"),
        ["aura.none"] = ("Select or create a monitor on the left.", "请在左侧选择或新建一个监控项。"),
        ["ed.trigger"] = ("Trigger", "触发器"),
        ["ed.display"] = ("Display", "显示"),
        ["ed.highlight"] = ("Highlight", "高亮"),
        ["ed.load"] = ("Load", "加载条件"),

        // Trigger
        ["trig.type"] = ("Trigger type", "触发类型"),
        ["trig.action"] = ("Action", "技能"),
        ["trig.status"] = ("Status", "状态"),
        ["trig.castaction"] = ("Cast action (0 = any)", "咏唱技能（0 = 任意）"),
        ["trig.iconaction"] = ("Icon from action", "图标来源技能"),
        ["trig.hp"] = ("Target HP below (%)", "目标 HP 低于 (%)"),
        ["trig.own"] = ("Only my own", "仅限自己施加"),
        ["trig.param"] = ("Param filter (-1 = any)", "参数过滤（-1 = 任意）"),
        ["trig.showwhen"] = ("Show when", "显示时机"),
        ["alert.early"] = ("Highlight before ready", "即将就绪时提前高亮"),
        ["alert.ready"] = ("Ready", "就绪"),
        ["alert.lead"] = ("Advance warning (s)", "提前提醒秒数"),
        ["alert.hold"] = ("Keep highlighted after ready (s)", "就绪后停留秒数"),
        ["alert.every"] = ("Alert on each charge", "每恢复一层都提醒"),
        ["alert.charges"] = ("Off tracks only recovery from zero to one charge. On tracks each recharge.", "关闭时仅提醒从 0 层恢复至第 1 层，开启后每层充能均提醒。"),
        ["alert.hint"] = ("Flashes once on entry. Choose a glow style or Ready Pop in Highlight. Sound plays on recharge.", "进入提醒时闪光一次。可在高亮页设置发光样式和就绪弹跳，音效在充能恢复时播放。"),
        ["alert.defaults"] = ("Cooldown alert defaults for new monitors", "新建冷却监控项的提醒默认值"),
        ["alert.apply"] = ("Enable and apply to all cooldown monitors", "启用并应用到所有冷却监控项"),
        ["alert.applyhint"] = ("Replaces individual alert settings and keeps visibility modes unchanged.", "覆盖各冷却监控项的提醒设置，保留原有显示时机。"),
        ["alert.applied"] = ("Updated {0} cooldown monitor(s).", "已更新 {0} 个冷却监控项。"),
        ["trig.gauge"] = ("Gauge", "量谱"),
        ["trig.comparison"] = ("Comparison", "比较"),
        ["trig.threshold"] = ("Threshold", "阈值"),
        ["trig.id"] = ("ID", "ID"),
        ["trig.unknown"] = ("(unknown)", "（未知）"),

        // Display
        ["disp.mode"] = ("Display mode", "显示模式"),
        ["disp.group"] = ("Group", "分组"),
        ["disp.none"] = ("(none)", "（无）"),
        ["disp.size"] = ("Icon size", "图标大小"),
        ["disp.sweep"] = ("Cooldown sweep", "冷却扫描"),
        ["disp.timer"] = ("Show timer", "显示计时"),
        ["disp.stacks"] = ("Show stacks", "显示层数"),
        ["disp.border"] = ("Border", "边框"),
        ["disp.text"] = ("Text scale", "文字缩放"),
        ["disp.barw"] = ("Bar width", "条宽度"),
        ["disp.barh"] = ("Bar height", "条高度"),
        ["disp.barcolor"] = ("Bar color", "条颜色"),
        ["disp.icon"] = ("Show icon", "显示图标"),
        ["disp.name"] = ("Show name", "显示名称"),
        ["disp.pos"] = ("Position (X, Y)", "位置 (X, Y)"),

        // Highlight
        ["hl.enabled"] = ("Enable highlight", "启用高亮"),
        ["hl.matchall"] = ("All conditions must match", "需满足全部条件"),
        ["hl.addcond"] = ("Add condition", "添加条件"),
        ["hl.value"] = ("Value", "数值"),
        ["hl.spell"] = ("Action ID", "技能 ID"),
        ["hl.glow"] = ("Marching-ants glow", "蚂蚁线发光"),
        ["hl.color"] = ("Color", "颜色"),
        ["hl.thick"] = ("Thickness", "粗细"),
        ["hl.speed"] = ("Speed", "速度"),
        ["hl.pulse"] = ("Pulse scale", "脉冲缩放"),
        ["hl.amount"] = ("Amount", "幅度"),
        ["hl.tint"] = ("Color tint", "颜色覆盖"),

        // Load
        ["load.jobs"] = ("Jobs (empty = all)", "职业（留空 = 全部）"),
        ["load.addjob"] = ("Add job...", "添加职业..."),
        ["load.combat"] = ("Combat", "战斗状态"),
        ["load.duty"] = ("Duty", "副本状态"),

        // Groups
        ["grp.new"] = ("New group", "新建分组"),
        ["grp.manage"] = ("Override member appearance and alerts", "统一接管成员样式与提醒规则"),
        ["grp.queue"] = ("Set up a near-ready queue", "一键设为即将就绪提醒组"),
        ["grp.always"] = ("Always-visible members stay in the queue. Use the queue preset above.", "有成员设为始终显示，会常驻队列。可使用上方一键设置。"),
        ["grp.noncd"] = ("Near-ready groups hide non-cooldown members outside edit mode.", "即将就绪提醒组中的非冷却监控项仅在编辑模式下显示。"),
        ["grp.controlled"] = ("Group “{0}” controls appearance and alerts. Removing this monitor restores its settings.", "当前由所属分组「{0}」统一接管样式与提醒，移出分组后恢复原设置。"),
        ["grp.jump"] = ("Edit this group", "前往所属分组"),
        ["grp.slide"] = ("Slide duration (s, 0 = instant)", "补位过渡时长（秒，0 为瞬移）"),
        ["grp.rules"] = ("Alerts", "提醒规则"),
        ["grp.sound"] = ("Override member sounds", "统一接管成员音效"),
        ["grp.drop"] = ("Drop “{0}” on a group to move it there.", "将「{0}」拖放到下方分组即可加入。"),
        ["grp.draghint"] = ("Drag from the custom monitor list to the right pane to assign a group.", "在自定义监控页从左侧列表拖向右侧即可加入分组。"),
        ["grp.name"] = ("Group name", "分组名称"),
        ["grp.dir"] = ("Direction", "方向"),
        ["grp.sort"] = ("Sort order", "排列顺序"),
        ["grp.spacing"] = ("Spacing", "间距"),
        ["grp.reverse"] = ("Reverse order", "反向排列"),
        ["grp.empty"] = ("No groups yet.", "暂无分组。"),

        // Settings
        ["set.enabled"] = ("Enable overlay", "启用覆盖层"),
        ["set.language"] = ("Language", "语言"),
        ["set.unlock"] = ("Unlock / test mode", "解锁 / 测试模式"),
        ["set.unlock.tip"] = ("Shows every monitor with dummy timers. Drag to move, drag the corner to resize.",
                              "使用模拟计时显示所有监控项。拖动移动，拖动角落缩放。"),
        ["set.exportall"] = ("Copy full backup", "全量导出到剪贴板"),
        ["set.importclip"] = ("Append from clipboard", "从剪贴板追加导入"),
        ["set.importhint"] = ("Full backups include empty groups, self status bars, party panels and PvP settings. Import appends items. Global and PvP settings apply only to an empty layout. WAV paths are excluded.",
                              "全量备份包含空群组、自身状态栏、队友面板和 PvP 设置。导入会追加副本。仅当监控项、群组、状态栏及队友面板都为空时恢复全局及 PvP 设置。不会分享 WAV 路径。"),
        ["set.cmdhint"] = ("Commands: /aurahud (settings), /aurahud unlock, /aurahud toggle",
                           "命令：/aurahud（设置）、/aurahud unlock、/aurahud toggle"),
        ["status.copied"] = ("Copied. Uncompressed: {0:N0} / {1:N0} bytes.", "已复制，解压后占用 {0:N0} / {1:N0} 字节。"),
        ["status.exportlarge"] = ("Backup exceeds 4 MiB. Clipboard unchanged. Export monitors separately.", "备份超过 4 MiB，剪贴板未改动。请分开导出监控项。"),
        ["status.imported"] = ("Appended {0} monitor(s), {1} group(s), {2} status bar(s) and {3} party panel(s).", "已追加 {0} 个监控项、{1} 个群组、{2} 条状态栏、{3} 个小队面板。"),
        ["status.importfail"] = ("Import failed: {0}", "导入失败：{0}"),

        // Picker
        ["picker.title"] = ("Search", "搜索"),
        ["picker.search"] = ("Name or ID", "名称或 ID"),
        ["picker.loading"] = ("Loading game data...", "正在加载游戏数据..."),
        ["picker.none"] = ("No results.", "无结果。"),

        // Presets, job filter, gauges
        ["preset.btn"] = ("Presets...", "预设..."),
        ["preset.title"] = ("PvE job presets", "PvE 职业预设"),
        ["preset.pve"] = ("Set new monitors to PvE only", "添加时自动设为仅 PvE"),
        ["picker.autoPvp"] = ("Set this monitor to PvP only when selecting an action", "选取技能时将此监控项设为仅 PvP"),
        ["load.area"] = ("Area", "区域类型"),
        ["load.den"] = ("PvP includes the Wolves' Den Pier.", "PvP 区域包含狼狱停船场。"),
        ["load.overridden"] = ("The group overrides this area setting with {0}.", "所属群组已覆盖此设置，当前生效范围为「{0}」。"),
        ["grp.areaHint"] = ("Any keeps each member's area filter. A specific area overrides it even without group management. PvP includes the Wolves' Den Pier.",
                            "不限时沿用成员自身的区域条件。指定区域后，即使未开启统一接管也会覆盖成员设置。PvP 包含狼狱停船场。"),
        ["set.check"] = ("Check job gauge members", "自检职业量谱成员"),
        ["set.report"] = ("Checked {0} metrics. Missing or incompatible: {1}. Details in /xllog.", "已检查 {0} 个指标，缺失或不匹配 {1} 个。详情见 /xllog。"),
        ["trig.missingGauge"] = ("Metric {0} is unavailable. Select a different metric.", "量谱指标 {0} 已不可用，请重新选择。"),
        ["preset.loading"] = ("Loading game data...", "正在加载游戏数据..."),
        ["preset.none"] = ("No presets found for this job.", "此职业没有可用预设。"),
        ["preset.addall"] = ("Add all", "全部添加"),
        ["preset.added"] = ("Added: {0}", "已添加：{0}"),
        ["preset.click"] = ("Click an entry to add it as a new monitor (loaded for this job only).", "点击条目即可添加为新监控项（仅在该职业加载）。"),
        ["preset.fallback"] = ("Some preset data is unavailable. Showing available presets and automatically selected longer cooldowns.",
                               "部分预设数据不可用，已保留有效条目并尝试自动补充长冷却技能。"),
        ["preset.gauges"] = ("Job gauge", "职业量谱"),
        ["load.addcurrent"] = ("Add current job", "添加当前职业"),
        ["load.clear"] = ("Clear (all jobs)", "清空（所有职业）"),
        ["picker.currentjob"] = ("Current job only", "仅当前职业"),
        ["picker.shared"] = ("Include general and cross-job actions", "包含通用及跨职业技能"),
        ["picker.scope"] = ("Action type", "技能范围"),
        ["picker.prev"] = ("Previous", "上一页"),
        ["picker.next"] = ("Next", "下一页"),
        ["picker.pages"] = ("{0} / {1}  ({2} results)", "{0} / {1}（共 {2} 项）"),
        ["ActionScope.PvE"] = ("PvE only", "仅 PvE"),
        ["ActionScope.PvP"] = ("PvP only", "仅 PvP"),
        ["ActionScope.Both"] = ("PvE and PvP", "全部（PvE 和 PvP）"),
        ["picker.general"] = ("General", "通用"),
        ["picker.cross"] = ("Shared", "跨职业"),
        ["picker.special"] = ("Special", "特殊"),
        ["picker.job"] = ("Job", "职业"),
        ["picker.invalid"] = ("Invalid or missing icon. Check the ID in Search.", "图标无效或缺失，请通过搜索核对 ID。"),
        ["picker.alljobs"] = ("All jobs", "所有职业"),
        ["picker.jobhint"] = ("Job filter uses the game's job categories; status results also include this job's presets.",
                              "职业过滤基于游戏的职业分类；状态结果同时包含该职业的预设。"),
        ["trig.gaugeall"] = ("Show gauges of all jobs", "显示所有职业的量谱"),
        ["trig.gaugecur"] = ("Current value: {0}", "当前值：{0}"),
        ["trig.gaugeoff"] = ("Current value: n/a (not on this job, or this metric is unavailable)", "当前值：无（不在此职业，或该项不可用）"),

        // Sound
        ["ed.sound"] = ("Sound", "声音"),
        ["snd.hint"] = ("Plays once when the monitor becomes ready (cooldown gains a charge) or triggers (becomes active). It never loops, and is silent in edit mode.",
                        "当监控项就绪（冷却恢复一层）或触发（变为激活）时播放一次，不会循环，编辑模式下不会自动播放。"),
        ["snd.source"] = ("Sound source", "声音来源"),
        ["snd.visible"] = ("Only play while visible", "仅在监控项当前可见或提醒期间播放音效"),
        ["snd.game"] = ("Game UI sound", "游戏界面音效"),
        ["snd.gamese"] = ("UI sound effect {0}", "界面音效 {0}"),
        ["snd.custom"] = ("Custom sound ID", "自定义音效 ID"),
        ["snd.path"] = ("WAV file path", "WAV 文件路径"),
        ["snd.valid"] = ("File found.", "已找到文件。"),
        ["snd.invalid"] = ("Needs an existing, absolute path ending in .wav", "需要存在的绝对路径，且以 .wav 结尾"),
        ["snd.interval"] = ("Minimum interval (s)", "最小间隔（秒）"),
        ["snd.test"] = ("Test sound", "试听"),

        // Effects
        ["hl.needenable"] = ("Cooldown alerts, flash and Ready Pop also work without highlight conditions.",
                             "冷却提醒、闪光和就绪弹跳无需启用高亮条件。"),
        ["hl.effects"] = ("Visual effects", "视觉效果"),
        ["hl.style"] = ("Glow style", "发光样式"),
        ["hl.color2"] = ("Secondary color", "次要颜色"),
        ["hl.flashdur"] = ("Flash duration (s)", "闪光时长（秒）"),
        ["hl.flashhint"] = ("Flashes once on alert, or on trigger if there is no advance warning.", "提前提醒时闪光一次，未提前提醒时在触发瞬间闪光。"),
        ["hl.pop"] = ("Ready pop (scale bounce)", "就绪弹跳（缩放）"),
        ["hl.popscale"] = ("Pop scale", "弹跳缩放"),
        ["hl.popdur"] = ("Pop duration (s)", "弹跳时长（秒）"),
        ["hl.pulsespeed"] = ("Pulse speed (Hz)", "脉冲速度 (Hz)"),
        ["disp.timerscale"] = ("Countdown text scale", "倒计时文字缩放"),
        ["disp.stackscale"] = ("Stack / charge text scale", "层数 / 充能文字缩放"),
        ["disp.dim"] = ("Dim when inactive / on cooldown", "未激活 / 冷却中时变暗"),
        ["disp.dimbright"] = ("Dimmed brightness", "变暗亮度"),
        ["disp.dimgray"] = ("Desaturation", "去色程度"),

        // Enums
        ["JobRole.Tank"] = ("Tank", "防护"),
        ["JobRole.Healer"] = ("Healer", "治疗"),
        ["JobRole.Melee"] = ("Melee DPS", "近战 DPS"),
        ["JobRole.PhysicalRanged"] = ("Physical Ranged DPS", "远程物理 DPS"),
        ["JobRole.MagicalRanged"] = ("Magical Ranged DPS", "远程魔法 DPS"),
        ["PresetKind.Cooldown"] = ("Cooldowns (defensive / burst)", "冷却技能（减伤 / 爆发）"),
        ["PresetKind.SelfBuff"] = ("Self buffs & procs", "自身增益与触发"),
        ["PresetKind.TargetDebuff"] = ("Target DoTs & debuffs", "目标持续伤害与减益"),
        ["GlowStyle.None"] = ("None", "无"),
        ["GlowStyle.MarchingAnts"] = ("Marching ants / pixel border", "蚂蚁线 / 像素边框"),
        ["GlowStyle.OrbitingSparks"] = ("Orbiting sparks (AutoCast)", "环绕火花（自动施法样式）"),
        ["GlowStyle.SoftHalo"] = ("Soft layered halo", "柔和分层光晕"),
        ["GlowStyle.FlashBurst"] = ("Trigger flash burst", "触发闪光爆发"),
        ["SoundSource.None"] = ("None", "无"),
        ["SoundSource.Game"] = ("Game UI sound", "游戏界面音效"),
        ["SoundSource.File"] = ("Custom .wav file", "自定义 .wav 文件"),
        ["TriggerType.ActionCooldown"] = ("Action cooldown / charges", "技能冷却 / 充能"),
        ["TriggerType.TargetHp"] = ("Target HP threshold", "目标 HP 阈值"),
        ["TriggerType.TargetCast"] = ("Target cast", "目标咏唱"),
        ["TriggerType.TargetDebuff"] = ("Debuff on target", "目标身上的状态"),
        ["TriggerType.PlayerStatus"] = ("Status on me", "自身状态"),
        ["TriggerType.JobGauge"] = ("Job gauge", "职业量谱"),
        ["ShowWhen.Always"] = ("Always", "始终"),
        ["ShowWhen.WhenActive"] = ("While active", "激活时"),
        ["ShowWhen.WhenInactive"] = ("While inactive", "未激活时"),
        ["ShowWhen.NearReadyAlert"] = ("Only near ready and during hold", "仅在即将就绪及停留期间显示"),
        ["Comparison.AtLeast"] = ("At least", "至少"),
        ["Comparison.AtMost"] = ("At most", "至多"),
        ["DisplayMode.Icon"] = ("Icon", "图标"),
        ["DisplayMode.Bar"] = ("Progress bar", "进度条"),
        ["SweepStyle.None"] = ("None", "无"),
        ["SweepStyle.Radial"] = ("Radial", "径向"),
        ["SweepStyle.Vertical"] = ("Vertical", "纵向"),
        ["GroupDirection.Horizontal"] = ("Horizontal", "水平"),
        ["GroupDirection.Vertical"] = ("Vertical", "垂直"),
        ["GroupSort.Fixed"] = ("Fixed list order", "固定列表顺序"),
        ["GroupSort.FirstShown"] = ("First shown first (FIFO)", "按出现顺序（先进先出）"),
        ["GroupSort.Remaining"] = ("Shortest remaining time first", "按剩余时间升序"),
        ["CombatRequirement.Any"] = ("Any", "不限"),
        ["CombatRequirement.InCombat"] = ("In combat", "战斗中"),
        ["CombatRequirement.OutOfCombat"] = ("Out of combat", "非战斗"),
        ["DutyRequirement.Any"] = ("Any", "不限"),
        ["DutyRequirement.InDuty"] = ("In duty", "副本中"),
        ["DutyRequirement.OutOfDuty"] = ("Outside duty", "非副本"),
        ["PvpRequirement.Any"] = ("Any", "不限"),
        ["PvpRequirement.PvEOnly"] = ("PvE only", "仅 PvE"),
        ["PvpRequirement.PvPOnly"] = ("PvP only", "仅 PvP"),
        ["HighlightKind.RemainingBelow"] = ("Remaining time below (s)", "剩余时间低于 (秒)"),
        ["HighlightKind.ChargesAtMax"] = ("Charges full (overcap)", "充能已满（溢出）"),
        ["HighlightKind.TargetHpBelow"] = ("Target HP below (%)", "目标 HP 低于 (%)"),
        ["HighlightKind.ActionUsable"] = ("Action usable", "技能可用"),
        ["HighlightKind.TargetCasting"] = ("Target casting", "目标正在咏唱"),
        ["HighlightKind.StacksAtLeast"] = ("Stacks / gauge at least", "层数 / 量谱至少"),
        ["LanguageSetting.Auto"] = ("Auto (client language)", "自动（客户端语言）"),
        ["LanguageSetting.English"] = ("English", "English"),
        ["LanguageSetting.ChineseSimplified"] = ("简体中文", "简体中文"),
    };
}

/// <summary>
/// Builds a font handle that merges CJK glyphs (Simplified Chinese ideographs, punctuation, full-width forms)
/// into Dalamud's default font so config text never renders as '?' / boxes, whatever the client language.
/// Falls back silently to the default font if anything fails.
/// </summary>
public sealed class FontManager : IDisposable
{
    private readonly IFontHandle? handle;

    public FontManager(IDalamudPluginInterface pi, IPluginLog log)
    {
        try
        {
            // Latin stays on Dalamud's default font; only CJK ranges are merged in.
            var ranges = ImGuiHelpers.CreateImGuiRangesFrom(
                UnicodeRanges.CjkUnifiedIdeographs,
                UnicodeRanges.CjkSymbolsandPunctuation,
                UnicodeRanges.HalfwidthandFullwidthForms);

            handle = pi.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            {
                var size = UiBuilder.DefaultFontSizePx;
                var baseFont = tk.AddDalamudDefaultFont(size);
                var cfg = new SafeFontConfig { SizePx = size, MergeFont = baseFont, GlyphRanges = ranges };

                // Merge the first available system CJK font (Microsoft YaHei preferred for Simplified
                // Chinese). If none exists we simply keep Dalamud's default font, which already covers
                // most CJK glyphs, so the fallback is clean.
                var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                foreach (var name in new[] { "msyh.ttc", "msyh.ttf", "simhei.ttf", "simsun.ttc", "msjh.ttc" })
                {
                    var path = Path.Combine(fontsDir, name);
                    if (!File.Exists(path)) continue;
                    tk.AddFontFromFile(path, cfg);
                    return;
                }
            }));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "CJK font handle could not be created; using default font.");
        }
    }

    /// <summary>Push the CJK-capable font for the lifetime of the returned scope.</summary>
    public IDisposable Push() => handle is { Available: true } ? handle.Push() : NullScope.Instance;

    public void Dispose() => handle?.Dispose();

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}
