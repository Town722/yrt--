# YRT 三链路图传：已改清单 + 症状归因（供外部模型分析用）

生成时间：2026-12-04 20:25（CST）
症状：4G 低延迟预览「闪动、卡、画质差」

---

## 一、系统现状

### 链路拓扑

```
NX 相机 (ssh yrt-video, MJPEG 1280x720@30)
   ↓ appsrc
RK3588 mpph264enc (H.264, CBR, 1280x720@20fps, profile=baseline, header-mode=each-idr)
   ↓ 单条 chunked HTTPS POST（长连接，socket timeout 1.6s，SO_SNDBUF 96KB）
ECS 39.106.205.239: nginx → 127.0.0.1:8765 gateway.py → h264_gateway.py
   ↓ FRAMES = deque(maxlen=16)，观看端 GET /api/v1/video/h264/watch 连续流
地面站 YRT-ThreeLink-Station-v63.exe: video_view.py 用 PyAV 解码 → tkinter Canvas，30fps 重绘
```

### 关键参数

| 项 | 值 | 位置 |
|---|---|---|
| 码率阶梯 | 1800/1500/1200/1000/700 kbps | h264_capture.py `BITRATE_LADDER` |
| 初始档 | index=3（1000 kbps） | `INITIAL_INDEX` |
| 最低档 | 700 kbps（现已跑在下限） | 同上 |
| 分辨率/帧率 | 1280x720 @ 20fps | `NX_WIDTH/NX_HEIGHT/NX_FPS` |
| GOP | **5**（原 10） | `GOP_FRAMES` |
| 队列丢帧阈值 | TIOCOUTQ > 32 KB 丢帧 | `QUEUE_DROP_BYTES` |
| 帧龄上限 | 200 ms | `MAX_FRAME_AGE_NS` |
| 网关新鲜度窗口 | 280 ms | h264_gateway.py `> .28` |
| 网关缓冲 | deque(maxlen=16) = 0.8 s @20fps | `FRAMES` |
| 降档画质模式 | 960x540（reduced_bitrate） | `pipeline_description` |

---

## 二、今天已改的部分（全部已部署并验证服务 active）

### 1. LoRa 解锁脉冲（地面站，v63）

- 文件：`deploy/three-link/remote_control.py` LoRa 发送循环
- 改动：`gamepad.take(allow_unlock=..., hold=0.26)` → `hold=0.50`
- 原因：LoRa 路径原来没传 hold，解锁位只出现 1 帧（43ms），车端要求 ≥0.1s，永远不 arm
- 状态：已验证，解锁正常

### 2. 4G 控制/上报超时（车端 A）

- 文件：`/opt/yrt-mobile-gateway/vehicle_agent.py:82`
- 改动：`timeout=8` → `timeout=4`（report/poll）
- 注意：`upload()` 的 180s 是 30MB 日志上传，**没动**

### 3. 掉线快速恢复（车端 B）

- 文件：`/home/ztl/.local/lib/yrt-camera/vehicle_camera.py`
- 新增 `lte_address()` / `wait_for_lte()`：掉线后先等网口拿到地址再重连（最多 8s），不再每 0.25s 空转握手
- 新增日志：`4G 网口地址变化 A -> B`
- `reduced_bitrate_until`：30s → 15s，且只有「网口正常、地址未变」的超时才降画质

### 4. 车端 GOP（可能引入副作用，见第三节）

- 文件：`/home/ztl/.local/lib/yrt-camera/h264_capture.py`
- 改动：`gop = 10` → `GOP_FRAMES = 5`（20fps 下关键帧 0.5s → 0.25s）
- 回滚：`sudo cp -a .../h264_capture.py.bak-gop-1204 .../h264_capture.py && sudo systemctl restart yrt-camera`

### 5. 网关按序补发（ECS）

- 文件：`/opt/yrt-mobile-gateway/h264_gateway.py`，`watch()` 内循环
- 原逻辑：下一帧序号必须等于 `cursor+1`，否则跳到最新并等关键帧（20fps/GOP10 下每次停 0.5s）
- 新逻辑：按序一次补发最多 4 帧（`BURST_FRAMES=4`），只有帧超过 280ms 才跳关键帧
- 部署：已备份到 `/var/backups/yrt-h264-gateway-*.py`，`{"ok":true}` + 健康检查通过
- 回滚：`ls -t /var/backups/yrt-h264-gateway-*.py | head -1 | xargs -I{} install -m 644 {} /opt/yrt-mobile-gateway/h264_gateway.py && systemctl restart yrt-mobile-gateway`

---

## 三、实测数据

### 好时段（19:56:20–19:56:26，车端日志）

```
drop=0%   mbps=0.65~0.82   queue_avg=10~12KB   queue_max=27~30KB
```

### 用户录屏那一刻（20:00 前后，画面 2.5fps 一顿一顿）

车端 20:01:05–20:01:11：

```
drop=95%  mbps=0.20  queue_avg=46KB  queue_max=50KB
drop=68%  mbps=0.39  queue_avg=34KB  queue_max=57KB
drop=73%  mbps=0.36  queue_avg=31KB  queue_max=52KB
4G 图传：Remote end closed connection without response
```

**结论：那几十秒上行本身已经打满（700k 都推不出去），帧在车端就被丢了。**

### 录屏量化（5.6s，720x1280 手机拍屏，只取预览画面区域）

```
相邻帧差 中位 2.81，最大 91.9
显著变化 30 次 / 5.6s，集中在 14 簇
簇内间隔 67ms，簇间典型 0.5~0.8s，最大 0.80s
有效刷新 ≈ 2.5 fps（车端当时在推 20fps）
```

### 4G 链路基线

```
车端 10.132.158.231/28，网关 10.132.158.232，ECS 39.106.205.239
DNS 61/75/78ms；TCP 72/74/77ms；TLS1.3 108/124/137ms；MTU 1472 不分片 0% 丢包
18:21:04~12 iface=missing 8s → EC20 USB 重新枚举 → IP 从 10.132.217.248 变到 10.132.158.231
```

---

## 四、症状拆解与候选原因（排序，含证据强度）

### 症状 A：卡（画面一顿一顿、2.5fps）

1. **4G 上行带宽不足/抖动**（证据强）
   20:01 队列 46~57KB 顶格、drop 95%、mbps 0.2；好时段同码率 0% 丢。说明可用上行在 0.3~0.8 Mbps 之间波动，700k 的 CBR 塞不进去。
   待测：`AT+CSQ` / `AT+QENG="servingcell"` 取 RSRP、SINR；用 HTTP POST 实测上行吞吐。

2. **丢帧后备关键帧的空窗**（已缓解一半）
   队列超 32KB 就丢帧并要求关键帧，GOP=10 时每次空等 0.5s，GOP=5 后 0.25s。这是「簇间 0.5s」的直接来源之一。

3. **网关跳关键帧**（已改，但未现场复测）
   旧逻辑非连续帧就整段跳，已改为按序补发 4 帧。改完还没在真实链路上做对比测量。

4. **网关→PC 下行 burst**（未测）
   ECS 到 PC 走公网，TCP 会把补发的帧成串送到；PC 端一次解 3~4 帧再显示，观感仍是「蹦一下」。需要用 ECS 侧时间戳和 PC 侧到达时间对比。

### 症状 B：闪动（画面明暗/清晰度周期性变化）

1. **GOP=5 引入的「呼吸」**（我这次改的，负作用风险最高）
   CBR 700k 固定预算下，关键帧越大，I 帧后紧跟的 P 帧质量越差。GOP 从 0.5s 缩到 0.25s，等于把「一次清晰峰值 + 一段模糊」的周期缩短一倍，视觉上就是**更快、更明显的闪烁/呼吸**。
   建议实验：把 GOP 调回 10（或 8），看闪烁是否变缓；如果变缓，说明「闪」主要是码率不够导致的 I 帧周期性质量脉动，而不是传输问题。

2. **分辨率切换 960x540 ↔ 1280x720**
   `reduced_bitrate=True` 时 pipeline 改成 960x540。虽然改成只有「网口正常时的超时」才触发、只压 15s，但一次掉线/一次超时就会让画面尺寸跳一下，看起来是「闪」。

3. **编码器参数**
   `profile=baseline`、`bps-max=1.25×CBR`、`max-pending=1`；窄带下 CBR 强行填满缓冲区会带来周期性码率冲高再回落。

### 症状 C：画质差

1. **700 kbps / 720p20 / baseline** 本身就很低：约 0.05 bit/像素，块效应明显，这是设计下限，不是故障。
2. 若链路只能给到 300~500 kbps，编码器仍在按 700k 输出，多余的帧被丢弃 → 看到的是「低码率 + 抽搐」，双重恶化。
3. 降档模式 960x540 会再掉一档清晰度。

---

## 五、我引入的、需要重点验证的副作用

1. **GOP 10→5 可能让「闪」更明显**（CBR 预算固定的 I 帧脉动），且 I 帧比例上升会多吃带宽。
   验证：改回 GOP=10 跑 1 分钟对比录屏的「簇间隔」与主观闪烁。
2. **网关按序补发最多 4 帧**会增加瞬时突发量（约 20KB/次），在窄带下可能加剧队列堆积。
   验证：`BURST_FRAMES` 临时改 2 对比 drop 与 queue。

---

## 六、建议的下一步实验（按性价比）

1. **采 4G 射频数据**（5 分钟，决定后面所有判断）
   `AT+CSQ`、`AT+QENG="servingcell"` 取 RSRP/SINR，同时跑一次上行测速。
2. **A/B 测 GOP**：5 → 10 → 5，各录 10 秒屏幕，比较簇间隔与闪烁。
3. **A/B 测 BURST_FRAMES**：4 → 2。
4. **加固定码率模式**：`YRT_VIDEO_FIXED_BPS=500000` 试 500k，看 drop 是否归零、画质换流畅是否可接受。
5. **查 PC 端渲染**：video_view.py 是否每帧重建 Canvas image（无双缓冲会导致闪烁），以及解码线程是否丢帧。

---

## 七、尚未验证的事实（不要当结论用）

- 车端 GOP=5 是否真的生效：部署后车端没有推流，日志里没出现 `gop i [5]`。
- 网关改动在真实链路上的效果：只做了模拟器验证（80 帧顺序、0.9s 断流、10 帧突发，全部 0 断点），未做现场对比。
- 4G 射频质量：AT 口读取被 sudo 密码交互打断，未取到 CSQ/RSRP。
- PC 端解码/渲染帧率：没有埋点。
