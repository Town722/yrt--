# PROGRESS — PatrolForest V2.1 整改

基线：`D:\融合通信项目\07-开发\PatrolForestV2`（提交 `950200c`，保留不动）
V2.1 工程：`D:\融合通信项目\07-开发\PatrolForestV21`（Unity 6000.3.30f1，本地分支 `main`，无远端/不推送/不接实车）

## 已完成并验证

- [x] V2 基线快照到独立目录（排除 Library/Temp/Logs/Build，保留 `.git`、Assets+meta、Native、Packages、ProjectSettings、脚本）
- [x] 记录 V2 基线信息（`Docs/Evidence/V21/before`：10 张截图、physics/projection/vision/route/perf/branch/anomalies 摘要）
- [x] P0-1 无路停车判定：取消 `status 2/3` 兜底通过；三类停车均要求 plan stop + zero cmd + 实际速度<0.05 m/s 保持 + 驻停位移；独立验证 plan/zero/actual/brake/hold 与注入前逐帧原始日志
- [x] P0-1 低置信预算：仅 `status==2 && fitted && metricValid && confidence>=0.25` 可低速慢行，累计 ≤6.0 s 且 ≤2.0 m、目标速度 ≤0.30 m/s，连续 OK ≥1.0 s 才重置；`status==3`/遮挡/掉帧/不可拟合/超预算立即停车；`lowconf/planner_unit`（lowTotal=352、crawlFrames=302、stopFrames=50、闪断 30/30 stop、长恢复重置通过、violations=0）
- [x] P0-2 去掉 0.32 s 固定延迟门槛；删除固定 1.2 s 通过线；遮挡/掉帧恢复要求 !stop + valid + 指令/速度恢复
- [x] P0-3 回归脚本：fast/full、唯一目录、严格字段/断言校验、非零退出、7 个负例自检；perf 强制 1920×1080 可见窗口，shots 可见窗口；全量 `REGRESSION PASS mode=full failures=0`
- [x] P0-4 岔路接管闭环：左右支路均稳定前进 ≥10 m、在界内、左右舵向相反（支路口部恢复 V2 原始窄口、仅内部加宽 + 视觉路口确认后的 2.5 s/2.0 m 受限盲区轨迹延续；左 10.50 m / 右 10.51 m）
- [x] P0-5 编码器里程：分段测试；稳态误差 0.91%（原 7.96%），全段 1.78%；滚阻修正
- [x] P0-6 制动物理：最大减速度 7.73 m/s²（原 18.29），急停距离 0.059 m，PASS；测试口径同步
- [x] P1 路线终点交付：route 356.41 s 完成，`route_pass=true`，终点驻停延迟 3.59 s、dwell 2.00 s、终点误差 3.04 m、越界 false、碰撞 0，最大横向偏差 0.074 m
- [x] 性能：1920×1080 可见窗口 600.02 s，平均 237.35 FPS，1% low 113.66，P95 7.111 ms，stall>1s 0，peak single frame 126.953 ms（不截断），视觉更新 19.44 Hz（目标 20），native_error 0
- [x] 黑草柱修复（窄草叶几何 + 亮色标准材质）+ 路肩宽度/颜色修正；修复支路口部加宽污染主路视觉置信度问题
- [x] 证据归档：`regression_full/`、`after/{screenshots,route,perf,vision,physics,anomalies,branch,demo}`、`clips/demo_55s.mp4`、`licenses/README.md`
- [x] 本地 README / CHANGELOG / 许可清单 / 整改报告 / 实测报告 / Evidence PROGRESS / CHANGELOG
- [x] 本地 Git 提交（仅本地，无远端推送）

## 验收分项（独立判定，不相互抵消）

| 项 | 状态 | 说明 |
|---|---|---|
| 功能与判定整改 | **通过** | fast+full 严格回归全 PASS（7 负例被拒；10 场景 PASS） |
| 路线闭环 | **通过** | `route_pass=true`，`s_final=343.41`，含终点到达/驻停 2 s/不越界/零碰撞 |
| 性能 | **通过** | 1920×1080 600 s：237.35 FPS，1% low 113.66，stall 0 |
| 连续驾驶录屏 | 已提供 | `clips/demo_55s.mp4`（55 s、1598×899、30 fps） |
| 写实美术样板 | **未达标（红）** | 仍为程序化低多边形；无外部 PBR/写实树木/高模车轮；黑草柱与荧光路肩已修 |

## 未完成/风险

- GTA V 级写实美术改造未完成：无 2K PBR 贴图、无带枝杈/根系/透光叶簇的外部或 Blender 树木、无高模轮胎/轮毂/悬架；未下载外部资产，无对应许可记录。
- 底盘尺寸/相机参数仍为“仿真参数·待标定”；分支盲区延续与低置信慢行预算均为受限视觉衔接，边界（2.5 s/2.0 m 与 6.0 s/2.0 m、仅对已确认目标分支/status2 可拟合帧生效）需 GPT 复审确认。
- `frame_timing_samples=0`：本机 Unity FrameTimingManager 未返回 CPU/GPU 帧计时样本，已如实记录为 0，不应当作 0 ms。
- 低置信静止/异常样本仍可能触发停车；J1 汇入口前约 94.4 m 静态置信度 0.354、J1 通过依赖有界 slow-crawl 预算；未放宽任何视觉/停车测试标准。