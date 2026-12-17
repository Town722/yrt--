# 本机交接

2026-12-17，工作区 `D:\AAArobot\patrol-smoke-work\deploy\patrol-smoke`，分支 `feature/patrol-smoke-v1`，远端 `https://github.com/Town722/yrt--.git`。远端没有同名分支。首次远程大仓克隆未完成，改从本机已有仓库独立克隆、稀疏检出，相同的 origin/main 基线 `965467100e4a4abbe3928db81ff6734a619511e7`。最终提交见 `release/COMMIT.txt`。仅本地提交，未推送、合并或发布；无需切换原导航工作区。

1. 优先看 `runs/moving/demo.mp4` 和 `runs/stopped/demo.mp4`。在 Windows 模块或运行包根目录执行 `.\run.ps1`。切换研究模型可用 `.\run.ps1 -Mode stopped -Model distill-int8 -Output runs\review`。包内基线与蒸馏 320/640 同源导出，均无教师。
2. `release/smoke-source.zip` 是 Git 跟踪的模块文件；`smoke-runtime.zip` 是运行入口、学生图及授权样例；`smoke-evidence.zip` 是演示、协议记录、冻结清单、日志、证据、指标和曲线。解压时分目录，避免覆盖。用 `Get-FileHash .\smoke-*.zip -Algorithm SHA256` 或 Linux `sha256sum -c SHA256SUMS` 在完整 release 目录核对。不要将包或媒体提交到源码仓库。
3. `logs/checkpoints.csv` 逐个记录最佳、续训检查点、部署图的绝对路径、字节和 SHA256。保留 `runs/{baseline,teacher,distill,tiny}/{best,last}.pt`、`data/frozen.jsonl`、`data/cache320.npy`、`weights/pretrained`、`data/raw`。大文件不进 Git。确认接收端权限与许可后仅经受控本地介质交接必要检查点，连同源码、LICENSE 和校验值；教师只用于电脑，运行包已可免重训。不要加载来自陌生人的 pt 文件。
4. D-Fire 原图及衍生图不外发。`release/LOCAL_MEDIA.txt` 指向本机 `logs/train.jpg`、`logs/val.jpg`、`logs/cases/*.jpg`；重新运行准备与评估可生成。证据包内 `logs/pos.jpg`、`logs/neg.jpg` 为 FIRESENSE 抽样，`logs/drive-review.jpg` 为桥下误报，署名和许可见 LICENSES.md。
5. 训练已跑完设定的 5 轮，未宣称收敛。续训、从零复现、手动放置及原生 API 见 README。命令日志中的 tiny 首次失败修复后 `tiny-retry` 成功。包下载断点由 curl `.part` 管理。Google Drive V2 和 OneDrive 指定视频均超时，未获取，不要把替代视频当作原指定视频。原始数据合计与冻结结果见 MODEL_CARD 和 TEST_REPORT。

## 后续验收

优先补齐 AI For Mankind V2、同一火情/相机清单、原车真实山路和远烟连续片，尤其逆光、云雾、扬尘、尾气、水汽和遮挡。仅用已有授权素材或自然观测，不自行点火。人工复核空标、重复轨迹与桥墩误报，拓展小烟高分辨率训练；另留从未调参的新事件测试集。当前模型不可代替人工消防判断。

上板仅可在飞腾派 V3 Linux 管理域离线回放学生。先确认 ARM64 依赖和指令支持，运行 `sh arm64.sh`，按 `configs/board.csv` 填独占/与导航并发两组及实时域控制周期抖动、RTT 平均/P99、失效次数。此脚本不接触导航或控制硬件；这些系统指标需由实板外部监测补录。无板数据一律待验证。
