# [aoe4-hud-next](https://github.com/ycxisreal/aoe4-hud-next)

Age of empires 4 hud，提供局内实时对局战绩查询、识别资源数据并推送语音播报提醒。  
本项目是《帝国时代 IV》Windows桌面工具。开局后可以直接在游戏画面上看双方战绩，进入对局中，遇到村民闲置、人口快满、资源囤积等情况，HUD 会显示文字并播报提醒，不涉及辅助操作等行为。


![1v1](assets/hud-1v1.png)  
![1v1-light](assets/hud-1v1-light.png)

> **个人自用项目**，预设变量和提醒规则按我的游戏习惯配置。第一次使用需要在自己的屏幕上框选数字标注。建议先开一局最大资源人机标注一下各资源位置。

## 功能

| 功能 | 可以做什么 |
| --- | --- |
| 对局战绩 | 从 [AoE4World](https://aoe4world.com/) 查询最近一局，按队伍显示玩家、胜负场次、胜率、排名分和隐藏分（MMR）。单排还会显示段位图标和历史最高分。 |
| 资源识别 | 在本机通过 OCR 读取食物、木材、黄金、石料、村民分配、对局时间和人口等屏幕数字。 |
| 自定义方案 | 复制布局、添加变量、重新框选区域。遇到资源位置不同或有额外资源的文明，切换到对应方案即可。 |
| 提醒规则 | 内置 17 条提醒。可以调整条件、持续时间和冷却时间，也可以用多个变量编写自己的规则。 |
| 语音播报 | 默认使用 Edge TTS 晓晓，支持更换音色、调整语速和音量，也可切换到 Windows 系统语音。 |
| 透明悬浮窗 | 可调整大小、位置和透明度。锁定后背景透明，鼠标点击会穿透到游戏。 |

### 查看对局

1. 在 AoE4World 打开自己的玩家主页，复制网址中 `/players/` 后面的数字。
2. 打开「设置 → 玩家与识别」，填入玩家 ID 并保存。点击 HUD 上的刷新按钮即可查看最近一局。
3. 标定「对局时间」并保持识别开启。首次读到稳定计时或确认计时回退后，HUD 会自动查询对局。如果 AoE4World 还没同步新局，HUD 会每 8 秒重试一次，最多重试 5 次。

### 提醒

1. 在控制台打开「变量与标定 → 连续标定」。依次框住数字，避开旁边的图标。人口要框住完整的 `38/40`，已用人口和人口上限可以共用这个框。  
2. 开启识别后即可在对局中根据资源与时间等触发相应规则进行语音提醒。  

自定义规则示例  

在「提醒规则 → 添加规则」中勾选「组合公式」，输入触发条件。下面这条规则适合提醒自己及时消耗木材。

```text
[对局时间] >= 540 && [木材] > 1000 && [木材] > [食物] * 1.6
```
![rule](assets/rule.png)

在「变量与标定」中手填试算值，点击「试算规则」即可检查条件。


## 开发环境

项目使用 **C#、WPF 和 .NET 10**。  

PowerShell 中执行以下命令。

```powershell
git clone https://github.com/ycxisreal/aoe4-hud-next.git
Set-Location aoe4-hud-next
dotnet restore Aoe4Hud.slnx
dotnet build Aoe4Hud.slnx -c Release --no-restore
dotnet run --project src/Aoe4Hud.App -c Release --no-build
```  
界面、采集和语音在 [Aoe4Hud.App](src/Aoe4Hud.App)，识别方案、规则引擎和对局解析在 [Aoe4Hud.Core](src/Aoe4Hud.Core)。

### 测试与打包  

```powershell
dotnet run --project tests/Aoe4Hud.Checks -c Release --no-build
dotnet run --project tests/Aoe4Hud.DesktopChecks -c Release --no-build -- --ui
```

### 配置  

- **本地配置**保存在 `%LOCALAPPDATA%\Aoe4Hud\profiles.json`，旧版保存的版本为 `profiles.json.bak`。旧版可以通过「新建 → 导入旧版标定」导入 `%APPDATA%\aoe4-hud\aoe4-hud.json` 中的区域。

第三方库、数据和素材来源见[依赖与资源](notices/README.md)。
