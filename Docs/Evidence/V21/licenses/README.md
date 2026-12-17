# V2.1 资产许可与来源清单

## 结论

V2.1 **没有引入任何外部下载的第三方模型、贴图、HDRI 或游戏提取资产**。运行时画面中的地形、路面、路肩、草叶、树木、车辆、标识牌、天空盒与材质贴图均由本工程 `Assets/Editor/PatrolMaterials.cs`、`PatrolWorldFactory.cs`、`PatrolVehicleFactory.cs` 在构建时程序化生成；算法与底盘参数继续沿用自有 V1.1/V2 工程。

因此不存在需要署名或付费的第三方美术许可；但同样意味着**未取得 GTA V 级写实资产**，美术项在验收中单独标记为未达标（见 `Docs/整改报告_V2.1.md`）。

## 运行依赖

| 组件 | 版本/来源 | 许可/说明 |
|---|---|---|
| Unity Editor 6000.3.30f1 | 用户本机 `D:\G\ProfessionalSoftware\Editor\Unity.exe` | Unity 个人版；工程仅本地运行，不随仓库分发编辑器 |
| OpenCV `opencv_world4100.dll` | 工程既有 `third_party\opencv` | Apache-2.0（OpenCV 4.10 系列）；原样复制到 `Build\Patrol_Data\Plugins\x86_64` |
| `PatrolRoad.dll` | 本工程 `Native\Bridge.cpp` 编译 | 自有代码，复用 `patrol-vision-nav` 的 V1.1 算法与 `default.cfg`（未改基线） |
| ffmpeg | 本机剪映自带，仅用于录屏转码 | 不随工程/仓库交付，仅用于生成 `Docs\Evidence\V21\clips` |
| Git | 本地 Git for Windows | 仅本地提交，无远端 |

## 逐项资产来源

| 资产类别 | 生成位置 | 来源 | 修改说明 | 许可 |
|---|---|---|---|---|
| 地面/苔藓贴图、法线 | `PatrolMaterials.cs` (PatrolTexLib) | 程序化噪声/哈希生成，512² | V2.1 未替换地表贴图 | 自有生成 |
| 路面 albedo/normal | 同上 | 程序化生成 | 保持原样 | 自有生成 |
| 路肩材质 | `PatrolWorldFactory.cs` 主/支路网格 | 复用地表材质，顶点色压暗 | V2.1：肩宽按弧长起伏 62%–100%，颜色由荧光亮绿改为 `(0.56,0.54,0.44)` | 自有生成 |
| 草叶 | `PatrolMaterials.cs` `Mat_Grass` + `PatrolWorldFactory.cs` 草丛循环 | 程序化 | V2.1：由 3 张交叉矩形卡片改为每丛 4 片收窄叶几何；材质由不透明的 `PatrolV2/Vegetation` 改为标准光照材质并提亮 | 自有生成 |
| 松树/阔叶树网格及 LOD | `PatrolWorldFactory.cs` | 程序化多级 LOD | 保持 V2 | 自有生成 |
| 车辆/车轮/传感器支架 | `PatrolVehicleFactory.cs` | 程序化网格 | 保持 V2 | 自有生成 |
| 天空盒/三天气参数 | `PatrolMaterials.cs` + `PatrolGame.cs` | 程序化 | 保持 V2 | 自有生成 |
| 标牌图标等 UI 文字 | 工程内置/程序生成 | 自有 | — | 自有 |

## 外部素材缺口（未交付，不是“已完成”）

| 需求 | 候选来源 | 当前状态 |
|---|---|---|
| 2K 级实尺度 PBR 林道/苔藓/碎石/树皮贴图 | Poly Haven（CC0）、ambientCG（CC0） | **未下载/未集成**：任务窗口内未完成逐项许可、哈希与导入验收，按任务书“下载失败要报告具体资产和缺口”记录 |
| 带枝杈、树根、叶簇透光的写实树木 | 自建 Blender 网格或 CC0 林木包 | **未制作/未集成**：本机未完成 Blender 资产管线与手工修改资产区 `Art/Source` |
| 写实车轮（胎块/轮毂/螺母/气门嘴/悬架） | 自建 Blender 硬表面 | **未制作**：仍为程序化低多边形轮组 |
| GTA V 级近中景可信度 | — | **未达到**；禁止将程序化截图冒充写实资产 |

## 禁止项自查

- 未导入任何游戏提取资产（GTA V 或其他商业游戏）。
- 未用预渲染宣传画充当实机效果；`Docs/Evidence/V21/after/screenshots` 与 `clips` 均为本构建实时运行画面。
- 未添加隐形色标/理想道路给算法；视觉仍读取同一物理相机渲染图。