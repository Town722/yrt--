# 山林巡查车：白天 RGB 烟雾检测 V1.0

仅供离线研究与人工复核。模型漏掉大量小烟，不能独立值守或确认火灾。没有网络告警、车辆控制、传感器读取或导航依赖。默认使用真实训练的直接学生 FP32。只需要推理时，解压 `smoke-runtime.zip` 即可，无需教师、训练集、PyTorch 或 GPU。

## 快速回放

在模块或运行包根目录执行。Windows 已装 Python 3.12 时：

```powershell
.\run.ps1
.\run.ps1 -Video "D:\videos\day.mp4" -Mode stopped -Model distill-int8 -Output runs\review
```

本机已有环境，也可以直接运行：

```powershell
cd D:\AAArobot\patrol-smoke-work\deploy\patrol-smoke
.\.venv\Scripts\python.exe demo.py --input samples/demo.mp4 --mode moving --out runs/playback
```

Linux（Python 3.12，需 venv 和 OpenCV 系统依赖，ARM64 轮子可用性待上板检查）：

```bash
sh run.sh
sh run.sh samples/demo.mp4 stopped distill-int8 runs/review
sh arm64.sh samples/demo.mp4
```

脚本首次创建本地 `.venv` 并安装 `requirements-runtime.txt`。如 PowerShell 不允许执行脚本，使用 `py -3.12 -m venv .venv`、`.\.venv\Scripts\python.exe -m pip install -r requirements-runtime.txt` 和上面的直接命令。实际输入支持 jpg/png/bmp 与 PyAV 可解码的视频。每次用新的 `--out`，同名 JSONL 和 MP4 会重写。`demo.mp4` 是可播放叠框视频，`events.jsonl` 是协议记录，`detections.jsonl` 包括帧号、原图框、时间、运动状态、原因、模型摘要和各阶段耗时。`evidence/` 按事件与版本索引，`summary.json` 给出丢帧；未触发时事件文件为空。橙色框为强候选，浅色为滞回弱候选。

```bash
python demo.py --input samples/demo.mp4 --mode moving --out runs/moving
python demo.py --input samples/demo.mp4 --mode stopped --out runs/stopped
python demo.py --input samples/demo.mp4 --mode unknown --model distill --out runs/unknown
python demo.py --input samples/demo.mp4 --speed 12 --mode moving --no-video --out runs/async
python benchmark.py --device cpu
python benchmark.py --device cpu --model distill-int8
```

## 接口和移植

```python
from smoke import Detector
detector = Detector("baseline", threads=2, threshold=0.25, device="sim01")
# frame 是解码的 uint8 HWC BGR 原图，时间来自采集或视频 PTS。
row = detector.process(frame, 0, 1_000_000_000, "moving")
unavailable = detector.process(None, 1, 1_040_000_000, "unknown")
```

一条流使用一个实例。时间必须为严格递增正整数纳秒；帧号从 0 起。CLI 将首帧 PTS 归零，加 `--base`（默认 10⁹）；无 PTS 才退到原帧号/标称帧率。`--rate 5` 是采样上限，默认逐帧；`--speed 12` 启用按 PTS 限速的 12 倍速异步输入、队长 2、丢旧保新，采样跳帧不算压力丢帧。正常文件结束不解除事件。调用方检测断流时提交 None，遮挡设 `occluded=True`；只自动识别空、异常格式和近乎单色帧，局部遮挡靠上游。`thermal` 仅预留，不否决 RGB 结果。

1. 行驶和 unknown 只跑 320；stopped 仍跑粗检，每秒额外 640 全图，其余帧以候选/轨迹中心按最长边 3 倍、最小边长 192 的方窗裁剪原图，最多两块并限界。两个图来自同一权重。低分辨率源无法恢复不存在的细节。
2. ONNX opset 17，`images` 为 1×3×N×N，按长边等比缩放、宽高四舍五入、双线性、居中补 114，奇数余量归右/下；BGR 转 RGB，float32 除 255，连续 NCHW。INT8 图同为浮点接口。`detections` 为 1×100×6，每行 xyxy、score、class=0，坐标是输入像素。YOLO26 端到端 TopK，无内置 NMS。减左上 padding，按实际缩放宽高分别逆变换，裁到 ROI，再加原点，丢弃退化框。跨视图按分数贪心去重 IoU>0.45。
3. `smoke.py` 以归一化位置、重叠和运动容差关联。强阈值 .25，弱阈值 .1625 只延续轨迹，不新建或触发事件。至少 3 次命中且覆盖 0.6 秒进入 suspected，2/5 秒可推进 review/escalate；连续有效无匹配 3 秒 cleared，原位冷却 1 秒。超过 1 秒的观测间隔不累加持续证据。参数可经 Detector 的 enter、review、escalate、exit_s、gap、cooldown 覆盖。事件 ID 在单次回放内递增，随机起点，重跑不复用；不是跨进程持久化发号器。没有定位或传感器字段。`confidence_pct` 为视觉分数映射，不是浓度或校准概率。状态推进不等于确认火灾。

## 从源码复现

以下均从新解压的源码根目录执行。训练机为 Windows 11 x64、Python 3.12.8；先装 Git、Python 和 uv。训练环境与推理包环境分开新建，禁止覆盖本次实验。Windows PowerShell：

```powershell
uv venv --python 3.12 .venv
uv pip install --index https://download.pytorch.org/whl/cu130 --index-strategy unsafe-best-match -r requirements-lock.txt
uv pip check
.\.venv\Scripts\Activate.ps1
```

Linux x86_64 训练示例（未在 Linux 实测，CPU 机将 cu130 换成 cpu；Windows 锁文件不要直接套用至 ARM）：

```bash
python3.12 -m venv .venv
. .venv/bin/activate
python -m pip install torch==2.12.1 torchvision==0.27.1 --index-url https://download.pytorch.org/whl/cu130
python -m pip install -r requirements-runtime.txt ultralytics==8.4.80 onnx==1.23.2 pyyaml pytest gdown matplotlib
python -m pip check
```

已激活环境后，按下面顺序复现本次 D-Fire 单源版本。下载需要 curl。`--check` 会对缺失的 V2 返回 1，其他已校验文件可继续使用。不要把新的数据清单混入旧的检查点。

```bash
python scripts/fetch_data.py --only detector
python scripts/fetch_data.py --only student
python scripts/fetch_data.py --only teacher
python scripts/fetch_data.py --only video
python scripts/fetch_data.py --only drive
python scripts/fetch_data.py --check
python scripts/prepare_data.py --config configs/smoke.yaml
python scripts/inspect_videos.py
python scripts/video_overlap.py
python scripts/sample.py
python train.py --stage overfit --epochs 100 --batch 8
python train.py --stage baseline
python train.py --stage teacher --batch 12
python train.py --stage distill
python train.py --stage tiny
python export_models.py --int8
python evaluate.py --split val
python evaluate.py --split test
python scripts/resolution.py
python demo.py --input samples/demo.mp4 --mode moving --out runs/moving
python demo.py --input samples/demo.mp4 --mode stopped --out runs/stopped
python video_eval.py
python video_eval.py --model distill
python video_eval.py --model distill-int8
python demo.py --input data/raw/videos/i270.webm --mode moving --rate 5 --no-video --out runs/drive
python scripts/bench_all.py
python -m pytest -q
python scripts/audit.py
```

训练的五条命令也可用 `python scripts/pipeline.py` 顺序执行。所有阶段已完成；意外中断时在原命令末尾加 `--resume`，例如 `python train.py --stage teacher --batch 12 --resume`，从完整轮次的 `last.pt` 载入优化器、轮次、投影和最佳分数，配置和冻结哈希必须一致。`best.pt` 只含部署网络和元数据，不含教师/投影。手动重训需另开实验目录，不能覆盖原运行。`python scripts/pipeline.py mytest -m pytest -q` 这种包装会保留 stdout、stderr 和退出码。可选设置 `ALERT_SOURCE_REPO` 指向包含相应提交的可信仓库，未提供时只跳过真实协议类用例。`python scripts/pack.py` 需在已提交的 Git 模块内运行，生成 `release/`。

## 手动补数

- 文件入口、校验、失败原因见 `manifest.csv`。优先 D-Fire 官网 Training, validation and test sets，若仅清单需配套图像和标签。此版实际解析官方列出的 Kaggle 镜像 `data/raw/dfire/dfire.zip`，内为 `data.yaml` 和 `data/{train,val,test}/{images,labels}`，不用额外解压。原始 OneDrive 文件结构不同时先映射到该结构，并独立留存来源、清单和哈希，不能冒充镜像。不要重复下载。
- `python scripts/fetch_data.py --only wildfire` 获取 AI For Mankind V2。若网络超时或要求授权，在浏览器自行登录后下载 V2 文件夹，解压至 `data/raw/wildfire_v2/`，应有 2,192 对同名图片和 VOC XML。`--check` 后检查 `name=smoke`、尺寸、文件名及标签统计，补齐 `configs/groups.csv` 的事件/相机分组再新建实验。脚本按日期标识约 70/15/15，识别常见 HPWREN 相机名，重复组件合并；没有事件标识时必须人工复核。未实测 V2 完整导入。
- OneDrive 监控素材放 `data/raw/videos/dfire/`，授权后用自备视频模式。替代素材 FIRESENSE 放 `data/raw/videos/firesense.zip`，用 `--only video` 校验后解压。权重放 `weights/pretrained/yolo26n.pt` 和 `yolo26s.pt`。失败时先检查网络与 `.part`，不关闭 TLS 验证；分段备选 `python scripts/ranges.py student 5544453`、`python scripts/ranges.py teacher 20422725`，按发布方 SHA256 验收。
