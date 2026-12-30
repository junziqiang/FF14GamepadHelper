# FF14手柄助手（FF14GamepadHelper）

面向使用手柄的 FF14 玩家：只在你按下指向性队友技能时，按该技能自己的策略替换目标。它不会自动循环施法，也不会替你决定按哪个技能。

下载与更新：[GitHub Releases](https://github.com/junziqiang/FF14GamepadHelper/releases)

## 功能

- 收录 60 个指向性队友技能组、70 个动作 ID，分为 6 类：复活 6、治疗 27、护盾与减伤 11、辅助增益 9、驱散 2、位移与特殊 5。
- 按 14 个进阶职业档案显示和配置；基础职业会自动对应到进阶职业。
- 每个技能组有独立开关和独立策略；共享技能组在使用它的职业间共用设置。
- 固定给 T：不指定 / 优先给 T / 只给 T。T 可用技能还可以单独开启或关闭“自己是 T 时优先另一位 T”。
- 排序依据：血量从低到高、职业顺序、仇恨从高到低，可自由添加、移除和调整顺序。
- 职业顺序：覆盖全部 22 个进阶战斗职业（4 T、4 奶妈、14 DPS），可调整先后；也可以删除某个职业，使该技能不考虑它，并可在原处恢复。
- 血量阈值：1–100，可开关。
- 支持复活前自动即刻咏唱、MP 检查、仅在战斗中、30 米距离检查、无小队时扫描附近倒地玩家。
- 剧情辅助器、亲信战友、冒险者小队的 NPC 队友会与玩家队员一起参与选人。
- 主窗口只显示当前状态和技能策略摘要；技能配置与插件设置是两个独立窗口，技能策略在可拖动的浮动窗口中编辑。
- 界面支持磨砂效果开关和 100–150% 字号调节。

## 策略说明

- **优先给 T**：有合格 T 时只在 T 中选；没有合格 T 时回退到全部候选。
- **只给 T**：只在合格 T 中选；没有合格 T 时取消本次按键。
- **职业顺序**：删除某个职业表示这个技能完全不考虑该职业，被删除的职业可在职业顺序下方恢复。
- 排序依据按列表顺序逐项比较，前一项分出结果后就不再比较后面的依据。
- **仇恨**：只在你的当前目标与某位 T 的当前目标一致时生效；没有数据时这一项会被跳过。
- 治疗类优先选择受伤目标；如果没有可选的受伤队友（例如全员满血），仍可按策略对满血目标使用，此时跳过血量阈值。复活不受阈值影响。

## 使用

1. 从 [Releases](https://github.com/junziqiang/FF14GamepadHelper/releases) 下载最新压缩包，解压到固定目录。
2. 在游戏内打开 `/xlsettings`，在 Experimental / 试验性功能中开启 Developer Mode，并在 Dev Plugin Locations 中添加解压后的 `FF14GamepadHelper.dll` 完整路径。
3. 打开 `/xlplugins` → Dev Tools → Installed Dev Plugins，启用「FF14手柄助手」。
4. 在游戏中输入 `/gph` 打开主窗口。

常用命令：

- `/gph`：打开/隐藏主窗口
- `/gph skills`：打开技能与策略
- `/gph config`：打开插件设置
- `/gph on` / `/gph off` / `/gph toggle`：切换总开关
- `/gph status`：查看当前状态
- `/gph help`：显示命令帮助

所有设置修改后自动保存，无需手动点击“应用”。配置文件位于 `%APPDATA%\XIVLauncherCN\pluginConfigs\FF14GamepadHelper.json`（国际服为 `%APPDATA%\XIVLauncher\pluginConfigs\`）。

## 不做什么

- 不会自动循环施法，也不会替你决定技能释放顺序。
- 不接管不在技能表中的动作，例如敌方目标技能、PvP 技能和纯自身中心范围技能。
- 没有主窗口实时成员预览；实际目标在按下技能时按策略计算。

## 从源码构建

需要 .NET 10 SDK 和可用的 Dalamud 开发环境。界面依赖 `Glasswork.Dalamud 0.1.0-beta.5`。

```powershell
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev"

# 纯规则测试
dotnet run -c Release --project FF14GamepadHelper.Tests

# Release 构建
dotnet build FF14GamepadHelper\FF14GamepadHelper.csproj -c Release --no-incremental -nr:false
```

## 更多文档

- [功能说明书](docs/功能说明书.md)
- [设计与实现文档](docs/设计与实现文档.md)
- [UI 设计与易用性分析](docs/UI设计与易用性分析.md)
- [指向性技能与目标策略设计](docs/指向性技能与目标策略设计.md)

版本变化和更新说明见 [Releases](https://github.com/junziqiang/FF14GamepadHelper/releases)。

## 开源协议

本项目采用 [MIT License](LICENSE) 开源，可自由使用、修改、分发和再发布。
