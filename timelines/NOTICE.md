# AuraHud 时间轴预设

进入「高难监控 → 时间轴与提前提示」，选择「导入新时间轴」并打开对应 JSON 文件。两份文件可以分别导入。原始机制名为英文，选中节点可对照本机技能或状态名称。再次导入原轴时请用「更新当前基础轴」，并检查待核对绑定。

## 第一次使用

1. 在「机制与同步」选中机制，点「给所选机制添加提示」，填写自己的中文提醒。给同一机制再加一条就能分别设置提前 10 秒和 3 秒。
2. 在「提前提示」选择职业或职能、图标和提示方式。关闭中央警告、边缘闪光和音效就只高亮列表。「预览与试听」可直接检查单条效果，不受职业过滤限制。
3. 在主城点「开始模拟」，可暂停、调速和拖动进度。也可以选中节点，点「从前 12 秒模拟」。模拟播放会按当前职业过滤，拖动本身不补播声音。结束后点「结束模拟」。
4. 用 `/aurahud unlock` 拖动当前时间轴，用 `/aurahud lock` 恢复实战显示。正数偏移会让提示提前。进入对应副本后，确认「进本启用」已勾选。
5. 在「布局与设置」开启「显示最近同步锚点」。如果需要补锚点，先选中节点，再到「近期记录」点击对应读条、技能、状态或台词旁的「设为锚点」。仅在对应副本启用时间轴并进入战斗后才记录。

团灭后若时间没有归零，可输入 `/aurahud tlreset`。转场短暂脱战不会重置时间。客户端可能漏掉场外单位、瞬发或未进入聊天栏的台词，倒计时仅供参考。

## 预设差异

- 绝龙诗共 367 个节点，有 224 个带 ID 的锚点。读条中断依赖提前结束的观测，重置交给卫月副本事件。
- 绝伊甸共 227 个节点，有 177 个带 ID 的锚点。200.0 秒地图特效、488.8 秒冰柱击败、956.0 秒导演信号保留原文待核对。预设放宽了第二阶段首次 9CFF 读条和生效的提前匹配窗口，后两处可由原轴后续的 9D22、9D28 继续校准。直接导入上游 TXT 时按文件原窗口处理。

## Attribution

Both data files are modified versions of timelines from [OverlayPlugin/cactbot](https://github.com/OverlayPlugin/cactbot), copyright 2017-2024 https://github.com/OverlayPlugin/cactbot, distributed under the [Apache License 2.0](LICENSE).

- [dsr.json](dsr.json) · 幻想龙诗绝境战 (968) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/06-ew/ultimate/dragonsongs_reprise_ultimate.txt)
- [fru.json](fru.json) · 光暗未来绝境战 (1238) · [original text](https://github.com/OverlayPlugin/cactbot/blob/36b206c78a6615bbedfaa9e0b74be24e0d2a9175/ui/raidboss/data/07-dt/ultimate/futures_rewritten.txt)

Changes by AuraHud: converted to JSON, assigned local keys and phase labels, expanded hexadecimal IDs, removed comments and source name filters, preserved unresolved sync lines for manual review, and widened the early window for the two P2 9CFF anchors in FRU. No upstream trigger scripts are bundled or executed. Keep this notice and LICENSE with redistributed copies.
