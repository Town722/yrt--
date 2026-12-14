# 巡查告警融合通信 V1

飞腾 Linux 管理域侧的离线告警通信模块与本机端到端演示。目标：**疑似即报、复核更新、弱网保告警、恢复补证据**。不连接实车或云服务器，不改现有遥控、编码、推流、网关和底盘。

## 1. 基线

| 项目 | 值 |
| --- | --- |
| 仓库 | `https://github.com/Town722/yrt--.git` |
| 工作树 | `D:\融合通信项目\07-开发\patrol-alert-v1` |
| 分支 | `feature/patrol-alert-fusion-v1`（track `origin/main`，不合并） |
| 本地基线 | `965467100e4a4abbe3928db81ff6734a619511e7`（2026-12-07） |
| 基线来源 | `git fetch origin` 失败：`Recv failure: Connection was reset`，按任务书改用本地 `origin/main` ref |

`D:\融合通信项目\01-源码\three-link` 是资料副本，不是 Git 工作树。与仓库 `deploy/three-link` 对比：D 盘 65 个文件、仓库 53 个；共同文件中 38 个有差异，`git diff --no-index --stat` 汇总 **59 files changed, 3409 insertions(+), 301 deletions(-)**。仅 D 盘有 `adaptive_fusion.py`、`adaptive_fusion_v2.py`、`compare_v1_v2.py`、`fusion_live.py`、`fusion_replay.py`、`fusion_scenarios.py`、`auto_drive.py`、`follow_link.py`、`follow_window.py`、`frame_sampler.py`、`link_test.py`、`test_auto_drive.py`、`test_follow_link.py`。`origin/main` 没有 `adaptive_fusion_v2.py`，因此以 vendor 副本引入，未修改一行。

`vendor/adaptive_fusion_v2.py`：SHA-256 `910D59324BB1F1C0DBFBAAE92606C57CF78BEE37BE62C593BDFC566F6DA7E9C7`，14069 字节。只复用 `Policy` 与 `Path`；`PATROL_V2_PATH` 可覆盖路径。原 `Scheduler.feedback` 在超过 RTO 时直接判失败，会把"迟到但已落库"误判为丢失，所以本项目只借 `Path` 的 EWMA/迟滞/恢复等待，不借它的 Scheduler。

## 2. 目录

```text
deploy/patrol-alert/
├── patrol_alert/
│   ├── config.py      参数集中配置，标注单位与来源
│   ├── clock.py       可注入时钟：单调计时 + 墙钟年龄
│   ├── event.py       事件模型、跨重启事件 ID、版本台账
│   ├── wire.py        紧凑线格式：摘要/详情/媒体/ACK
│   ├── v2_adapter.py  v2 Policy/Path 的最小适配层
│   ├── links.py       三链路观测：按期/迟到/丢失/未知
│   ├── lora.py        LoRa 空口预算、限频、遥控预留
│   ├── store.py       持久队列、媒体任务、重启恢复
│   ├── planner.py     发送计划与原因、媒体逐级降级
│   ├── sender.py      车辆侧发送端
│   ├── receiver.py    地面站：先落盘再 ACK
│   ├── simulate.py    本机故障注入网络
│   ├── loopback.py    回环世界
│   └── testing.py     测试/演示工具
├── tests/             58 项单元与端到端测试
├── samples/           小型合成样例
├── vendor/            v2 原样副本与来源说明
├── demo.py            任务书要求的完整序列演示
├── benchmark.py       固定种子三策略对比
└── README.md
```

纯标准库，Python 3.13.16 验证；可在飞腾 Linux 的 Python 3.10+ 运行（未在飞腾实机执行，见"未验证"）。

## 3. 关键设计

- **疑似即报**：`submit()` 先落事件日志和队列，再异步发送；不等待复核、不等待所有传感器、不等待车停。
- **摘要多路冗余**：每条可用链路各发一份 60 B 摘要；LoRa 只发摘要，且要过空口预算。单路可用立即发，不等其他路。
- **ACK 语义**：地面站先 `fsync` 落盘再回 ACK；ACK 精确到 `(设备, 事件, 版本, 链路)`，旧 ACK 不能确认新版，任一路确认只停止该版本重试，不推断其他路。
- **链路状态**：复用 v2 `Path` 的 EWMA 按期率、丢失率、平滑 RTT、UP/DOWN/WTR 迟滞；额外区分 `late`（超过 2 s 时限但 5 s 内确认）、`lost`、`unknown`（反馈通路本身可疑）。反馈陈旧时三路保守发送。
- **媒体降级**：视频 → 图片 → 摘要；只选一条宽带链路；无吞吐样本先发图片探针；回升要过 10 s 迟滞；告警未确认时媒体让路。
- **LoRa 预算**：9600 8N1、10 bit/字节、60 B 摘要 UART 62.5 ms，加 35 B ACK 共 95 B，再加 120 ms 固定开销，单帧约 **219 ms**；限频 1 帧/s，预留 50% 给遥控，单帧上限 96 B。`fixed_overhead_s`、`reserve_ratio`、`ack_bytes` 标为模拟/工程值，不声称实测。
- **队列**：逐行 JSON + fsync；TTL、条数/字节上限、指数退避（封顶 2 s，避免恢复后白等一个长退避）；重启用墙钟估停机时长，再把剩余 TTL 换到新单调时钟。
- **恢复**：链路从 down 回来（或重启时队列有未确认项）先发最新版本，再补历史版本，最后补媒体；补传包带 `backfill` 标记；已解除事件拒绝复活。

## 4. 运行

```bash
cd deploy/patrol-alert
python -m unittest discover -s tests -v     # 58 项
python demo.py                              # 完整故障序列
python benchmark.py --seeds 5               # 三策略对比
python benchmark.py --seeds 5 --json D:\tmp\bench.json
```

Windows 下运行时目录默认 `D:\融合通信项目\07-开发\_runtime\...`，每次 demo 建独立 `run-<时间>` 子目录，避免上次队列污染。Linux 下默认 `~/.local/state/patrol-alert`，可用 `PATROL_RUNTIME` 或 `--root` 覆盖。

## 5. 测试结果

`python -m unittest discover -s tests`：**58 passed**（冷启动、单/双/三路、单向 ACK 故障、反馈陈旧、瞬时抖动、低 RTT 低吞吐、ACK 丢失/迟到/重复/乱序、并发事件、重启、磁盘失败、无定位、LoRa 不带媒体、重复展示、旧版本不回滚、已解除不复活等）。

补充回归：重启后首次确认延迟不会被算成"重启时刻"（`acked_wall` 保留墙钟）。

## 6. 演示（`python demo.py`）

序列：正常巡查 → 疑似（带媒体）→ 网桥断 → 4G 拥塞 → 仅 LoRa → LoRa 上行丢包 → 三路全断期间升级 → 进程重启 → 网桥恢复先同步再补传 → 解除。

本次运行摘要（seed 20261214，模拟）：

| 版本 | 状态 | 首次确认延迟 | 确认链路 |
| --- | --- | --- | --- |
| v1 | suspected | 0.100 s | 4g / lora / wifi |
| v2 | review | 0.200 s | 4g / lora |
| v3 | review | 1.200 s | lora |
| v4 | review | 1.200 s | lora |
| v5 | review | 12.300 s | wifi（含 6 s 全断 + 重启，不是稳态延迟） |
| v6 | escalate | 9.150 s | wifi（全断期间提交） |
| v7 | cleared | 0.100 s | wifi |

地面站：落库 6 个版本、重复 6、旧版 1、复活拒绝 0、媒体 30 块 / 30720 B；补传版本 `[5]`；最终状态 `cleared`。LoRa 统计在重启后重新计数（2 帧），不能当作全程占用。

## 7. 基准（模拟，5 个固定种子）

相同故障轨迹、相同事件时刻；每个场景 5 seeds × 版本数。固定优先级用仿真链路通断选路（对它偏乐观），v2 只用 `Path` 选一条最好链路。

**表 1 混合故障（网桥断→4G 拥塞→仅 LoRa→全断→恢复）**

| 策略 | 样本 | 按期率 | P50 | P95 | P99 | 未确认 | 切换/次 | 冗余 KB | LoRa 占用 | 恢复清空 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 固定优先级 | 30 | 63.3% | 0.24 | 6.28 | 6.28 | 0 | 3.00 | 7.4 | 0.34% | 16.13 s |
| 原 v2 短包 | 30 | 36.7% | 2.27 | 6.50 | 7.18 | 1 | 2.80 | 7.8 | 0.79% | 16.13 s |
| 新方案 | 30 | 76.7% | 1.20 | 4.20 | 4.75 | 0 | 2.80 | 26.7 | 2.58% | 16.15 s |

**表 2 全断单列（开局三路全断，20 s 后仅网桥恢复）**

| 策略 | 样本 | 按期率 | P50 | P95 | P99 | 未确认 | 切换/次 | 冗余 KB | LoRa 占用 | 恢复清空 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 固定优先级 | 15 | 33.3% | 0.08 | 12.08 | 12.08 | 5 | 0.00 | 3.7 | 0.00% | — |
| 原 v2 短包 | 15 | 33.3% | 0.08 | 12.08 | 12.08 | 5 | 0.00 | 3.7 | 0.88% | — |
| 新方案 | 15 | 33.3% | 11.10 | 19.30 | 19.30 | 0 | 0.00 | 2.0 | 4.82% | 16.10 s |

读法：

- 混合故障下新方案按期率 76.7%，比固定优先级高 13.4 个百分点，比 v2 短包高 40 个百分点；代价是冗余字节约 3.6 倍、LoRa 占用约 7.7 倍。
- 全断场景的"按期率"必然低，因为事件在断链期间提交；关键差异是 **未确认 0 vs 5**：新方案恢复后同步最新并补传历史，固定优先级/v2 只保最新版，旧版本永久丢失。
- 全断 P50/P95 比另两策略差，是"断链期间仍按退避重试 + LoRa 限频"的结果；混合场景三者恢复清空时间接近（约 16 s），全断场景固定优先级/v2 因仍有未确认版本而没有清空时间。
- 切换次数按"连续确认使用的链路"统计；新方案多路冗余，首次确认链路会跳变，数字不代表链路抖动质量。

**实测 / 回放 / 模拟分表**

| 数据源 | 内容 | 状态 |
| --- | --- | --- |
| 实测 | 2026-11-27 LoRa 20 B 帧 141–188 ms 中位、P95 230–246 ms | 只作为参数下界引用，本次未新增实测 |
| 回放 | `fusion_replay` 历史 JSONL | 未接入回放适配器，结果标未知 |
| 模拟 | 上述 45 个样本（2 场景 × 3 策略 × 5 seeds） | 已运行，见表 1/2 |

保留原实验口径：实验网桥实时、4G 结束后回传、全模式距离末列，缺测留空；本模块不把地到车短包统计当作车到地媒体吞吐。

## 8. 失败项、未验证项

- 未在飞腾 Linux 实机运行；只在 Windows + Python 3.13 验证，Linux 路径/串口未接。
- 未接真实 LoRa/4G/网桥，未实测空口占用；`fixed_overhead_s`、`reserve_ratio`、`ack_bytes`、媒体大小均为工程/模拟值。
- 媒体只做分块模拟，不编码真实视频；视频中途降级会把剩余分块标 failed，不保证完整视频。
- 基准里的固定优先级和 v2 是简化基线（固定优先级用了仿真通断信息，v2 不复用 Scheduler），不是原程序完整行为；数字用于方向对比，不是外场性能承诺。
- 回放未接入；实测/回放列只能标未知，没有编造反事实。
- 长稳、断网数小时、磁盘写满后的恢复未做长时间跑测；测试覆盖的是单次故障与重启。

## 9. 回退

- 本分支只新增 `deploy/patrol-alert/`，未修改现有 `deploy/three-link`、遥控、编码、推流、网关或底盘。
- 回退：`git checkout main` 后删除工作树，或 `git branch -D feature/patrol-alert-fusion-v1`；原分支 `backup/nx-leg-before-deploy-20261208` 未被触碰。
- 不合并、不强推；分支只推自己的远端同名分支。

## 10. 参数来源

`python -c "from patrol_alert.config import describe; ..."` 可打印完整参数表。核心值：告警确认时限 2.0 s、反馈陈旧 3.0 s、迟到窗口 5.0 s、重试退避 0.5/1/2/2/2 s、队列 TTL 600 s、解除 TTL 120 s、LoRa 9600 8N1、限频 1 帧/s、预留 50%、单帧上限 96 B、视频 48 KiB、图片 8 KiB、回升迟滞 10 s。