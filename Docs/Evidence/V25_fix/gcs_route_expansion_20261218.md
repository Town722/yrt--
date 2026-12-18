# V2.5 地面站桥接、路线扩展与手动策略记录

日期：2026-12-18

## 本批变更

1. 天气快捷键：`T` 切换天气，`Y` 慢放；移除 `W` 切换天气，`W` 保留为油门。
2. 手动模式：保持纯手动优先。视觉规划不接管转向/油门，不启用自动 AEB；`Space` 为驾驶员刹车，车辆与树木/护栏等物理 Collider 仍保留碰撞响应。
3. 路线拓扑：
   - 保留 J1/J2/J3 原参数与测试编号，新增 J4 右岔、J5 左岔。
   - 为每个侧路增加前向汇入连接 `*_RETURN`，形成“主路 → 支路 → 前向汇入主路”的几何闭环，而不是只有尽头支路。
4. 地图地面站：
   - Unity 构建时从 `SceneRoute` 导出 `patrol_route_map_v25.json`，并复制到地图站 `web/v25_forest.json`。
   - 地图坐标采用恒等映射：`e=Unity X`、`n=Unity Z`。
   - 地图站新增“V2.5 沥青仿真路网”和“下发 V2.5 仿真”按钮。
   - 本地服务新增 `POST /patrol-v25/mission`，写入 `Build/patrol_mission.json` 与工程根 `patrol_mission.json`。
5. Unity 航点模式：
   - 新增 `GcsMissionDriver`，每 0.5 s 热加载 `patrol_mission.json`。
   - 自动模式且按 `G` 启用后，使用仿真车辆位姿把航点变换到车体坐标，并复用 Pure Pursuit 转向/速度控制。
   - 到达末点后停车；`R` 复位同时重置航点进度；HUD 显示“地面站航点跟踪”和当前航点进度。

## 验证结果

- `build.ps1`：`BuildPlayer result=Succeeded`，输出目录约 187,655,131 字节。
- 地图 JSON：18 个节点、23 条边；Python 规划器返回 `coverage=1.0`、46 个 traversal、45 个 maneuver、计划里程约 1321.6 m。
- `/patrol-v25/mission` 接口冒烟通过，成功写入两个 mission 路径。
- 主路前向 87 点 mission 启动 Player 后，日志出现：
  - `[GcsMission] loaded ...\Build\patrol_mission.json points=87`
- 启动时 Player 进程存活，视觉原生桥初始化成功。该验证只证明编译、地图导出、接口写文件和航点加载链路可运行，不证明连续自主跑通或算法回归通过。

## 关键文件哈希

- `Build/Patrol_Data/level0`：470588 字节，SHA256 `9616172F843B411FDCDF8A97BC368A25FCFA8B74548074C1A2B44B1FA719D323`
- `web/v25_forest.json`：17552 字节，SHA256 `9F8C0664334D9E2A10E0C6F8684D340C497F431B9FA2428192C6AC028A09196C`
- 冒烟 `Build/patrol_mission.json`：4916 字节，SHA256 `713A785D8CC784A85DC53179D0DBF7588BA5DE97CCF1319B4CCDF4B1C302A16D`

`Patrol.exe` 启动器时间戳可能不随数据构建更新，不能单独代表整包版本；应以 `level0`、`resources.assets`、`sharedassets0.assets` 和构建日志共同判断。

## 已知限制

- 地面站当前内置规划器是区域覆盖/中国邮递员遍历，可能生成反向遍历或路口折返；Unity 航点执行器当前优先支持正向折线，尚未实现自动倒车或多段三点掉头。
- 航点模式使用仿真位姿，属于全局航线跟踪联调，不能作为纯视觉局部规划、J2/J3 转弯时机或真实材质分割的通过证据。
- J4/J5 与汇入几何尚未执行连续 3 轮自动化回归；J2 支路回主路的视觉交接、转弯过早和原地掉头问题仍未关闭。
- 写实升级本批未新增标线、护栏、GI/反射探针或后处理，不能标记为最终写实版本。
- 地图服务仅监听本机；`PATROL_V25_MISSION_FILE` 可覆盖 mission 输出路径。
