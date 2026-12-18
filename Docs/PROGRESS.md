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
---

## PatrolForest V2.2（基于 291e8b4，本地分支 patrolforest-v2.2）

- [x] 独立工程 PatrolForestV22，保留 PatrolForestV21 与 V2.1 证据不动；仅本地提交、不推送、不接实车
- [x] 终点判定重构：区分进入终点区/主动到站/感知故障/超时，蓝色终点牌由原始 RGB 像素检测；normal/遮挡/丢帧/道路延伸 4 例 PASS；route 333.87 s 到站，误差 1.823 m，驻留 2.00 s
- [x] 无路：静态禁起步 + 行驶中自然断路拆分；静态停稳 0.55 s/位移 0.001 m；动态首无效帧计时 plan/zero 1.933 s、停稳 2.467 s、制动 0.567 m，PASS
- [x] branch 测试重构：三路口双向/偏置/缺侧/短遮挡/长遮挡，union 可行驶区 + 轮胎/扫掠包络，分列压边/越界/碰撞；盲行与遮挡子项通过
- [ ] **窄口 branch 全量矩阵 FAIL**：最终构建两次分别 10/12、9/12，J2_L_o1/J2_R_o2/J1_R_o2 低置信停车或越界，单跑 J2_L_o1 通过，用例间状态/时序耦合未修完
- [ ] **交叉回放 FAIL**：old_wide 9/12（right 越界），new_shape 7/12（left/right 未通过）；未调参、未放宽门槛
- [ ] **坡道观测 FAIL/退化**：主路线纵坡导致视觉 BEV 置信度在 s≈33 崩溃；回退平地后 slope 用例为 0° 纵坡，pitch 误差 0° 不能算通过
- [ ] **写实美术 FAIL**：PolyHaven 6 套 CC0 贴图已合规下载/归档/许可登记，但所有 PBR 绑定都会造成路线/分支视觉置信度下降，最终全部回退 V2.1 程序化材质；同机位对比画面无实质差异
- [x] 全程 route 最终 PASS：333.87 s，s_final 326.63，max_lat 0.067 m，碰撞 0，仅终点驻停 2.19 s，min_conf 0.288
- [x] 快速回归其它场景 PASS：projection/physics/vision/anomalies/terminal/slope(退化)/noroad_moving/frozen；负例自检 7/7
- [x] demo 80.03 s / 234.19 FPS；shots 10 张 1920×1080；V2.1 同机位对比图归档
- [x] 报告：Docs/实测报告_V2.2.md、Docs/资产许可表.md；证据 Docs/Evidence/V22/
- [ ] perf 600 s **未测/N/A**：进程结束但仅生成 player.log，无 perf_summary.json/逐帧 CSV；未用 demo FPS 冒充

---

## PatrolForest V2.3（基于 31d5d8c，本地分支 patrolforest-v3-field）

- [x] ResetTo 去 kinematic 写速度：恢复 dynamic、SyncTransforms、清零刚体速度/角速度，ResetState 后再次清零；日志无 kinematic 警告
- [ ] 第一物理步归零：实车档 PASS（平面/角/轮速/转角/编码器/回合隔离均0）；旧档首步 WheelCollider 残余 2.74 rpm（>1.0 门槛）FAIL
- [x] 回合编号隔离：PerceptionFrame.episode，plannerReset 递增、清 latest/视觉队列/重设计时；reset_probe episode2→3、seq30→32、latest3
- [x] RunPerf 增量落盘/心跳：每秒追加 perf_frames_1s.csv + 写 perf_heartbeat.json；12 s 短测和 600 s 正式测完整退出
- [x] Perf 600 s PASS：1920×1080，600.02 s，143813 帧，239.72 FPS，1% low 127.48，stall 0，peak frame 104.14ms，vision 19.24Hz/drop455/native_error0，exit_reason=duration_complete
- [x] 实车档 FIELD_AKM_12_8KG：质量12.8kg、轴距318.7/轮距321.2/轮径125×40.8mm、后轴中心地面原点、相机(0,240,353.7)mm pitch0、编码器500×4×5.18=10360、最小半径0.80m；旧档保留
- [x] 实车档编码器单测：正向103599、净0、绝对207198、19.9998圈（期望103600/207200/20，误差≤2计数）
- [x] 实车档物理11项 PASS：直行误差1.24%/总2.60%、L/R定圆R=0.628m对称、倒车、低附着、单轮悬空、10°坡、急刹0.18s/0.09m/10.43m/s²；调参失败记录保留
- [x] 实车档外观程序化1:1分件：银框/黑电池盒/计算盒/白网桥215×205×100/双天线(570/500)/前伸相机165×30×40/立柱轮系；`PATROL_VEHICLE_PROFILE=FIELD_AKM_12_8KG` 独立构建，默认旧档不受影响
- [ ] 实车档外观精细化：仍程序化盒体、无PBR/高模、光照偏暗、摆式悬挂未按实车建模（未达标）
- [ ] 实车档视觉/导航：未标定相机内参/畸变/深度对齐；10s探针遮挡/丢帧未恢复、final plan invalid FAIL，未跑实车档全程/岔路/终点
- [ ] 旧档窄口 branch 稳定性：最终构建原序 9/12 FAIL（J2_R_o1视觉静态低置信停车、J1_R_o2 progress0.63、J2_R_o2越界291样本）；反序/随机/三轮12/12未完成
- [ ] 右转10m越界独立修复：未完成；未放宽包络
- [ ] 材质对照 A/D/E/F/I/J（每场景≥3次路线+12转弯）：未执行/未测
- [x] 旧档 full route 最终默认构建复测 PASS：`Docs/Evidence/V23/route_final`，333.64 s，路线346.45/目标328.45/驻停326.61，到站误差1.843 m，驻留2.00 s，max_lat0.065 m，碰撞0，min_conf0.309
- [x] 文档：Docs/实测报告_V2.3.md、Docs/车辆参数与标定台账_V1.md、Docs/Evidence/V23/（保留 V2.2 证据只读）
- [ ] 本地提交 V2.3：提交后等待 GPT 复审；不推送、不接实车、不开发学习型绕行

## PatrolForest V2.4（基于 9613e69，本地分支 patrolforest-v4，待 GPT 复审）

- [x] 相机配置一致性：新增 field.cfg（0.240 m / 0°，hash DE855EE49EC29B97）；Bridge/VisionNative/VisionPerception 校验哈希与几何；投影 field PASS（0.7072 px，高度误差 0）；旧档 default.cfg 保持（投影高度偏差 0.1151 m 如实记录）
- [x] 复位首步残余轮速：首步 10 ms 制动锁存；old/field 两档 reset_probe 均 PASS，连续复位 cycle2/3 PASS，配置检查通过
- [x] 动态遮挡/丢帧/预停负例新门禁：old 与 field 六例均 PASS（occlusion/drop/prestop，实际停稳、恢复规划、重新起步、负例拒绝）
- [x] 实车档物理回归：physics_field 全项 PASS，质量 12.8 kg，编码器 abs 207198/207200，定圆 0.604/0.605 m
- [x] 旧档 route 回归：route_old_pass PASS（334.29 s，s_final 326.60，到站 1.848 m，lat 0.064，collision 0，FPS 59.98）
- [ ] 实车档 route FAIL：低机位视觉 conf≈0.271 持续（status=2），低于正常阈值 0.30，低置信慢行耗尽停车，420 s 仅 2.85 m；需提升视觉鲁棒性而非降阈值
- [ ] 旧档 narrow branch：10/12 PASS，0 越界/0 碰撞/0 压边；失败 J1_R_o2（progress 0.65 未完成）、J2_L_o2（未检测到有效道路）；三轮/反序/随机/wide/shape 冻结回放与实车档 branch 未完成
- [ ] 材质 A–J 完整矩阵未完成：当前 ApplyMaterialScenario 为天气/光照代理而非任务定义，PBR/真实坡道/路肩/树影缺失，shoulder_found=false；短探针仅作记录不作验收
- [ ] 写实建模：field prefab 重建并生成 10 张 1080p 截图（Docs/Evidence/V24/field_shots），两杆左高右低，但白盒过曝、无写实 PBR 资产、未达 GTA5 目标；未做顶点/侧视实测
- [ ] 实车档 600 s perf、terminal/noroad、V2.4 演示视频未执行
- [x] 文档与证据：Docs/实测报告_V2.4.md、Docs/Evidence/V24/、PROGRESS；保留 V2.3 证据与失败记录
- [ ] 本地提交 V2.4（仅本地，不推送、不接实车）

## PatrolForest V2.5（基于 907d732，本地分支 patrolforest-v5，待 GPT 复审）

- [x] 最小复现 diag_geom_v6 四组冻结帧：h024_p00 conf 0.5036 / fit0.9002 / vf1.0 / seg0.5594；h024_p12 conf0；h055_p00 0.6707；h055_p12 0.1518；noVisFit 消融已跑（DevEvidence/v25）。
- [x] geo.v25_visible_fit=1 接入 field.cfg 与 native/外部 road.cpp（DLL SHA256 8199B93B...E3A7FE）；未下调 0.30、未延长盲行预算。
- [x] 实车档 J1_R_o2 + J2_L_o2 串跑原序 3 轮全部 clean_pass=1 / oob0 / edge0 / collision0（branch_combined_round4/5/6）。
- [x] 旧高机位档 J1_R_o2 + J2_L_o2 串跑 2 轮 clean_pass=1 / oob0 / edge0（branch_combined_default_round1/2），原因为高机位开口锁存偏差，按相机档位校准 AOFF_L=1.30 / AMAX=6.1。
- [x] 测试判据修复：pre_speed 注入快照 + 前 1s 最小速度；遮挡新帧/断帧齿龄检测；预停真实调用同一 EvaluateInjectionGate 并以 plan_invalid 拒绝（优先检查控制门控）。两档 none/occlusion/drop/prestop 全部 acceptance_pass=true（vision_*）。
- [x] 实车档 12 个正常岔路矩阵已跑（branch_matrix_field_normal）：结果见 branch_runs.csv；J3_L 转弯后视觉无路停车 FAIL，未解决。
- [ ] 12/12 三轮/反序/固定种子乱序、缺失侧/盲行负例复跑未完成。
- [ ] 两档 route/terminal/noroad/复位/物理/600s 性能、真实 PBR A–J 矩阵、写实资产升级未完成（如实 NOT RUN）。
- [ ] 演示视频 Docs/演示视频_山林巡查车V2.5.mp4 + 报告 Docs/实测报告_V2.5.md；本地提交待完成。

## 2026-12-18 V2.5 实车档车辆模型重建（修正模型回退）
- 修复 build.ps1 未传 PATROL_VEHICLE_PROFILE 导致默认构建回退旧橙色 V2 车的根因；build.ps1 与 BuildPrefab 现默认实车档，仅显式 V2_LEGACY 才构建旧车。
- 按 2026-12-17 实车照片与尺寸书新增 BuildFieldBodyMeshV25 / BuildFieldWheelMesh：银色铝架与多孔顶板、圆角白蘑菇 GPS 罩（Mat_CarWhite）、前向黑色立体相机条对齐真实光心、黑电子盒/白标签、红黑线+黄 XT60、双电机/摆臂/避震、双天线(570/500 mm)、粗花纹黑胎+银色六辐分叉轮毂。
- 重建 prefab 引用 FieldBody_V25_LOD0(909d4c5b...99f5) 与 FieldWheel_V25_LOD0(a7553e1e...9cfe)；重拍 field_shots_v25 10 张、重录演示视频（1195 帧）并替换 Docs/演示视频_山林巡查车V2.5.mp4；报告第 6 节记录。
- 算法、阈值与测试判据未改动；历史模型与证据保留。
