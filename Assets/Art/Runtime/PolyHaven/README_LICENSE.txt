Poly Haven assets (CC0 1.0 Universal, https://polyhaven.com/license)
Downloaded 1k JPG maps from https://dl.polyhaven.org/file/ph-assets/Textures/jpg/1k/
Files kept under Art/Source/PolyHaven (original imports) and Assets/Art/Runtime/PolyHaven (Unity runtime copies).
Assets in source folder: brown_mud_leaves_01, forest_leaves_02, bark_brown_02, rubber_tiles, stony_dirt_path, grass_ground.
Runtime binding status: NONE in the final V2.2 build. All six sets are archived as licensed source/candidate textures only. Route validation showed PBR albedo bindings (road, ground/shoulder, bark, tire) changed the vision road-segmentation confidence and caused low-confidence stops on the main route; PatrolMaterials.cs therefore keeps the V2.1 procedural textures for road, shoulder, ground, bark and tire.
All maps are 1k JPG as downloaded; no AI generation used. Full file list, byte sizes, SHA-256 and source URLs are in manifest.csv.