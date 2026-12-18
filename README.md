# 山林巡查车 PatrolForestV2.1（Unity 离线仿真）

本工程是 PatrolForestV2 的 V2.1 整改副本（Unity 6000.3.30f1 / Windows x64），独立目录 `PatrolForestV21`，保留 V2 基线（commit `950200c`）与 V1 原型不动。
全部内容为本地离线仿真：无实车、串口、电机、网络遥控或远端推送。V2.1 的重点是整改审查缺陷（无路停车判定、异常测试口径、岔路接管、编码器/制动、回归脚本），并修正黑草柱与路肩观感；**美术仍是程序化低多边形，未达到 GTA V 级写实标准**，详见 `Docs\整改报告_V2.1.md`。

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
Build\Patrol.exe -scenario scan      -out Docs\Evidence\V21\after\scan -step 2
```

> V2.1 统一证据目录为 `Docs\Evidence\V21\`；严格回归脚本为 `Scripts\run_regression.ps1 -Mode fast|full -OutRoot <dir>`，任何缺失/无效字段、失败断言或负例未被拒绝都会以非零退出码失败。

> `branch`/`demo`/`shots` 需可见窗口；`route`/`perf` 也建议保持正常可见窗口（`perf` 使用 1920×1080 窗口）。演示视频与说明见 `Docs\实测报告.md`。

> `shots` 必须使用正常可见窗口运行（不要加 `-WindowStyle Hidden`），否则 Windows 下 `ScreenCapture` 会得到全黑图。
> 固定仿真步加速测试（`physics` 使用 `Time.timeScale=4`）与实时性能测试（`perf` 600 s，`vSync=1`）严格分开。

## 操作

| 按键 | 功能 |
|---|---|
| `M` | 切换自动/手动（手动：`W/S` 或 ↑↓ 油门/倒车，`A/D` 或 ←→ 转向，`空格` 刹车；手动模式不启用视觉自动刹车，碰撞仍由物理 Collider 处理） |
| `G` | 启用/停用地面站航点任务；自动模式下读取 `patrol_mission.json` 后进入航点跟踪 |
| `1 / 2 / 3` | 分支目标：直行 / 左分支 / 右分支（切换即清空旧命令并重新规划；地面站航点模式期间由航点覆盖） |
| `V` | 视角：第三人称 / 顶视 / 前轮 / 后轮特写 / 驾驶视角 |
| `Tab` | 左侧第一视角窗放大/还原 |
| `F` | 左窗切换 原图 / BEV 叠加 |
| `T` | 切换天气：晴天 / 阴天 / 薄雾 |
| `Y` | 慢放切换 |
| `P` `N` `R` | 暂停 / 单步 / 复位（清空命令与积分） |
| `E` | 导出冻结帧：`Build\Frozen\frame_*`（`original_320x240.png`、`overlay_960x720.png`、`frame.json`） |
| `F1 / F2 / F3` | 底盘参数档：`SENIOR_AKM` / `TOP_AKM_BS` / `TOP_AKM_DL`（默认，界面标注“仿真参数·待标定”） |
| `H` | 隐藏/显示 HUD |

### 地面站航点桥接（V2.5 本地仿真）

1. 启动地图地面站：`python ..\map-review-a84c6c0\deploy\patrol-map-sim\server.py --port 8765`，浏览器打开 `http://127.0.0.1:8765/`。
2. 地图选择“V2.5 沥青仿真路网”，规划后点击“下发 V2.5 仿真”。
3. 地面站把折线写入 `Build\patrol_mission.json` 与工程根目录 `patrol_mission.json`；Player 每 0.5 s 热加载。
4. 自动模式下按 `G` 启用/停用航点覆盖，到达末点后停车；按 `R` 复位会把航点进度重置到起点。

该模式使用仿真车辆位姿进行航点 Pure Pursuit，属于“地面站全局航线跟踪”，不能作为纯视觉局部规划回归通过的证据。当前桥接优先支持正向行驶折线；地图覆盖规划若生成反向遍历/掉头段，仍需后续补倒车或多点掉头执行器。

## 画面与算法链路

1. **感知**：独立算法相机 320×240（FX/FY=210, CX=159.5, CY=119.5, 高 0.55 m, 俯仰 12°）→ `PatrolRoad.dll`（复用 `patrol-vision-nav` 的 `common/bev/road/junction` 算法）→ `VnavFrameV2`（3608 字节，版本 2）：实际 BEV 边界点、中心曲线、置信度、路口候选、状态与错误码。
2. **规划**：`LocalPlanner` 只用视觉输出（不读场景样条/真值位置），生成米制轨迹点与速度序列；路口分支需要连续视觉确认；`status==3`、过期/遮挡、置信度 <0.25 或不可拟合帧立即停车；`status==2` 仅在有界低置信慢行预算内允许低速前进（累计 ≤6.0 s 且 ≤2.0 m、目标速度 ≤0.30 m/s，连续 OK ≥1.0 s 才重置，超预算立即停车）；仅在目标分支已被视觉确认且车辆进入急转盲区时，允许按轮速+横摆角速度对上一帧视觉规划做**最多 2.5 s / 2.0 m** 的受限延续（不读取场景真值，目标分支为直行时不生效，超时即停）。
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
# 3) 快速回归（physics / projection / vision / anomalies / branch / frozen；含 7 个负例自检）
.\Scripts\run_regression.ps1 -Mode fast
# 4) 全量回归（再加 route / perf / shots / demo，约 20 分钟）
.\Scripts\run_regression.ps1 -Mode full -OutRoot Docs\Evidence\V21\regression_full
```

`build.ps1` 调用 `D:\G\ProfessionalSoftware\Editor\Unity.exe -batchmode -nographics -projectPath <本目录> -executeMethod PatrolV2.EditorTools.PatrolV2Builder.BuildAllAndPlayer -quit`。

## 重要说明与当前限制

- **底盘型号**：本地固件资料仅给出候选值，实车底盘未确认；默认使用 `TOP_AKM_DL`（轮距 0.595 m / 轴距 0.525 m），整套车辆参数为“仿真参数·待标定”，界面常驻标注。
- **无地图**：未接入真实地图/GNSS，界面明确显示“无地图 · 仅局部循迹”；所有轨迹均来自相机视觉检测。
- **Puddles 已移除**：低反光深色水洼会被现有视觉模型分割为路面障碍导致置信度跌破门限，为保证纯视觉链路真实可用已从场景生成器移除。
- 测试结果、已完成/未通过/暂定值见 `Docs\实测报告_V2.1.md`，阶段进度见 `Docs\PROGRESS.md`，整改与差距清单见 `Docs\整改报告_V2.1.md`。
- V2.1 已修复：黑草柱（改为窄草叶几何+亮色材质）、等宽亮绿路肩（宽度随弧长起伏、颜色压暗）；支路口部恢复 V2 原始窄口几何（避免汇入口主路视觉置信度跌破门限），仅支路内部加宽，保证纯视觉在进入支路后仍可识别路面。未引入外部下载资产，无许可风险，但写实等级不达 GTA V 目标。
