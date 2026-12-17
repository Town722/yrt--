# 山林巡查车 PatrolForestV2（Unity 离线仿真）

本工程是山林巡查车 V2 的独立 Unity 工程（Unity 6000.3.30f1 / Windows x64），保留并**不修改** V1 原型 `..\PatrolForest`。
全部内容为本地离线仿真：无实车、串口、电机、网络遥控或远端推送。

## 一键启动

- 双击工程根目录的 `RunPatrol.cmd`（等价于运行 `Build\Patrol.exe`）。
- 默认进入自动巡迹：四轮物理阿克曼底盘 + 纯视觉局部规划 + Pure Pursuit。
- 首次启动后约 0.5 s 完成原生视觉初始化（`PatrolRoad.dll` + `opencv_world4100.dll`，`StreamingAssets\default.cfg`）。

也可带参数启动（`-scenario` 会进入对应自动测试并输出 CSV/JSON 后退出）：

```powershell
Build\Patrol.exe -scenario physics   -out Docs\Evidence\M1\physics
Build\Patrol.exe -scenario projection -out Docs\Evidence\M2\projection
Build\Patrol.exe -scenario vision    -out Docs\Evidence\M2\vision_probe -duration 12
Build\Patrol.exe -scenario shots     -out Docs\Evidence\M3\shots -screen-fullscreen 0 -screen-width 1920 -screen-height 1080
Build\Patrol.exe -scenario route     -out Docs\Evidence\M4\route -duration 720 -screen-fullscreen 0 -screen-width 1280 -screen-height 720
Build\Patrol.exe -scenario anomalies -out Docs\Evidence\M4\anomalies
Build\Patrol.exe -scenario branch    -out Docs\Evidence\M4\branch -screen-fullscreen 0 -screen-width 1280 -screen-height 720
Build\Patrol.exe -scenario demo      -out Docs\Evidence\M4\demo -screen-fullscreen 0 -screen-width 1280 -screen-height 720
Build\Patrol.exe -scenario perf      -out Docs\Evidence\M4\perf -duration 600 -screen-fullscreen 0 -screen-width 1920 -screen-height 1080
Build\Patrol.exe -scenario frozen    -out Docs\Evidence\M2\frozen
Build\Patrol.exe -scenario scan      -out Docs\Evidence\M4\scan_green2 -step 2
```

> `branch`/`demo`/`shots` 需可见窗口；`route`/`perf` 也建议保持正常可见窗口（`perf` 使用 1920×1080 窗口）。演示视频与说明见 `Docs\实测报告.md`。

> `shots` 必须使用正常可见窗口运行（不要加 `-WindowStyle Hidden`），否则 Windows 下 `ScreenCapture` 会得到全黑图。
> 固定仿真步加速测试（`physics` 使用 `Time.timeScale=4`）与实时性能测试（`perf` 600 s，`vSync=1`）严格分开。

## 操作

| 按键 | 功能 |
|---|---|
| `M` | 切换自动/手动（手动：`W/S` 或 ↑↓ 油门/倒车，`A/D` 或 ←→ 转向，`空格` 急停） |
| `1 / 2 / 3` | 分支目标：直行 / 左分支 / 右分支（切换即清空旧命令并重新规划） |
| `V` | 视角：第三人称 / 顶视 / 前轮 / 后轮特写 / 驾驶视角 |
| `Tab` | 左侧第一视角窗放大/还原 |
| `F` | 左窗切换 原图 / BEV 叠加 |
| `W` | 切换天气：晴天 / 阴天 / 薄雾 |
| `P` `N` `R` | 暂停 / 单步 / 复位（清空命令与积分） |
| `E` | 导出冻结帧：`Build\Frozen\frame_*`（`original_320x240.png`、`overlay_960x720.png`、`frame.json`） |
| `F1 / F2 / F3` | 底盘参数档：`SENIOR_AKM` / `TOP_AKM_BS` / `TOP_AKM_DL`（默认，界面标注“仿真参数·待标定”） |
| `H` | 隐藏/显示 HUD |

## 画面与算法链路

1. **感知**：独立算法相机 320×240（FX/FY=210, CX=159.5, CY=119.5, 高 0.55 m, 俯仰 12°）→ `PatrolRoad.dll`（复用 `patrol-vision-nav` 的 `common/bev/road/junction` 算法）→ `VnavFrameV2`（3608 字节，版本 2）：实际 BEV 边界点、中心曲线、置信度、路口候选、状态与错误码。
2. **规划**：`LocalPlanner` 只用视觉输出（不读场景样条/真值位置），生成米制轨迹点与速度序列；路口分支需要连续视觉确认；状态 3（无道路/遮挡/过期）立即停车；状态 2（判定到道路但置信度 0.25–0.35）以 ≤0.30 m/s 慢爬恢复，不会永久锁死。
3. **控制**：`PurePursuit` 输出等效舵角与前视速度 → `VehiclePhysicsController` 舵机限速/迟滞/死区 → 四轮 `WheelCollider` 物理；前轮自由滚动，后轮双电机扭矩闭环 + 电子差速。
4. **左侧常驻第一视角窗**（屏幕约 40%，4:3）：绿色路缘、白虚线视觉中心、青色规划轨迹、半透明车宽扫掠带、黄色预瞄点、橙色实测舵角预测轨迹、紫色路口候选、红色阻断/停车点；下方实时显示速度/目标、舵角、两后轮 RPM/圈数/脉冲、偏差、曲率、置信度、延迟与停止原因。

## 目录

| 路径 | 内容 |
|---|---|
| `Assets/Scripts/Vehicle/VehiclePhysicsController.cs` | 物理底盘、WheelCollider、阿克曼转向、双编码器、数据输出 |
| `Assets/Scripts/Vehicle/VehicleProfiles.cs` | 三套底盘参数（来源/状态见 `Docs/车辆参数来源表.md`） |
| `Assets/Scripts/Vision/VisionPerception.cs` | RenderTexture 采集、C#↔C++ P/Invoke、遮挡注入、冻结帧 |
| `Assets/Scripts/Planning/LocalPlanner.cs` `PurePursuit.cs` | 视觉局部规划与轨迹跟踪 |
| `Assets/Scripts/Core/PatrolGame.cs` `PatrolHud.cs` | 交互、状态机、HUD 与左窗叠加 |
| `Assets/Editor/PatrolV2Builder.cs` `PatrolWorldFactory.cs` `PatrolVehicleFactory.cs` `PatrolMaterials.cs` | 一键程序化生成并保存场景/预制体/材质，再构建 Player |
| `Native/Bridge.cpp` | C++/C# 版本化桥接（保留旧接口，新增 `VnavV2_*`） |
| `Docs/` | 报告、参数来源、许可、PROGRESS、全量证据（CSV/JSON/截图/视频） |
| `Scripts/` | 构建与回归脚本 |

## 构建与回归

```powershell
# 1) 重新编译原生桥（仅改 Bridge 时）
.\build_native.ps1
# 2) 重建场景 + 构建 Player -> Build\Patrol.exe
.\build.ps1
# 3) 快速回归（physics / projection / vision / anomalies）
.\Scripts\run_regression.ps1
```

`build.ps1` 调用 `D:\G\ProfessionalSoftware\Editor\Unity.exe -batchmode -nographics -projectPath <本目录> -executeMethod PatrolV2.EditorTools.PatrolV2Builder.BuildAllAndPlayer -quit`。

## 重要说明与当前限制

- **底盘型号**：本地固件资料仅给出候选值，实车底盘未确认；默认使用 `TOP_AKM_DL`（轮距 0.595 m / 轴距 0.525 m），整套车辆参数为“仿真参数·待标定”，界面常驻标注。
- **无地图**：未接入真实地图/GNSS，界面明确显示“无地图 · 仅局部循迹”；所有轨迹均来自相机视觉检测。
- **Puddles 已移除**：低反光深色水洼会被现有视觉模型分割为路面障碍导致置信度跌破门限，为保证纯视觉链路真实可用已从场景生成器移除。
- 测试结果、已完成/未通过/暂定值见 `Docs/实测报告.md`，阶段进度见 `Docs/PROGRESS.md`。