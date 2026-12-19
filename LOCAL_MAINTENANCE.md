# AuraHud 本机维护说明

## 给队友安装

发普通包 AuraHud.zip，解压后用开发插件目录加载 AuraHud.dll。不要同时加载两个版本。个人方案和提醒码照常导入，无需配置口令。维护包也以普通视图启动。两版都保留 API 15、原有配置和 AH1 格式。

| 功能 | 普通视图 | 解锁后 |
| --- | --- | --- |
| 自定义监控、分组、自身状态、队友监控、PvP 实战提醒 | 保留 | 保留 |
| 队友近期记录与 Boss 近期事件、规则维护 | 保留，供复盘与判断同步 | 保留 |
| 正式方案选择、进本开关、时间轴导入替换与导出、AH1、配置备份恢复 | 保留 | 保留 |
| 布局、解锁拖动占位、缩放、透明度、声音映射与单次试听 | 保留 | 保留 |
| /aurahud、unlock、lock、toggle、tlreset | 保留 | 保留 |
| 排轴字典、批量 PNG、量谱自检、武士实时诊断及六秒预览 | 隐藏并拒绝执行 | 可用 |
| 演练方案、模拟与分支回放、暂停、拖动、倍速、忽略职业、同步锚点调试 | 隐藏并拒绝执行 | 可用，演练方案永不自动进本 |
| 测试码样本输出 | 无游戏入口 | 离线测试使用 |

正式轴与演练轴禁止相互替换。已保存的演练方案在普通视图中隐藏，全量导入和导出均过滤演练方案。正式配置的 Debug 标志不会在锁定时显示调试信息。

## 两种构建

在装有 .NET 10 和 Dalamud API 15 引用的环境中运行。普通包默认剔除内部工具入口、导出实现和回放控制器，维护包按会话解锁。

```bat
dotnet build AuraHud.csproj -c Release -p:AuraHudAdminFeatures=false -o artifacts/Phase2/false
dotnet build AuraHud.csproj -c Release -p:AuraHudAdminFeatures=true -o artifacts/Phase2/true
dotnet run -c Release --project tests/RoundTrip.csproj
py -3 scripts\check_builds.py
```

打包时只取相应目录内的 AuraHud.dll、AuraHud.json、images/icon.png。不要把哈希文件打包进去。

## 首次使用维护包

在有交互终端的 cmd 中执行 `py -3 scripts\local_hash.py`。两次输入专用口令。把输出的整行 `ah-local-1$` 校验值以 ASCII 或 UTF-8 保存到当前启动器配置目录的 `pluginConfigs\AuraHud\local-access.hash`。不要另存成 .txt。该文件与 web_export 文件夹同级，不属于备份。使用随机 16 字节盐和 PBKDF2-HMAC-SHA256，迭代 600000 次。文件缺失或格式错误时保持锁定。

打开「设置」并在底部快速连点版本号五次，使用遮盖输入框解锁。也可用 `/aurahud admin <口令>`，聊天输入历史或其他扩展可能记录命令，推荐输入框。连续失败五次后等待 30 秒。用 `/aurahud admin off` 或版本旁退出按钮结束本次维护，关闭演练、预览与诊断并取消进行中的导出。重新加载或退出游戏后需重新解锁。

这里的权限只用于本机隐藏界面和防误触。能够改动本机文件的人可以换掉校验文件。网页后台使用独立口令与独立会话，任何本机包都不含网页凭据。导出资料后需自行在网页后台检查并发布。
