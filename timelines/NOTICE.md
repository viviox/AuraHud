# AuraHud 时间轴预设

在网页选择副本后，先把对应 JSON 导入「高难监控」，再导入同一副本的个人提醒码。已导入同一底表时请先导出备份，避免重复添加。用 `/aurahud unlock` 调整位置，用 `/aurahud lock` 锁定。

新增的五本绝境战只提供中文机制和同步条件，没有预填个人提醒。巴哈姆特的场地物件同步需要支持这种事件的新版 AuraHud。读条、场地物件或台词可能漏采，团灭未复位可输入 `/aurahud tlreset`。

## 主线调整

- 绝巴哈、绝神兵、绝亚和妖星乱舞已移除阶段失败结算，保留实战同步和最终狂暴。绝神兵的追击、爆击、乱击归 P4，P5 从以太波动开始。绝亚神圣审判保留转场同步与后续伤害判定。
- 阶段与过关条件参考 [玩家图解攻略](https://gl.ffsusu.com/) 和 [MMW 妖星乱舞文档](https://mmw-ffxiv.feishu.cn/wiki/QcTowwlWxihWg9kNE3hcy6Qnnvg)。保留节点沿用原始数据的时间、技能 ID 和节点键。已导入的旧轴请先备份再更新。

## 预设差异

- 绝龙诗共 367 个节点，有 224 个带 ID 的锚点。读条中断依赖提前结束的观测，重置交给卫月副本事件。
- 绝伊甸共 227 个节点，有 177 个带 ID 的锚点。200.0 秒地图特效、488.8 秒冰柱击败、956.0 秒导演信号保留原文待核对。预设放宽了第二阶段首次 9CFF 读条和生效的提前匹配窗口，后两处可由原轴后续的 9D22、9D28 继续校准。直接导入上游 TXT 时按文件原窗口处理。

## Attribution

These timeline files are modified versions of timelines from [OverlayPlugin/cactbot](https://github.com/OverlayPlugin/cactbot), copyright 2017-2024 https://github.com/OverlayPlugin/cactbot, distributed under the [Apache License 2.0](LICENSE).

- [dsr.json](dsr.json) · 幻想龙诗绝境战 (968) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/06-ew/ultimate/dragonsongs_reprise_ultimate.txt)
- [fru.json](fru.json) · 光暗未来绝境战 (1238) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/07-dt/ultimate/futures_rewritten.txt)

- [ucob.json](ucob.json) · 巴哈姆特绝境战 (733) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/04-sb/ultimate/unending_coil_ultimate.txt)
- [uwu.json](uwu.json) · 究极神兵绝境战 (777) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/04-sb/ultimate/ultima_weapon_ultimate.txt)
- [tea.json](tea.json) · 亚历山大绝境战 (887) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/05-shb/ultimate/the_epic_of_alexander.txt)
- [top.json](top.json) · 欧米茄绝境验证战 (1122) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/06-ew/ultimate/the_omega_protocol.txt)
- [dmu.json](dmu.json) · 妖星乱舞绝境战 (1363) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/07-dt/ultimate/dancing_mad.txt)

Batch 1 converts the five additional timelines and their Chinese name replacements, assigns local phase labels, expands ID patterns and keeps unsupported events for review. Chinese tables from [thewakingsands/ffxiv-datamining-cn](https://github.com/thewakingsands/ffxiv-datamining-cn/tree/8e2848311c2b15a0c675752ab234851cd866a34c).

Original DSR/FRU changes by AuraHud: converted to JSON, assigned local keys and phase labels, expanded hexadecimal IDs, removed comments and source name filters, preserved unresolved sync lines for manual review, and widened the early window for the two P2 9CFF anchors in FRU. No upstream trigger scripts are bundled or executed. Keep this notice and LICENSE with redistributed copies.

## 阿卡狄亚零式登天斗技场

轻量级和中量级各四份，重量级五份。重量级 4 的门神与本体分开导入，同一区域只启用当前要打的那份。换阶段时在「高难监控」选择对应的时间轴，再勾选进本启用。两份都从各自开战开始计时。不要用门神的提醒码导入本体。

Batch 2 adapts [r1s through r12s and the Chinese replacements](https://github.com/OverlayPlugin/cactbot/tree/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/07-dt/raid) under the same Apache-2.0 license. The files have translated names, local keys, phase labels and numeric event IDs. The two r12s files have separate origins. Each JSON links to its original text. Chinese data revision and license notice as above.

## 零式万魔殿

边境之狱、炼净之狱、荒天之狱各五份。每个系列的第四层分为门神和本体，进战前只启用对应分段。两段各自从零开始，提醒码不能混用。第一层魔锁和第八层蛇兽两种路线保留上游时间偏移，不要把两条路线连起来计算战斗时长。

Batch 3 adapts [p1s through p12s and Chinese replacements](https://github.com/OverlayPlugin/cactbot/tree/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/06-ew/raid) under Apache-2.0. Changes include JSON conversion, numeric sync IDs, translated titles, local keys, phase labels, hidden markers and independent pull origins. P8S uses local combat starts. The P12S cross-axis entry is archived separately. Chinese tables and license as above.
