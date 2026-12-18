# V2.5 路面难度分级（2026-12-18）

## 用户确认的优先级

1. 第一阶段：先完成参考图 `tier1_asphalt_mountain_road.jpg` 对应的铺装沥青山路全量验证。
2. 第二阶段：`tier2_red_dirt_late_challenge.jpg` 对应的红土/碎石/泥路作为后期高难度材质挑战，不再阻塞当前转弯、岔路和完整路线功能修复。

## 本轮实现

- 新增 Poly Haven CC0 `asphalt_02` 1K PBR 贴图：diffuse、normal OpenGL、roughness、AO。
- `PatrolMaterials` 新增构建期路面选择：
  - 默认 / `PATROL_ROAD_SURFACE=asphalt`：沥青道路；
  - `PATROL_ROAD_SURFACE=mud`（或 `dirt` / `gravel`）：保留 `stony_dirt_path` 碎石泥路；
  - `PATROL_REAL_PBR=0`：仍恢复旧程序化材质，用于规划代码消融。
- 未修改道路中心线、宽度、岔路几何、测试阈值、置信度阈值或安全停车逻辑。
- 未向规划器提供路面真值、分割标签或额外简化画面。

## 参考图 SHA256

- `tier1_asphalt_mountain_road.jpg`：`febcd3103cee608e502d49605a9062ec2f382727906130a73f2c187893a4fcb6`
- `tier2_red_dirt_late_challenge.jpg`：`06d4f66f222fdd54c61786e3f518798479473d19c298622d806ea9e9ad9c441e`

## 待验证

- 构建默认沥青 Player，检查实际渲染相机帧与 `material_scenario.json`。
- 在沥青档复跑 J3/J2 指定用例及后续完整回归。
- 红土/落叶泥路失败证据保留在 `../real_pbr_20261218/`，不得标记为通过；后续作为材质泛化专项处理。
