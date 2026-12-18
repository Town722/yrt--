Poly Haven assets (CC0 1.0 Universal, https://polyhaven.com/license)
Downloaded 1k JPG maps from https://dl.polyhaven.org/file/ph-assets/Textures/jpg/1k/
Files kept under Art/Source/PolyHaven (original downloads/source copies) and Assets/Art/Runtime/PolyHaven (Unity runtime copies).
Assets in source folder: brown_mud_leaves_01, forest_leaves_02, bark_brown_02, rubber_tiles, stony_dirt_path, grass_ground, asphalt_02.

V2.5-fix runtime binding status (2026-12-18):
- Mat_Road default validation tier: asphalt_02 diffuse + normal + AO; smoothness scalar 0.22, normal scale 0.48, main/normal tiling (1,5). This is the first-phase paved-road validation surface requested from the 2026-12-18 real-road reference; red dirt/gravel remains a later hard domain.
- PATROL_ROAD_SURFACE=mud before build restores stony_dirt_path diffuse + normal; its smoothness scalar is 0.16 and tiling remains (1,5). PATROL_REAL_PBR=0 still restores the old procedural material independently.
- Mat_Road mud tier: stony_dirt_path diffuse + normal; smoothness scalar 0.16; main/normal tiling (1,5) for metric-ish road UV repeat.
- Mat_Ground (terrain and shoulders): grass_ground as grass layer, brown_mud_leaves_01 as soil/leaf-litter layer, brown_mud normal/AO/roughness maps. Shoulder vertex alpha was changed from 1 to 0.06 so shoulders use the dirt layer instead of being forced to the grass blend layer.
- Mat_Bark: bark_brown_02 diffuse + normal + AO.
- Mat_FoliageConifer/Broadleaf/Shrub: forest_leaves_02 diffuse + normal, with tints reduced toward white to avoid double-darkening scanned albedo.
- Mat_Grass: grass_ground diffuse + normal.
- Roughness maps for the built-in Standard road material are archived but not directly sampled because Unity built-in Standard stores smoothness as a scalar or metallic-alpha map. The custom PatrolV2/Ground shader samples the mud roughness map.
- Build-time ablation: set PATROL_REAL_PBR=0 before running build.ps1 to rebuild with the old procedural texture bindings while keeping the same algorithm/test code. The default V2.5-fix build uses the real scanned maps.

V2.2 historical note: these maps were previously disabled because high-frequency PBR appearance changed native road segmentation confidence. V2.5-fix re-enables them intentionally and preserves failures as domain-shift evidence; thresholds must not be lowered merely to make these assets pass.

All maps are 1k JPG as downloaded; no AI generation used. Full file list, byte sizes, SHA-256 and source URLs are in manifest.csv.
