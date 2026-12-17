# PatrolForest V2.1 CHANGELOG

基线：`PatrolForestV2` 本地提交 `950200c`（功能基线保留，不覆盖）。
V2.1 快照目录：`D:\融合通信项目\07-开发\PatrolForestV21`（含 `.git` 快照，独立本地提交）。

## P0 判定与异常测试

- `LocalPlanner`：取消无条件低置信慢爬与 `status==2/3` 兜底；改为仅对 `status==2 && fitted && metricValid && confidence>=0.25` 生效的**显式受限低置信慢行预算**（累计 ≤6.0 s、≤2.0 m、targetSpeed ≤0.30 m/s，二者任一超限立即 `stop=true/targetSpeed=0`；仅连续 OK ≥1.0 s 才重置，短恢复/闪断不重置）。`status==3`、过期/遮挡、置信度<0.25 或不可拟合帧立即停车。
- `LocalPlanner`：新增“目标岔路已视觉确认后的受限盲区延续”：仅当 `targetBranch∈{1,2}` 且已由视觉确认目标分支，才允许用轮速 + 横摆角速度对上一帧**视觉规划路径**推进，最长 2.5 s / 累计 2.0 m；超时、低速/超速、目标为直行或非目标分支时立即回落到停车逻辑；不读取路线样条/场景真值。
- `RunAnomalies` 重写：
  - 遮挡、掉帧、无路三类测试全部从注入前开始逐帧记录 `anomalies_raw.csv`；汇总 `anomalies.csv` 分别记录 `plan_stop`、`zero_cmd`、`actual_stop`（速度<0.05 m/s 连续 0.50 s）、保持 1.5 s 最大速度、恢复延迟。
  - 无路通过条件改为真实停车 + 命令为 0 + 实际速度/位移保持 + 注入到停稳水平位移 ≤0.40 m；彻底移除 `offStatus == 2/3` 兜底通过。
  - 低置信度单列为 `lowconf/planner_unit`（连续 120 帧低置信 → 20 帧短恢复不重置预算 → 10 轮 3 帧闪断必须全 stop → 150 帧长恢复后预算重置可再慢行），不计入三类停车通过数。
- `RunVisionTrace`：逐帧（不再隔帧）记录 `vision_trace.csv`；新增 plan/zero/actual stop 延迟、保持最大速度、恢复延迟；移除 0.32 s 固定延迟门槛。
- `RunBranchCompare`：双分支各 42 s，独立按支路折线计算进度/横向偏差/半宽；进入并沿目标支路前进 ≥10 m、全程在界内、左右舵向相反才通过；输出 `left_pass/right_pass/branch_pass`。
- `RunRouteTest`：不再到 341.45 m 立即中止；进入终点区后继续检查末端停车延迟、驻停 ≥2 s、终点误差、是否越界，输出 `route_pass`。
- `Scripts/run_regression.ps1` 重写：`fast/full` 两种模式；唯一输出目录；严格检查 JSON/CSV 字段存在性、非空、数值范围与全部 `pass` 断言；7 个负例（空 JSON、坏 JSON、branch 失败、route 未完成、no_road 失败、native_error>0、制动过猛）必须先被拒绝；缺失/无效字段/失败一律非零退出。

## 物理与编码器

- `VehiclePhysicsController`：后驱扭矩闭环由“轮速 omega 跟踪”改为“底盘速度跟踪 + 轮面滑移限扭”；`wheelDampingRate 0.25 → 0.02`（原阻尼在 1 m/s 产生约 63 N 当量滚阻，迫使轮胎滑 7–8%）。
- 制动：急停/驻车扭矩由 26/30 N·m 降为符合 24 kg、r=0.127 m 轮胎附着上限的 4.5/5.5 N·m（驻车 7→4 N·m 渐变）；`ResetState` 初始制动 30→7 N·m；单轮测试前轮制动 8→0。
- 物理直行测试改为分段：起步 1.2 s、稳态 3 s、制动 1.5 s；输出分段距离/编码器里程、滚动半径估计与编码器误差百分比。制动通过门槛改为 `stop_time∈(0.02,1.5)s`、`stop_dist<0.40 m`、`max_decel∈(2,12] m/s²`。

## 性能、视觉帧率与回归

- `RunPerf`：移除把 >1 s 长帧改写成 0.1 ms 的截断（`ft<=0` 才置 1e-6）；新增 `stall_frames_over_1s`、`stall_time_s`、`peak_single_frame_ms`、`route_resets`/`reset_on_stop`/`reset_at_route_end`、`route_completion`、`vision_updates`/`vision_update_hz`/`vision_target_hz`/`vision_dropped_frames`、`native_error_count`、内存与 `frame_timing_samples`，明确输出 `wall_clock:true`、`long_frames_clamped:false`。
- `VisionPerception`：视觉捕获/推理目标频率由 15 Hz 提升并在 `Initialize` 中强制为 20 Hz（Prefab 旧序列化值运行时被覆盖）；可见窗口 12 s 冒烟：19.00 Hz、avg 238.58 FPS、1% low 120.72、stall 0、native_error 0。
- `run_regression.ps1`：perf 场景改为可见 Normal 窗口（Hidden 窗口 vSync 失效会虚高到 13800+ FPS）；shots 必须可见窗口；新增 perf 断言（wall_clock、long_frames_clamped=false、stall 字段、vision_update_hz≥15、native_error=0、screen=1920×1080）与 shots/demo 输出断言。

## 场景与美术（已做的修改，写实仍未达标）

- `PatrolWorldFactory` 草丛：每丛 4 片窄收分草叶（不再交叉矩形卡片），36,000 次采样、近路密度衰减；`PatrolMaterials` 草材质由 `PatrolV2/Vegetation` 改为带叶面法线的亮色标准材质 → 修复车载视角黑色草柱。
- 路肩：宽度沿弧长按 `0.62+0.38*(0.5+0.5 sin(0.63s+1.7))` 起伏；顶点色压暗为 `(0.56,0.54,0.44)`；仍使用地表材质，避免引入与路面混淆的棕色土路材质导致视觉置信度跌破 0.30（实测降为 0.288 导致起步停车，已回退并验证）。
- 支路：恢复 V2 原始窄口折线（口部 2.05 m、原转折点），避免支路口部加宽与主路叠加污染主路视觉拟合（路口前约 4 m 处置信度曾跌至 0.35 触发低置信停车）；仅从支路局部位移 4 m 后把内部宽度渐增至 ~2.75 m（末端 ~2.46 m）。
- 未做/未达到：真实写实树木、轮胎高模、外部 PBR 贴图、GTA V 级画面；未引入外部下载资产。详见 `licenses/README.md` 与 `Docs/整改报告_V2.1.md`。

## 证据目录

`Docs/Evidence/V21/{before,after,clips,perf,vision,licenses,regression_fast,regression_full}`；`after` 取自最终构建跑的回归结果（screenshots/route/perf/vision/physics/anomalies/branch/demo）；`before` 取自 V2 `950200c` 证据；`clips/demo_55s.mp4` 为 55 s 可见窗口实录。

## 最终回归结果

`Scripts/run_regression.ps1 -Mode full -OutRoot Docs/Evidence/V21/regression_full` → `REGRESSION PASS mode=full failures=0`：7 负例均被拒；projection/physics/vision/anomalies/branch/frozen/route/perf/shots/demo 全部 PASS。route 356.41 s 完成（route_pass=true，s_final=343.41，terminal stop 延迟 3.59 s、dwell 2.00 s、误差 3.04 m、max_lat 0.074 m、碰撞 0）；perf 1920×1080/600.02 s（237.35 FPS、1% low 113.66、p95 7.111 ms、stall 0、peak single frame 126.953 ms 未截断、视觉 19.44 Hz、native_error 0、wall_clock=true、long_frames_clamped=false）。