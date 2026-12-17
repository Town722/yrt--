# PROGRESS — 阶段进度

任务依据：`D:\融合通信项目\07-开发\DS-Unity山林巡查车V2开发与验收指南.md`
工程目录：`D:\融合通信项目\07-开发\PatrolForestV2`（独立工程、独立本地 Git 分支 `main`，仅本地提交，无远端、不推送、不接实车）

## M0 环境核对与独立工程 — 完成

- [x] 核对 V1 原型 `..\PatrolForest` 与底盘固件资料（`_scratch\c50x\WHEELTEC_C50X_2026.11.04`、`06-底盘资料`）
- [x] 创建独立 Unity 工程（Unity 6000.3.30f1），保留 V1 不动
- [x] 最小相机渲染原型：`Docs/Evidence/M0/prototype_view.png`、`prototype_camera.png`、`prototype_rerun.log`
- 说明：V1 原型为最小相机渲染原型，非完整可运行小游戏工程，因此 V2 从空工程独立搭建场景/脚本/桥接。

## M1 物理四轮阿克曼底盘 — 完成（全部 PASS）

- [x] `VehiclePhysicsController`：Rigidbody + 4×WheelCollider，100 Hz 物理步；前轮独立转向 + 阿克曼内外轮差；后轮双电机闭环 + 电子差速
- [x] 后轮双编码器按物理步脉冲计数（CPR=36000）
- [x] 修复物理根因 ①：轮心安装高度 `mountY = radius + suspDist*(1-targetPos) = 0.16525`
- [x] 修复物理根因 ②：悬挂刚度/阻尼按 24 kg 小车重算（≈1662 N/m、≈130 N·s/m），`rb.sleepThreshold=0` 且每步 `WakeUp`
- [x] 修复物理根因 ③：驱动时 `frontBrake=0`
- [x] 清除全部临时调试代码；skidpad_symmetry JSON 格式化修复
- [x] 证据：`Docs/Evidence/M1/physics/`（`physics_summary.json` 全 PASS；7 份 CSV + encoder 2 份 CSV）
- 复现：`Build\Patrol.exe -scenario physics -out Docs\Evidence\M1\physics`

## M2 视觉感知、局部规划与左侧第一视角 — 完成

- [x] 原生桥 `Native/Bridge.cpp`：`VnavV2_*` 新增 V2 结构体（3608 B, ver 2），实际 BEV 边界/中心线/置信度/路口候选；复用 V1.1 算法基线 `default.cfg`
- [x] 算法相机 320×240 手动 ~15 Hz 采集，输入 bottom-up 翻转
- [x] 平地投影自测：max_error_px=0.7071（阈值 2.0，PASS），结构体大小 3608/3608，ver=2
- [x] 视觉探针：init_ok、169 帧、0 原生错误、平均延迟 5.74 ms；遮挡停车延迟 0.05 s、恢复 0.05 s；掉帧停车延迟 0.32 s；无路/遮挡期间 status=3
- [x] 左侧常驻 4:3 第一视角窗：路缘绿、视觉中心白虚线、规划轨迹青、扫掠区半透明带、预瞄点黄、实测舵角预测轨迹橙虚线、阻断/停车红、路口候选紫；`F` 切换原图/BEV 叠加，`E` 冻结导出三件套（叠加图正向修复）
- [x] `LocalPlanner` 不读场景样条/真值；异常立即停车；低置信度 status=2 限速 ≤0.30 m/s 慢爬解除静态死锁
- [x] 目标分支：路口连续确认后 8 s 视觉锁定 + 按车速推算相对距离，分支弧起点下限 0.15 m，使分支转向真实执行（`branch` ±20.25° 反向）
- [x] 证据：`Docs/Evidence/M2/projection/`、`Docs/Evidence/M2/vision_probe/`、`Docs/Evidence/M2/frozen/`
- 复现：`Build\Patrol.exe -scenario projection -out ...`；`-scenario vision -duration 12`；`-scenario frozen`

## M3 精品林道、车辆与 HUD 美术 — 完成（程序化低多边形风格）

- [x] 车辆：橙色车身、防滚架、车顶相机支架与镜头、前保险杠、警示灯、轮毂与越野胎、泥挡
- [x] 场景：346.45 m 林道（主路宽≈2.85 m、窄段 45–52%、3 路口：J1 右转 / J2 十字 / J3 左转、终点）、低多边形针叶/阔叶树、灌木/岩石/倒木/路牌/警示柱/远山、草地与路肩；主路高程拉平至 y=0 以匹配 V1.1 BEV 平地标定，地形苔藓覆盖提高避免分割泄漏
- [x] 三天气：晴 / 阴 / 薄雾；三档 profile F1/F2/F3
- [x] HUD：标题、无地图声明、目标分支、视觉状态、遥测、左窗叠加；正常窗口 1920×1080 截图 01–10
- [x] 证据：`Docs/Evidence/M3/shots/`（01 hero、02 林道、03 路口、04 车轮特写、05 薄雾、06 阴天、07 俯视、08 HUD 起点、09 HUD 路口、10 左窗原图）
- 复现：`Build\Patrol.exe -scenario shots -out Docs\Evidence\M3\shots -screen-fullscreen 0 -screen-width 1920 -screen-height 1080`（可见窗口）

## M4 完整路线、异常、性能与交付 — 完成

- [x] 全程路线 `route`（`-duration 720`）：`completed=true`，s_final=341.45/346.45 m，用时 473.72 s，最大横向偏差 0.164 m，停车 0 s，碰撞 0，min_conf 0.420，status=1 占 4738/4738，经过 J1/J2/J3
- [x] 异常测试 `anomalies`：遮挡停车 0.07 s/恢复 0.13 s、掉帧停车 0.30 s、无路 status=2、复位恢复 2.07 s，全部 PASS（6/6）
- [x] 目标分支对照 `branch`：同一 J2 位姿左/右目标转向相反（+20.25° / −20.25°），叠加轨迹分离，`steer_signs_opposite=true`；切入支路后视觉无路停车（已如实说明）
- [x] 静态扫描 `scan`（每 2 m，172 点）：171 点 status=1；仅 s=344.0 m（超过完成判定点）status=3
- [x] 性能 `perf`（600 s 实时，1920×1080）：平均 236.86 FPS，1% low 113.79 FPS，帧耗时 P95 7.568 ms，Total Allocated 102.05 MB / Reserved 190.98 MB，RTX 4060 Laptop 8GB
- [x] 60–90 s 实机演示视频：`Docs\演示视频_山林巡查车V2.mp4`（81.50 s，1280×720，30 fps，含车辆特写/左右转向/后轮计数/林道/左窗真实规划/遮挡制动与恢复）
- [x] 一键启动 `RunPatrol.cmd`、`build.ps1`、`build_native.ps1`、`Scripts\run_regression.ps1`（快速回归全部 PASS）
- [x] `README.md`、`Docs\车辆参数来源表.md`、`Docs\资产许可表.md`
- [x] `Docs\实测报告.md` 最终数据汇总（含已完成/未覆盖/暂定值/复现命令）
- [x] 清理诊断探针目录、历史冻结帧与旧 Build 产物
- [x] 本地 Git 提交（分支 `main`，无远端，不推送）

## 待用户确认 / 暂定项

- 实车底盘型号与尺寸：默认 `TOP_AKM_DL`，按指南候选表取 0.595/0.525 m（固件头为 0.585/0.530 m），界面角标“仿真参数·待标定”。
- 相机安装高度 0.55 m、俯仰 12° 为暂定值。
- 主路高程已拉平；分支段未实现整段闭环；三天气仅截图覆盖；未接实车。详见 `Docs\实测报告.md` §5。