# AuraHud

AuraHud 是面向 FF14 的 Dalamud API 15 覆盖层插件。它用图标、进度条和音效提醒技能冷却、充能、自身状态、目标 DoT、目标血量、读条与职业量谱变化，支持简体中文和英文界面。

## 从卫月自定义插件库安装

在卫月设置的「实验性功能」中添加并启用以下自定义插件库，保存后在插件安装器中搜索 `AuraHud`。

```text
https://raw.githubusercontent.com/viviox/AuraHud/main/pluginmaster.json
```

也可以查看 [发行记录](https://github.com/viviox/AuraHud/releases) 或下载 [最新版 AuraHud.zip](https://github.com/viviox/AuraHud/releases/latest/download/AuraHud.zip)。从开发版切换时请先阅读下面的备份说明。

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

游戏数据名称和图标取自本机客户端。自定义 WAV 使用 Windows WinMM 单通道播放。

## 备份和迁移

在设置页点击「全量导出到剪贴板」并保存导出串。备份包含全部光环、空组、成员顺序、布局和全局设置。单个光环的右键导出只包含该光环及其所属群组的配置。

导入会追加副本并重建 ID。仅当现有光环和群组都为空时，才会从全量备份恢复全局设置。原生 SE 编号保留，自定义 WAV 路径不会导出，导入后需重新选择文件。解压上限为 4 MiB。

同一套 Dalamud 配置目录下，开发版与插件库版使用相同的 `AuraHud.json` 插件配置。切换前先备份，禁用开发版并保留配置，然后启用插件库版。已有布局正常出现时无需导入，重复导入会产生副本。

设置 `DALAMUD_HOME` 后，可运行 `dotnet run --project tests/RoundTrip.csproj` 进行离线配置往返测试。

## 发布新版

需要仓库写权限、已配置提交身份的 Git 和 Python 3.10 以上版本。从干净的 `main` 分支运行以下命令，将示例版本换成更高的四段数字。

```sh
git pull --ff-only origin main
python3 scripts/release.py publish 1.0.0.1
```

脚本同步修改 `AuraHud.csproj` 与 `AuraHud.json`，提交并同时推送分支和标签。Windows 可将 `python3` 换为 `py -3`。手动发布时先提交两个文件中相同的新版本号并推送到 main，再执行以下命令。

```sh
git tag v1.0.0.1
git push origin refs/tags/v1.0.0.1
```

也可在 Actions → Release AuraHud → Run workflow 选择 main。重复发布相同标签只适用于源码未改变的情况。普通分支提交不触发发布。

工作流使用 Windows、.NET 10 与校验过的 Dalamud 15.0.4.3 引用。它优先按锁文件还原，仅在 NU1004 时在运行器内重新计算依赖。往返测试、版本及 ZIP 校验通过后，工作流上传并回读发行附件，再将 `pluginmaster.json` 的版本和 Unix 时间戳提交至 main。仓库须允许 Actions 写入内容和推送索引更新。发布成功后执行 `git pull --ff-only` 同步索引提交。

有关数据来源、量谱兼容性及测试范围，请参阅 [项目概览](PROJECT_OVERVIEW.md)。
