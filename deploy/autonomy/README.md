# 自动跟随离线回放

第一阶段使用 AprilTag 36h11 验证目标身份和画面横向偏差。把编号 0 的标签贴在目标身上，用 Astra Pro 录一段彩色视频，包含目标从左到右移动、被挡住、移出画面和重新出现。标签随目标移动时，尽量保持平整并保留白边。

在装有 OpenCV（含 `cv2.aruco.ArucoDetector`）的电脑上执行：

```powershell
python deploy/autonomy/follow_replay.py "C:\path\astra-follow.mp4" --tag-id 0 --preview --csv follow.csv
```

CSV 的每行对应一帧。`offset_x_normalized` 约为 −1 到 1，分别对应画面左边和右边，0 是正中。`not_visible` 表示本帧没有指定标签，`ambiguous` 表示出现多个同编号标签。两种状态下，目标坐标和偏差均留空。距离列留给后续同步的 Astra 深度录像。预览可按 Esc 或 Q 退出。

## 人员跟随和衣服颜色

使用安装了 Ultralytics 和带 GUI 的 OpenCV 的电脑：

```powershell
python deploy/autonomy/person_replay.py "C:\path\astra-follow.mp4" --weights "C:\path\yolo26n.pt"
```

在实时画面上单击一个人框锁定目标。按 R 清除锁定，按 Q 退出。绿色框显示当前锁定的人，`Offset` 为目标中心的横向偏差，负值偏左，正值偏右，0 为居中。颜色不符、多个候选颜色相近或目标丢失时，画面显示状态并隐藏偏差值。衣服颜色取自人框内的上半身，颜色筛选可用 `--color-distance` 调整。

## 实车画面预览

在地面站选择 Wi-Fi 网桥并开始预览，再点「开始采集样本」。打开桌面的「人员识别」，选择这次采集新建的 `YRT-frames-*` 子目录。识别端读取最新的 JPEG 样本。采样停顿超过 1.5 秒时清除目标锁定，画面恢复后需要重新点选。这一步用于验证目标锁定和偏差，输出仅显示在预览窗口里。

## 显示锁定目标距离

有已经同步并对齐到彩色像素坐标的 RGB-D 样本时，可以开启距离显示。

```powershell
python deploy/autonomy/person_replay.py --samples "C:\path\rgbd-samples" --registered-depth --weights "C:\path\yolo26n.pt"
```

每个 `000001.jpg` 对应同目录的 `000001.depth.png`。深度图用单通道 16 位 PNG 保存，单位为毫米，0 表示无效。生产样本时先写完深度图，再原子发布对应 JPEG。两张图必须来自同一次采样，且深度图已投影到该 JPEG 的像素坐标。现有网桥 JPEG 采样不包含深度。

距离取选中目标躯干内部有效像素的中位数。检测到人物框重叠、深度像素不足或同区域深度分布太散时，界面隐藏距离。仍需实车验证遮挡，尤其是遮挡物未被人员模型检测到的情况。

## NX 深度初始化兼容

`astra_ep0_compat.c` 提供已在 NX 和 RK3588 实机验证的进程级适配。它只跳过 Astra Pro `2bc5:0403` 上会破坏后续版本回包的单字节字符串描述符请求。将它编译为共享库，仅对 OpenNI 采集进程设置 `LD_PRELOAD`。

```sh
gcc -shared -fPIC -O2 -Wall -Wextra -o astra_ep0_compat.so astra_ep0_compat.c -ldl
```

## 低速跟随（影子阶段）

只跟最近的一双腿，画面里其他人、背景腿一概不画不测。同一深度簇（相差 300 mm 内）的左右腿算同一个人，合并成一个目标；距离取该簇最近值，横向偏差取合并框中心的归一化值（−1 最左，+1 最右）。

控制律用杆量表示，满杆对应的车速必须在台架实测后才写死：

| 条件 | 前进杆量 | 转向杆量 |
| --- | --- | --- |
| 距离 > 2.2 m | 0.07–0.25，按误差线性给 | 偏差 > 0.06 时按 1.8 倍给，限 ±0.35 |
| 1.7–2.2 m | 0 | 同上，允许先摆好转向 |
| < 1.7 m | 0，不倒车 | 同上 |

安全门：ROI 内出现比目标腿更近的 1.2 m 内物体立即停；目标连续丢 2 帧停，恢复后要连续 2 帧一致才重新给命令；任何杆量变化率限 1.2/s。阿克曼底盘静止时不能原地转，转向角要等车动起来才改变航向，所以“停着拐”实际表现为先摆角、起步后再转。

采样间隔由 `--interval` 控制，跟随默认 0.12 s（约 8 Hz），预览仍是 0.25 s。当前版本只把杆量和状态画在预览画面顶部，**不写底盘**；接入前先在架空台架核对方向、杆量到车速的比例和停车距离。

```powershell
python deploy/autonomy/ground_nx_leg_preview.py --calibration "C:\path\astra-uvc-calibration.json" --interval 0.12
```

## 台架与场地标定（2026-12-09）

自动通道在 `nx_chassis_usb.py` 里新增一个本机 Unix 数据报套接字 `/run/yrt-nx-chassis/auto.sock`，只接受已 arm 的会话。规则：人手中位时自动命令才生效；任何非中位手柄输入立即解除自动并锁定 1 s；自动命令 0.3 s 过期；RK3588 的手柄链路一旦不新鲜，自动也不输出（保证随时有人能接管）。前进量在编码时被钳到 0，物理上不会倒车。

先部署带自动通道的底盘服务（会重启 `yrt-nx-chassis.service`，车要架空或断电轮）：

```powershell
python deploy/three-link/install-nx-chassis-migration.py
```

测速脉冲（每个段之间自动回中 `--pause` 秒，量完一段再量下一段）：

```powershell
python deploy/autonomy/ground_nx_leg_preview.py --calibration "C:\path\astra-uvc-calibration.json" --probe 0.10:3,0.15:3,0.20:3,0.25:3
```

测转弯（同一前进杆量下给固定转向，跑一圈以上）：

```powershell
python deploy/autonomy/ground_nx_leg_preview.py --calibration "C:\path\astra-uvc-calibration.json" --probe 0.15:8 --turn 0.30 --pause 3
```

记录表与算法：

| 前进杆量 | 时间 s | 行驶距离 m | 平均速度 m/s | 备注 |
| --- | --- | --- | --- | --- |
| 0.10 | 3 |  |  |  |
| 0.15 | 3 |  |  |  |
| 0.20 | 3 |  |  |  |
| 0.25 | 3 |  |  |  |

平均速度 \(v=d/t\)；转弯半径 \(R=D/2\)（量整圈直径），横摆角速度 \(\omega=v/R\)，等效前轮转角 \(\delta=\arctan(L/R)\)（\(L\) 为轴距，实测）。人正常步行 1.2–1.4 m/s，跟随限速先取 1.0 m/s，找到能到 1.0 m/s 的杆量后把 `follow_control.MAX_FORWARD` 改成它；转弯先取半径 1.5–2.0 m 对应的转向杆量，写入 `MAX_TURN`。

标定时人站在车旁、手握手柄，任何摇杆动作都会立刻夺回；车尾留出至少 3 m，随时可断电。

