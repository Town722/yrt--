"""Build the review from measured outputs, keeping the V1 report in the parent commit."""
from pathlib import Path as P
import csv,json,hashlib,subprocess
import matplotlib.pyplot as plt
import cv2
import numpy as np

def rows(name):
    with open(name,encoding='utf8') as f:
        return list(csv.DictReader(f))

def get(name):
    return json.loads(P(name).read_text())

def save(name,lines):
    P(name).write_text('\n'.join(lines)+'\n',encoding='utf8')

def table(header,items):
    return ['','| '+' | '.join(header)+' |','|'+'---|'*len(header),*['| '+' | '.join(map(str,r))+' |' for r in items],'']

def pct(v):
    return f'{float(v):.2%}'

def metric_table(data):
    return table(['组','阈值','TP/FP/FN','P','R','AP50','AP50:95','小框命中','小框召回'],[[r.get('model',r.get('stage')),round(float(r['threshold']),6),'/'.join(r[k] for k in ('tp','fp','fn')),*[pct(r[k]) for k in ('precision','recall','ap50','ap5095')],round(float(r['small_recall'])*int(r['small'])),pct(r['small_recall'])] for r in data])

def model_card():
    stage=get('logs/selection.json')['stage']
    lines=['# RGB 烟雾检测 V1.1 · 模型卡','',f'启动脚本默认 candidate FP32（{stage}），移动分区扫描默认 off，阈值 0.25。baseline 为 V1 直接学生回退。仅限白天 RGB 离线人工复核。漏检、重复建轨和跨场景误报仍可能发生，不能判断距离、烟浓度或火灾。无实车、无通信、无导航。','',
    'D-Fire 21,527 张，隔离纯火 1,119、越界 340、跨集冲突 6,693。训练/验证/测试 7,589/1,750/4,036。原冻结清单 SHA256 c28edaa5ce6c0ca1e9828a8cd7ef3cce146f7ee7b5a2033bb27b60203de61411。原测试集优先，按 SHA、分组、感知哈希连通分量隔离；事件相机元数据不完整，不能排除同景泄漏。V2 与指定视频未取得。','',
    '种子 20261217，YOLO26n，AdamW，CUDA BF16 训练，V1 相同初始化，320，batch 24，初始学习率 0.0006，预算 30，验证 AP50 连续 4 轮不升即停。第 22 轮早停，最佳第 18 轮。control 起五组从该点独立再训两轮，学习率 0.00012。multi 在 288/320/352/384 间缩放已有 320 批次；context 增加原图上下文裁剪；groups 再按 270 个小框组件抽样替换约 1/8；hard 再替换约 5% 为训练空标难例。每组按 AP50 取轮次，再按验证 175 FP 下 R + 0.5×小框召回选学生。实验不证明单次增益有统计显著性。','',
    'ONNX opset 17，CPU，NCHW RGB float32 /255，等比居中补 114，Top100 xyxy score class，跨分区 IoU>.45 去重；不强制 500 KB。依赖体积另见 logs/dependencies.csv（V1 相同版本），模型文件字节如下。']
    lines+=table(['模型','320 字节','640 字节'],[[k,*[P(f'models/{k}-{n}.onnx').stat().st_size for n in (320,640)]] for k in ['baseline','candidate','q48','q192','mixed'] if P(f'models/{k}-640.onnx').exists()])
    lines+=['量化按原训练集背景、小框、其他正例交替取 48/192 张；mixed 在 192 张上回退首个及末六个卷积，索引和图信息见 logs。ARM64 未测，量化图仅作对照。许可和署名见 LICENSES.md。']
    save('MODEL_CARD.md',lines)

def report():
    val=rows('logs/final-val.csv');test=rows('logs/final-test.csv')
    fixed={r['model']:r for r in test if r['policy']=='fixed'}
    assert all(int(r['images'])==4036 and int(r['small'])==493 and int(r['gt'])==2253 for r in test)
    c=fixed['candidate'];base=fixed['baseline'];qt=get('logs/quant-choice.json')['model'];q=fixed[qt]
    gate=get('logs/teacher-gate.json')
    p0=subprocess.check_output(['git','rev-parse','06a2e80'],text=True).strip()
    review=['# V1.1 复审 · 2026-12-18','',f'V1 失败复现：0.26、0.90 两组 10 Hz 每 9 帧命中一次，均在 18/27/54 帧疑似、复核、升级。修复提交 `{p0}`。`logs/v1-failure.txt`、`logs/P0.stdout`、`logs/tests.stdout` 记录修复前后结果。最短运行：解压 smoke-runtime-v11.zip，标准 CPython 3.12 下执行 `.\\run.ps1`。','',
    f'1. 320 全图固定 .25：V1 {base["hits"]}/493，候选 {c["hits"]}/493（{pct(c["small_recall"])}），P={pct(c["precision"])}，R={pct(c["recall"])}。',
    f'2. 静态 640 命中 {fixed["640"]["hits"]}，全覆盖分区命中 {fixed["tiles"]["hits"]}；对应 FP 为 {fixed["640"]["fp"]} 和 {fixed["tiles"]["fp"]}。不能视为行驶检出率。',
    '3. 仅改时序，原 5 个 FIRESENSE 正片命中 5，重复 1，负片 248.2 秒疑似由 1 降到 0。修复后样片仍可能对同一股烟分轨。','',
    f'建议离线复审使用 candidate FP32（{get("logs/selection.json")["stage"]}），保留 baseline。未验证独立值守。']
    goals=[('小框至少 50',int(c['hits'])>=50),('总体 R≥49.71%',float(c['recall'])>=.4971),('P≥73%',float(c['precision'])>=.73),('静态分区小框≥15%',float(fixed['tiles']['small_recall'])>=.15),('量化两项下降均≤2pp',all(float(c[k])-float(q[k])<=.02 for k in ('recall','small_recall')))]
    review+=table(['目标','实测判定'],[[k,'通过' if v else '红项'] for k,v in goals])
    review+=['红项：60 分钟人工确认清晰无烟与其中 30 分钟移动均未验收；11 段正片不能证明至少 10 个相互独立的野外真烟事件。原负片和留出负片约 284 秒，距 60 分钟仍差约 55.3 分钟，移动补充片未经逐帧人工确认，不计入。无法证明每小时≤3 次。原车远处初烟、尾气、水汽和更多恶劣条件仍缺。V2、指定 OneDrive 视频、飞腾派 V3、并发抖动、RTT 均未完成。','', '完整数据、错误升级、延迟和性能见 TEST_REPORT.md。部署前应扩大人工标注并进行实板复核。']
    doc=['# V1.1 测试报告','', '本机 Windows 11、Core Ultra 7 255HX、RTX 5060 Laptop、Python 3.12、ORT CPU 1.26.0。原始数据见同名 logs 和 runs。V1 作者数据留在父提交。本版静态指标为重新推理，IoU≥.5 分数降序一对一；AP 用 .001 底分、101 点、IoU .50:.05:.95。小框按原图面积≤1%。纯 640、四块+320 是独立静态实验。','', '## 固定阈值 · 测试']
    doc+=metric_table(fixed.values())+['## 验证 FP≤175 锁阈值 · 测试']+metric_table([r for r in test if r['policy']=='budget'])
    doc+=['验证集 175 FP 沿用 V1 预算，V1 .25 实测 229 FP。各模型验证后锁定阈值及哈希，测试 FP 不要求相等。','', '## 验证集 · 导出图']+metric_table(val)
    doc+=['## 训练消融 · 验证集 PyTorch','', '先固定后同预算。B 第 18 轮验证 AP50 74.72%，V1 5 轮为 71.86%，支持延长训练，但学习率日程同时变化。训练内 .005 筛选、此处 .001。增强逐组累加，相邻差值含抽样波动。']+metric_table(rows('logs/arms.csv')+rows('logs/teacher11.csv'))
    doc+=['教师 YOLO26s 预算 10，batch 12，早停 3。双召回门槛：'+('有优势，蒸馏对照尚待完成。' if gate['advantage'] else '未同时超过入选学生，不做蒸馏。'),f'量化验证集选 {qt}，相比候选固定阈值总体与小框召回下降分别为 {(float(c["recall"])-float(q["recall"]))*100:.2f}、{(float(c["small_recall"])-float(q["small_recall"]))*100:.2f} 个百分点。未做 QAT。','', '## 事件与回放','', '5 Hz 上限，moving，一片一个可见时间窗，窗内首个 suspected 匹配，按同一 ID 查首次升级，额外疑似计重复。无逐目标空间真值，不能排除错误位置抢先匹配。原片时间窗从 0 到末次采样；留出见 configs/blind.csv，尾部超窗忽略。pos05 已叠框，pos07 与 06 同院落，排除。22 片 822 帧 pHash 对训练最近距离 8。留出未参与选型，但有同库及人工抽看限制。']
    agg=[];detail=[]
    for tag,path in [('V1模型+新时序','logs/v1-model-new-tracker.csv')]+[(k,f'runs/events-candidate-{k}-video_events/metrics.csv') for k in ('off','low','high')]+[('留出off','runs/events-candidate-off-blind/metrics.csv')]:
        rr=rows(path); total=lambda k:sum(int(r[k]) for r in rr)
        h=sum(float(r['end'])-float(r['start']) for r in rr if r['positive']=='0')/3600
        agg.append([tag,total('positive')-total('missed'),total('missed'),total('duplicate'),total('fp'),total('false_escalation'),round(h,5),round(total('fp')/h,2),'/'.join(str(total(k)) for k in ('suspected','review','escalate','cleared')),total('sweeps')])
        for r in rr:
            if int(r['positive']):detail.append([tag,r['file'],*[round(float(r[k]),3) if r[k] else '未触发' for k in ('first_delay','escalation_delay')],r['duplicate']])
    doc+=table(['组','发现','漏','重复','负片疑似','错误升级','负片小时','次/h','疑/复/升/解','全扫轮数'],agg)+table(['组','片段','疑似秒','升级秒','重复'],detail)
    review+=table(['组','发现','漏','重复','负片疑似','错误升级','负片小时','次/h','疑/复/升/解','全扫轮数'],agg)
    review+=['','红项：原负片 248.2 秒中候选 off 有 1 次误报，折算 14.50 次/小时，超过 3 次目标。停稳样片同一烟源产生 3 个 ID，分区扫描增加误报和重复，默认关闭。未对留出片调参。','', '运行包已从独立中文空格路径验证，移动/停稳为 candidate，未知模式为 V1 回退，每种 407 帧，31 项测试通过。首次离线安装找不到 numpy 缓存，改用已缓存索引后通过。参见 logs/check-runtime.stdout、logs/package-check.stderr。']
    doc+=['407 帧重编码样片，原作者接收端为 3/5/10 条变更，本机 V1 为 3/5/11。截图可见同股白烟分裂、树冠偏框、手持物误框。下列为状态计数，非独立火情。', '', '候选停稳 ID 在 39、264、376 帧出现，216、403 帧有解除，说明仍存在关联丢失与分裂。原负片 testneg07 第 420 帧蓝天下树枝误报，留出 testpos03 第 75 帧过曝且下缘有薄烟，未检出；详见 logs/fp-review.jpg、logs/fn-review.jpg 及 runs/miss。分区扫描的额外假阳性和重复使其不适合默认开启。']
    from collections import Counter
    demo=[]
    for path in sorted(P('runs').glob('*/events.jsonl')):
        if path.parent.name.startswith(('pressure','road')):continue
        ev=[json.loads(s) for s in path.read_text().splitlines()];counts=Counter(e['state'] for e in ev)
        demo.append([path.parent.name,len(ev),*[counts[k] for k in ('suspected','review','escalate','cleared')]])
    doc+=table(['组','变更','新疑似','复核','升级','解除'],demo)
    doc+=['道路片按原 PTS 从 0 至末采样，片头、遮挡、曝光和可能含烟区未逐帧标注，均为待复核。仅列视觉事件，不能当作无烟小时。']
    for path in P('runs').glob('road-*/summary.json'):
        doc.append(f'- {path.parent.name}: `{get(path)}`')
    doc+=['','## CPU 实测','', 'batch 1，预热 15 后 200 帧，1/2 线程独立进程。同机可能有教师训练并发，存在负载干扰。infer 为网络调用合计；total 为 BGR 到框或含扫描与跟踪的 process，均不含视频编解码、落盘。内存含解释器和缓存帧。同步零丢帧不证明实时。']
    bench=[]
    for p in sorted(P('logs').glob('benchmark-*.csv')):
        for r in rows(p):
            bench.append([r['model'],r['mode'],r['scan'],r['size'],r['threads'],r['calls'],*['/'.join(f'{float(r[k+"_p"+q]):.2f}' for q in ('50','95','99')) for k in ('infer','total')],round(float(r['fps']),2),round(float(r['peak_rss_bytes'])/1e6,1)])
    doc+=table(['图','模式','扫描','边长','线程','调用','infer P50/95/99 ms','total P50/95/99 ms','fps','峰值 MB'],bench)
    for path in sorted(P('runs').glob('pressure-*/summary.json')):
        a=get(path);doc.append(f'- 12 倍 PTS 压力、队列 2，{path.parent.name} 处理 {a["processed"]}、丢 {a["dropped"]}（{pct(a["drop_rate"])}）。')
    doc+=['','## 工程与数据核查','', 'P0 27 项初测，新增分区模拟漏填 roi 后两例失败，补齐后快测 25 项通过，完整结果见 logs/tests.stdout。真实 AlertEvent 源 b2337bb1c37320280c0b87520b35ae7707810376，构造、完整 JSON 往返、去重。合成覆盖断流、遮挡、清晰空帧、两源、强弱、抖动、重复倒退时间戳、5/10/25 FPS 与不等间隔。中文、空格、英文，视频及 no-video。Anaconda 故障机及 Linux 未实测。', '', '抽看训练小框、空图及过宽标注：WEB06214 远处地平线小框、WEB02315 雨天车窗、WEB04209 横贯画面大框；疑似缺标 AoF07316 沿用 V1 隔离复审记录，不修改测试。原始宽高中位数 51×45，320 后 14×12.5，640 后 28×25（测试小框）。纯火/越界隔离记录见 quarantine.csv。道路两次断传后哈希核验成功。Google Drive、OneDrive、GitHub 失败记录分别见 wildlife.stderr、onedrive.log、refetch.log。','',*review[6:]]
    save('TEST_REPORT.md',doc);save('V1.1_REVIEW.md',review)
    save('HANDOFF.md',['# 复审交接 V1.1','',f'工作树 `D:\\AAArobot\\smoke11`，分支 `feature/patrol-smoke-v1-1`。P0 `{p0}`；交付 SHA 见 release/COMMIT.txt。V1 7fd98a584f503930daa646e99906fbe89f303fe3 曾成功推送并核对。此次旧地址及迁移后的 YuYunchang22/yrt-- 均连接失败，未能复核远端更新。V1.1 本地提交，未推送。V1 仍在 patrol-smoke-work。','', '按 V1.1_REVIEW.md、TEST_REPORT.md、MODEL_CARD.md 顺序复审。三个 ZIP 分目录解压，Get-FileHash 或 sha256sum 核对 SHA256SUMS。源码增量在 release/incremental.patch。运行包解压后执行 .\\run.ps1，完整步骤、续跑命令和补数见 README。只读 V1 原始包。','', '证据包 logs/commands.csv、runs/*/curve.csv、logs/curves.png、logs/checkpoints11.csv、logs/*-lock.json、runs/demo-moving、runs/review-clip、runs/events-*、runs/road-*。D-Fire 受限截图按 release/LOCAL_MEDIA.txt 在本机复核。未包含训练检查点、原始数据或通信配置。原训练目录保留 best/last.pt，可用原命令加 --resume。','',*review])
    fig,axes=plt.subplots(1,3,figsize=(13,4))
    for stage in ['direct30','teacher11']:
        data=rows(f'runs/{stage}/curve.csv')
        for ax,k in zip(axes,['det','ap50','small_recall']):
            ax.plot([int(r['epoch']) for r in data],[float(r[k]) for r in data],label=stage,marker='.')
            ax.set(title=k,xlabel='epoch');ax.grid(alpha=.2);ax.legend()
    fig.tight_layout();fig.savefig('logs/curves.png',dpi=150)
    print('\n'.join(review))

if __name__=='__main__':
    import sys
    if 'card' in sys.argv:model_card()
    if 'report' in sys.argv:report()
