# V2.5 前天线位置与几何检查

日期：2026-12-18  
基线提交：`c779a56`  
档位：`FIELD_AKM_12_8KG`（12.8 kg 实车档）

## 1. 修改范围

- 仅修改 V2.5 实车外观网格生成 `PatrolVehicleFactory.BuildFieldBodyMeshV25`：将两根天线由车尾/后甲板移至前甲板、相机横条后方。
- 新增可复跑的 Editor 几何取证工具 `PatrolVehicleGeometryCheck`，不改变运行时控制、视觉算法、测试阈值、车辆参数档或旧档模型。
- 旧 `BuildBodyLOD*`、旧 `BuildFieldBodyMesh`、`VehicleProfiles`、`VehiclePhysicsController`、`TestHarness` 均未修改。

尺寸书只明确天线顶端高度与“按照片画面左右标注”，未给出天线 x/z 安装坐标。本次 x/z 为结合 `天线竖立侧视_左570右500mm.jpg`、367–373 照片中相机、白罩、前甲板和轮距透视关系得到的外观估计值：

| 天线 | 驾驶方向坐标 | 安装 x | 安装 z（后轴原点） | 杆顶离地 |
|---|---|---:|---:|---:|
| 左天线（`+Z` 朝前时 `-X`） | 前甲板、相机条左后侧 | -0.104 m | 0.274 m | **0.570 m** |
| 右天线（`+X` 为右） | 前甲板、相机条右后侧 | +0.104 m | 0.298 m | **0.500 m** |

两根天线均按竖立状态建模，杆顶不再额外加帽超过目标高度；底座、弹簧/线圈段和馈线按 2026-12-17 照片重做。左右纵向约 24 mm 的错位来自侧视照片中两个磁吸底座的前后错位。

## 2. 朝向与高度自动量测

`geometry_check.json` 由 Unity Editor 实例化 prefab、调用实车档 `ApplyProfile(3)` 后生成：

- 坐标约定：后轴地面中心为原点，`+X` 为车辆右侧，`+Y` 向上，`+Z` 为车头。
- 渲染网格总 bounds 最高点：`y=569.9999 mm`，对应左天线 570 mm。
- 前相机光心：`(0, 0.240, 0.3537) m`，俯角 0°，未改动。
- 轴距 `0.3187 m`、轮距 `0.3212 m`。
- 前视图中较高天线位于画面右侧；这是因为观察者站在车头前方，画面右侧对应车辆自身左侧（`-X`），与“左 570、右 500”一致。
- 天线位于相机光心后方约 56–80 mm，且高于水平前视光轴；前向相机不会看到杆体位于前方道路投影区域内。该判断为几何位置判断，未修改相机画面或视觉算法。

## 3. 碰撞包络

实车档运行时 BoxCollider 仍为：

- size：`0.3645 × 0.18938 × 0.4447 m`
- center：`(0, 0.17469, 0.15935) m`
- world bounds：x `[-182.25, 182.25] mm`，y `[80.0, 269.38] mm`，z `[-63.0, 381.7] mm`

天线只是车身网格中的视觉件，**没有独立 Collider**，也没有把车身碰撞盒扩大到 500/570 mm 杆顶。碰撞盒保持原有底盘/设备包络；天线属于易弯折细长附件，不按刚性障碍碰撞体处理。

Editor 静态未播放物理时，轮胎花纹视觉网格相对地面存在数毫米级穿插量测；这是轮胎花纹外观半径与静态挂架位置的视觉误差，不是本次天线移动引入，也未改动 WheelCollider、悬挂或物理参数。

## 4. 截图

- `front_plusZ.png`：车头正视图（`+Z` 方向），可确认前相机条、前天线和左高/右低。
- `rear_minusZ.png`：车尾正视图（`-Z` 方向），车尾不再有天线底座。
- `right_plusX.png`：车辆右侧视图，车头朝画面右侧，天线位于前部。
- `left_minusX.png`：车辆左侧视图，车头朝画面左侧，天线位于前部。
- `front_right_perspective.png`：前右透视总览。

复跑命令：

```powershell
$unity = 'D:\G\ProfessionalSoftware\Editor\Unity.exe'
& $unity -batchmode -projectPath (Get-Location) `
  -executeMethod PatrolV2.EditorTools.PatrolVehicleGeometryCheck.Capture `
  -quit -logFile Docs\Evidence\V25\antenna_front_geometry\geometry_unity.log `
  -out Docs\Evidence\V25\antenna_front_geometry
```

构建命令仍为 `.\build.ps1`（默认 `PATROL_VEHICLE_PROFILE=FIELD_AKM_12_8KG`）。
