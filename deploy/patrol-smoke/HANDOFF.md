# 复审交接 V1.1

工作树 `D:\AAArobot\smoke11`，分支 `feature/patrol-smoke-v1-1`。P0 `06a2e802ed4d469d6cd8f371178d016db12d8dbe`；交付 SHA 见 release/COMMIT.txt。V1 7fd98a584f503930daa646e99906fbe89f303fe3 曾成功推送并核对。此次旧地址及迁移后的 YuYunchang22/yrt-- 均连接失败，未能复核远端更新。V1.1 本地提交，未推送。V1 仍在 patrol-smoke-work。

按 V1.1_REVIEW.md、TEST_REPORT.md、MODEL_CARD.md 顺序复审。三个 ZIP 分目录解压，Get-FileHash 或 sha256sum 核对 SHA256SUMS。源码增量在 release/incremental.patch。运行包解压后执行 .\run.ps1，完整步骤、续跑命令和补数见 README。只读 V1 原始包。

证据包 logs/commands.csv、runs/*/curve.csv、logs/curves.png、logs/checkpoints11.csv、logs/*-lock.json、runs/demo-moving、runs/review-clip、runs/events-*、runs/road-*。D-Fire 受限截图按 release/LOCAL_MEDIA.txt 在本机复核。未包含训练检查点、原始数据或通信配置。原训练目录保留 best/last.pt，可用原命令加 --resume。

# V1.1 复审 · 2026-12-18

V1 失败复现：0.26、0.90 两组 10 Hz 每 9 帧命中一次，均在 18/27/54 帧疑似、复核、升级。修复提交 `06a2e802ed4d469d6cd8f371178d016db12d8dbe`。`logs/v1-failure.txt`、`logs/P0.stdout`、`logs/tests.stdout` 记录修复前后结果。最短运行：解压 smoke-runtime-v11.zip，标准 CPython 3.12 下执行 `.\run.ps1`。

1. 320 全图固定 .25：V1 18/493，候选 63/493（12.78%），P=69.43%，R=59.08%。
2. 静态 640 命中 104，全覆盖分区命中 103；对应 FP 为 1688 和 3939。不能视为行驶检出率。
3. 仅改时序，原 5 个 FIRESENSE 正片命中 5，重复 1，负片 248.2 秒疑似由 1 降到 0。修复后样片仍可能对同一股烟分轨。

建议离线复审使用 candidate FP32（control），保留 baseline。未验证独立值守。

| 目标 | 实测判定 |
|---|---|
| 小框至少 50 | 通过 |
| 总体 R≥49.71% | 通过 |
| P≥73% | 红项 |
| 静态分区小框≥15% | 通过 |
| 量化两项下降均≤2pp | 红项 |

红项：60 分钟人工确认清晰无烟与其中 30 分钟移动均未验收；11 段正片不能证明至少 10 个相互独立的野外真烟事件。原负片和留出负片约 284 秒，距 60 分钟仍差约 55.3 分钟，移动补充片未经逐帧人工确认，不计入。无法证明每小时≤3 次。原车远处初烟、尾气、水汽和更多恶劣条件仍缺。V2、指定 OneDrive 视频、飞腾派 V3、并发抖动、RTT 均未完成。

完整数据、错误升级、延迟和性能见 TEST_REPORT.md。部署前应扩大人工标注并进行实板复核。

| 组 | 发现 | 漏 | 重复 | 负片疑似 | 错误升级 | 负片小时 | 次/h | 疑/复/升/解 | 全扫轮数 |
|---|---|---|---|---|---|---|---|---|---|
| V1模型+新时序 | 5 | 0 | 1 | 0 | 0 | 0.06894 | 0.0 | 6/5/5/1 | 0 |
| off | 5 | 0 | 0 | 1 | 0 | 0.06894 | 14.5 | 6/5/4/1 | 0 |
| low | 5 | 0 | 7 | 4 | 0 | 0.06894 | 58.02 | 16/14/3/6 | 187 |
| high | 5 | 0 | 12 | 4 | 0 | 0.06894 | 58.02 | 21/13/6/9 | 904 |
| 留出off | 5 | 1 | 3 | 0 | 0 | 0.01 | 0.0 | 8/6/6/3 | 0 |


红项：原负片 248.2 秒中候选 off 有 1 次误报，折算 14.50 次/小时，超过 3 次目标。停稳样片同一烟源产生 3 个 ID，分区扫描增加误报和重复，默认关闭。未对留出片调参。

运行包已从独立中文空格路径验证，移动/停稳为 candidate，未知模式为 V1 回退，每种 407 帧，31 项测试通过。首次离线安装找不到 numpy 缓存，改用已缓存索引后通过。参见 logs/check-runtime.stdout、logs/package-check.stderr。
