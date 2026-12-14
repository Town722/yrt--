# 巡查告警融合通信 V1.1

飞腾 Linux 管理域侧的离线告警通信模块与本机端到端演示。目标：**疑似即报、复核更新、弱网保告警、恢复补证据**。不连接实车或云服务器，不改现有遥控、编码、推流、网关和底盘。

V1.1 是在 GPT 首轮审查后的修复版：保留 V1 的独立分支与总体框架，只修边界问题、补齐公平基准和回归测试。完整修改清单与实验数据见 [V1.1-变更与实验报告.md](V1.1-变更与实验报告.md)。

## 1. 基线

| 项目 | 值 |
| --- | --- |
| 仓库 | `https://github.com/Town722/yrt--.git` |
| 工作树 | `D:\融合通信项目\07-开发\patrol-alert-v1` |
| 分支 | `feature/patrol-alert-fusion-v1`（track `origin/main`，不合并） |
| V1 基线 | `90c9cda33f127b87753c2d9c761071bc5802a7ce`（V1 HEAD） |
| V1 功能提交 | `ba0011b18f22346a2ddf0a2d6acb42e4cde2313f` |

`D:\融合通信项目\01-源码\three-link` 是资料副本，不是 Git 工作树。`origin/main` 没有 `adaptive_fusion_v2.py`，因此以 vendor 副本引入，未修改一行。

`vendor/adaptive_fusion_v2.py`：SHA-256 `910D59324BB1F1C0DBFBAAE92606C57CF78BEE37BE62C593BDFC566F6DA7E9C7`，14069 字节。只复用 `Policy` 与 `Path`；V1.1 的 `v2-real` 基准直接调用 vendor `Scheduler`，用于公平对照。

## 2. 目录

```text
deploy/patrol-alert/
├── patrol_alert/
│   ├── config.py      参数集中配置，标注单位与来源
│   ├── clock.py       可注入时钟：单调计时 + 墙钟年龄
│   ├── event.py       事件模型、跨重启事件 ID、版本台账
│   ├── wire.py        紧凑线格式：摘要/详情/媒体/ACK（ACK 39 B，带 seq）
│   ├── v2_adapter.py  v2 Policy/Path 的最小适配层
│   ├── links.py       三链路观测：按期/迟到/丢失/未知，逐链路反馈时间
│   ├── lora.py        LoRa 空口预算、限频、遥控预留
│   ├── store.py       持久队列、媒体任务、TTL、重启恢复
│   ├── planner.py     发送计划与媒体逐级降级（候选链路持续计时）
│   ├── sender.py      车辆侧发送端：seq 关联 ACK、恢复屏障、证据补传
│   ├── receiver.py    地面站：先落盘再 ACK，媒体单独确认
│   ├── simulate.py    本机故障注入网络
│   ├── loopback.py    回环世界
│   └── testing.py     测试/演示工具
├── tests/             80 项单元与端到端测试
├── samples/           小型合成样例
├── vendor/            v2 原样副本与来源说明
├── demo.py            任务书要求的完整序列演示
├── benchmark.py       7 场景 × 4 策略 × 30 seeds 公平基准
├── replay.py          已有实验数据的只读回放适配器
└── README.md
```

纯标准库，Python 3.13.16 验证；可在飞腾 Linux 的 Python 3.10+ 运行（未在飞腾实机执行，见"未验证"）。

## 3. 关键设计（V1.1）

- **疑似即报**：`submit()` 先落事件日志和队列，再异步发送；不等待复核、不等待所有传感器、不等待车停。
- **摘要多路冗余**：每条可用链路各发一份 60 B 摘要；LoRa 只发摘要，且要过空口预算。单路可用立即发，不等其他路。
- **ACK 精确关联**：ACK 为 39 B，回显发送 `seq`；发送端用 `recent`（上限 256，只淘汰已结算记录）区分 `acked`、`late_ack`、`duplicate_ack`、`unknown_ack`、`mismatched_ack`、`storage_failed`。超时只表示"没在 RTO 内回来"，迟到 ACK 仍确认事件但不更新 SRTT；任一路确认后其余在途副本标 `superseded`，保留给迟到 ACK 记录"另一路也送达"，不再制造假超时。
- **链路状态**：复用 v2 `Path` 的 EWMA 按期率、丢失率、平滑 RTT、UP/DOWN/WTR 迟滞；额外区分 `late`、`lost`、`unknown`，且每条链路单独记录最近有效反馈，避免 WiFi 的 ACK 把 4G/LoRa 误判成已恢复。
- **媒体迟滞**：视频升档从"候选链路连续满足条件"开始计时，候选链路变化或质量跌破门槛立即重置；从 `none` 恢复先回图片档，视频再等 `recover_hold_s=10 s`，不会在网络刚恢复时立刻发视频。
- **媒体降级与证据**：视频 → 图片 → 摘要；只选一条宽带链路。活动告警产生的视频 `retain=True`，降级时 `paused` 并记 `paused_evidence`；解除后的实时视频可 `abandoned` 并记 `abandoned_live`。证据任务连续 3 次媒体超时只进入可观测退避，不标 failed；恢复后优先补传，旧版本保留证据也不再因最新版无媒体而消失。待补传证据过期/被队列丢弃会显式告警 `evidence_expired`/`evidence_dropped`。
- **队列持久化**：逐行 JSON + fsync；ACK/媒体确认先写 journal 再改内存，写失败返回 `ack_storage_failed`/`media_ack_storage_failed`，不会"内存已确认、盘上没有"。每拍执行 TTL 过期，过期/丢弃也先落盘再改内存；长时间无新事件时同样生效。
- **恢复**：链路从 down 回来（或重启时队列有未确认项）先同步最新有效状态，必须等最新状态确认后才补历史；历史过滤 `expired/dropped/confirmed`，补传带 `backfill` 标记；恢复期间出现新版本会重新回到同步阶段；恢复中再次断网时暂停。已解除事件拒绝复活。
- **LoRa 预算**：9600 8N1、10 bit/字节、60 B 摘要 UART 62.5 ms，加 39 B ACK 共 99 B，再加 120 ms 固定开销，单帧约 **223 ms**；限频 1 帧/s，预留 50% 给遥控，单帧上限 96 B。`fixed_overhead_s`、`reserve_ratio`、`ack_bytes` 标为模拟/工程值，不声称实测。

## 4. 运行

```bash
cd deploy/patrol-alert
python -m unittest discover -s tests -v     # 80 项
python demo.py                              # 完整故障序列
python benchmark.py --seeds 30              # 7 场景 × 4 策略
python benchmark.py --seeds 30 --json D:\tmp\bench.json
python replay.py --file <历史 TX JSONL> --file <历史 RX JSONL> --json D:\tmp\replay.json
```

Windows 下运行时目录默认 `D:\融合通信项目\07-开发\_runtime\...`，每次 demo 建独立 `run-<时间>` 子目录，避免上次队列污染。Linux 下默认 `~/.local/state/patrol-alert`，可用 `PATROL_RUNTIME` 或 `--root` 覆盖。

## 5. 测试结果

`python -m unittest discover -s tests`：**80 passed**。

新增回归文件：

| 文件 | 覆盖 |
| --- | --- |
| `tests/test_media.py` | 99 s 不可用、100 s 恢复只到 image；109.9 s 仍 image，110.1 s 才 video；候选链路切换/质量下降重置计时 |
| `tests/test_ack_semantics.py` | 未知 seq、重复 ACK、迟到 ACK 不污染 SRTT、旧 ACK 不影响新重试记录、另一路确认后本路副本不假超时 |
| `tests/test_recovery.py` | 最新状态 ACK 屏障、旧版本 ACK 不开门、过期历史不补传、恢复中再次断网、其他链路 ACK 不误启动本链路恢复 |
| `tests/test_persistence.py` | ACK 写盘失败不确认、无新事件 TTL 过期 |
| `tests/test_media_evidence.py` | 证据暂停不标 failed、恢复带 backfill、实时视频可 abandoned、旧版本保留证据不丢、证据过期显式告警 |
| `tests/test_replay.py` | measured/replay/counterfactual 标签、到达率/迟到率/时延、缺失时延为 unknown 而非 0 |

## 6. 演示（`python demo.py`）

序列：正常巡查 → 疑似（带媒体）→ 网桥断 → 4G 拥塞 → 仅 LoRa → LoRa 上行丢包 → 三路全断期间升级 → 进程重启 → 网桥恢复先同步最新再补传 → 解除。

V1.1 的演示输出会打印每步决策、媒体档位、地面站接收和最终确认延迟；具体数字随种子和运行时目录变化，以实际输出为准。演示只使用合成事件，不含真实坐标。

## 7. 基准（纯模拟，30 seeds/场景）

7 个场景：`stable`、`random_jitter`、`periodic_outage`、`burst_congestion`、`one_way_failure`、`full_outage_recovery`、`multi_device`。4 个策略：`fixed`、`v2-simple`、`v2-real`、`fusion`。同一 seed 下故障轨迹、业务负载、发送预算和 ACK 观测相同；`fixed` 只看自己的 ACK 历史，不读仿真通断真值。

关键结果（完整 28 行表见报告）：

| 场景 | 策略 | 样本 | 按期% | 送达% | P50 | P95 | P99 | 未确认 | 冗余 KB | 切换 | LoRa% | 恢复 s |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| stable | fusion | 120 | 100.0 | 100.0 | 0.20 | 0.20 | 0.30 | 0 | 1.4 | 0.20 | 2.23% | — |
| random_jitter | fusion | 120 | 100.0 | 100.0 | 0.20 | 0.60 | 0.80 | 0 | 2.2 | 0.27 | 1.86% | — |
| periodic_outage | fusion | 120 | 100.0 | 100.0 | 0.20 | 0.30 | 1.20 | 0 | 1.3 | 0.10 | 1.49% | — |
| burst_congestion | fusion | 120 | 100.0 | 100.0 | 0.20 | 0.20 | 0.20 | 0 | 6.5 | 0.13 | 1.62% | — |
| one_way_failure | fusion | 120 | 99.2 | 100.0 | 0.20 | 1.30 | 1.30 | 0 | 1.8 | 1.97 | 1.80% | — |
| full_outage_recovery | fixed | 90 | 66.7 | 66.7 | 0.13 | 0.13 | 0.13 | 30 | 3.8 | 0.00 | 0.00% | — |
| full_outage_recovery | v2-simple | 90 | 66.7 | 66.7 | 0.13 | 0.13 | 0.13 | 30 | 3.6 | 0.00 | 0.00% | — |
| full_outage_recovery | v2-real | 90 | 66.7 | 66.7 | 0.13 | 0.13 | 0.13 | 30 | 3.6 | 0.00 | 0.00% | — |
| full_outage_recovery | fusion | 90 | 31.1 | 100.0 | 10.50 | 18.90 | 18.90 | 0 | 3.4 | 0.00 | 0.00% | 0.90 |
| multi_device | fusion | 240 | 100.0 | 100.0 | 0.20 | 0.30 | 1.20 | 0 | 2.3 | 0.27 | 3.33% | — |

读法：

- 稳定/抖动/拥塞场景下四策略都能 100% 送达；fusion 的 P50 约 0.20 s，高于 `fixed` 的 0.13 s；`stable`/`random_jitter`/`periodic_outage` 的冗余字节低于基线，`burst_congestion` 的 6.5 KB 略高于 `fixed` 的 5.8 KB。
- 全断场景的"按期率"低是物理必然：事件在断链期间提交，恢复前无法确认。关键差异是 **fusion 未确认 0，三个基线各丢 30 个样本**；fusion 的 P50/P95 是用恢复后补传换来的，不是稳态延迟。
- `multi_device` 中 fusion 最终送达 100%、按期率 100%、P95 0.30 s，与三个基线同档；这是 3 设备 × 8 个版本的并发结果，不能外推到更多车辆。
- 所有数字均为模拟，不是实车性能结论；V1 的 5-seed 混合场景表已废弃，不与本表混用。

## 8. 回放（实测数据，只读）

`replay.py` 按 `(run, seq, link)` 对齐历史 TX/RX，不把历史轨迹倒灌进发送器，不生成"换算法会怎样"的反事实。标签为 `data_type=measured`、`mode=replay`、`counterfactual=false`。

本次使用 `rk3588-latest-experiments-final.jsonl` + `tx-20261210-2332.jsonl` + `rx-20261210-2332.jsonl` + `link-20261210.jsonl`：

| 链路 | TX 唯一 | 到达 | 有效（adopted） | 迟到 | 重复 | 到达% | 有效% | 迟到% | 重复% | P50 ms | P95 ms | 时延样本 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 4g | 74 | 74 | 0 | 1 | 73 | 100.0 | 0.0 | 1.4 | 98.6 | — | — | 0 |
| lora | 74 | 0 | 0 | 0 | 0 | 0.0 | 0.0 | 0.0 | 0.0 | — | — | 0 |
| wifi | 74 | 74 | 74 | 0 | 0 | 100.0 | 100.0 | 0.0 | 0.0 | 68.95 | 70.08 | 74 |

4G 的 74 个 TX 全部到达，但 73 个是重复、1 个迟到，说明该窗口内 4G 主要承担冗余副本，不是首次送达链路；LoRa 在该窗口 0 到达，不能据此推断 LoRa 长期不可用。链路日志记录 1 次 offline，累计 1515 ms，最大 1515 ms。

## 9. 失败项、未验证项

- 未在飞腾 Linux 实机运行；只在 Windows + Python 3.13 验证，Linux 路径/串口未接。
- 未接真实 LoRa/4G/网桥，未实测空口占用；`fixed_overhead_s`、`reserve_ratio`、`ack_bytes`、媒体大小均为工程/模拟值。
- 媒体只做分块模拟，不编码真实视频；证据补传是文件块级，不保证视频可播放。
- 基准里的 `fixed` 与 `v2-simple` 是公平化后的简化基线，不等同于原程序全部行为；`v2-real` 复用 vendor `Scheduler`，但它原本面向短包，不保证是原工程的最优配置。
- 回放只覆盖有 TX 对照的窗口，缺 TX 的 RX 只计入 `rx_only`，缺失时延保留 unknown；不编造反事实。
- 长稳、断网数小时、磁盘写满后的恢复未做长时间跑测；测试覆盖的是单次故障与重启。

## 10. 回退

- 本分支只新增/修改 `deploy/patrol-alert/`，未修改现有 `deploy/three-link`、遥控、编码、推流、网关或底盘。
- 回退：`git checkout main` 后删除工作树，或 `git branch -D feature/patrol-alert-fusion-v1`；原分支 `backup/nx-leg-before-deploy-20261208` 未被触碰。
- 不合并、不强推；分支只推自己的远端同名分支。

## 11. 参数来源

`python -c "from patrol_alert.config import describe; ..."` 可打印完整参数表。核心值：告警确认时限 2.0 s、反馈陈旧 3.0 s、迟到窗口 5.0 s、重试退避 0.5/1/2/2/2 s、队列 TTL 600 s、解除 TTL 120 s、LoRa 9600 8N1、限频 1 帧/s、预留 50%、单帧上限 96 B、视频 48 KiB、图片 8 KiB、回升迟滞 10 s。