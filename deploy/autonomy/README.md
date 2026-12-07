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
