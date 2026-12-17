# AuraHud

AuraHud 是面向 FF14 的 Dalamud API 15 覆盖层插件。它用图标、进度条和音效提醒技能冷却、充能、自身状态、目标 DoT、目标血量、读条与职业量谱变化，支持简体中文和英文界面。

## 快速使用

- 输入 `/aurahud` 打开配置，`/aurahud unlock` 预览和调整布局，`/aurahud lock` 恢复实时显示，`/aurahud toggle` 切换覆盖层。
- 在预设抽屉中按职业添加 PvE 冷却、状态、目标减益或量谱。默认勾选「添加时自动设为仅 PvE」。从「仅 PvP」选择器为新光环选取技能时，默认同步设置区域。
- 在群组中点击「一键设为即将就绪提醒组」，将冷却技能拖入即可按出现顺序排队。默认提前 3 秒显示，就绪后停留 3 秒。移出群组后恢复原设置。
- 同一职业可分别建立仅 PvE 和仅 PvP 的群组。群组指定区域时覆盖成员的区域设置，即使未开启样式接管也生效。「不限」沿用成员条件。狼狱停船场计入 PvP，解锁预览忽略加载条件。
- 在设置中点击「自检职业量谱成员」，在 `/xllog` 查看检查结果。该检查无需切换职业。

## 编译与本地安装

1. 安装 .NET 10 SDK，准备完整的 Dalamud API 15 开发环境。若 SDK 未能自动找到引用，将环境变量 `DALAMUD_HOME` 指向包含 `Dalamud.dll` 及其依赖的目录。
2. 在项目根目录执行 `dotnet build AuraHud.csproj -c Debug`。首次构建需要还原 `Dalamud.NET.Sdk/15.0.0` 和相关 NuGet 包。目标框架为 `net10.0-windows`。
3. 保持 `bin/Debug/AuraHud.dll` 和生成的 `bin/Debug/AuraHud.json` 在同一目录。在 Dalamud 设置的开发插件位置中添加该 DLL，随后在插件安装器的开发插件列表中启用 AuraHud。

游戏数据名称和图标取自本机客户端。自定义 WAV 使用 Windows WinMM 单通道播放。分享配置前请检查本地音效路径，导入时会清除路径并重新生成光环和群组 ID。

有关数据来源、量谱兼容性及测试范围，请参阅 [项目概览](PROJECT_OVERVIEW.md)。
