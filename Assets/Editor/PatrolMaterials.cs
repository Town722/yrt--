using System;
using UnityEngine;
using UnityEditor;

namespace PatrolV2.EditorTools
{
    public class PatrolMatLib
    {
        public Material road;
        public Material shoulder;
        public Material ground;
        public Material bark;
        public Material conifer;
        public Material broadleaf;
        public Material shrub;
        public Material grass;
        public Material rock;
        public Material water;
        public Material mountain;
        public Material marker;
        public Material carPaint;
        public Material carGraphite;
        public Material carMetal;
        public Material carRubber;
        public Material carGlass;
        public Material carLight;
        public Material carTail;
        public Material carAccent;
        public Material carWhite;
        public Material postFx;
        public Material sky;
        public Texture2D roadN;
        public Texture2D barkT, barkN;
        public Texture2D rockT, rockN;
        public Texture2D leafT, leafN;
        public Texture2D soilT, mossT, groundN;
        public Texture2D metalT, tireT;
    }

    public static class PatrolMaterials
    {
        private const string TexDir = "Assets/Generated/Textures";
        private const string MatDir = "Assets/Generated/Materials";

        public static Material GetOrCreate(string name, Shader shader)
        {
            string path = MatDir + "/" + name + ".mat";
            PatrolTexLib.EnsureDir(MatDir);
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(shader);
                AssetDatabase.CreateAsset(m, path);
            }
            else
            {
                m.shader = shader;
            }
            return m;
        }

        public static void Save(Material m)
        {
            EditorUtility.SetDirty(m);
        }

        private static Color Mix(Color a, Color b, float t)
        {
            return Color.Lerp(a, b, Mathf.Clamp01(t));
        }

        // Proper GLSL-style smoothstep(edge0, edge1, x) -> 0..1 (Unity Mathf.SmoothStep lerps between from/to).
        private static float S01(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        public static PatrolMatLib BuildAll()
        {
            var lib = new PatrolMatLib();
            var std = Shader.Find("Standard");
            if (std == null) { Debug.LogError("找不到 Standard shader"); return lib; }
            var veg = Shader.Find("PatrolV2/Vegetation");
            var gnd = Shader.Find("PatrolV2/Ground");
            var skySh = Shader.Find("Skybox/PatrolV2Sky");
            var postSh = Shader.Find("Hidden/PatrolV2/Post");

            // ---------------- Road ----------------
            Func<float, float, float, Color> roadBase = (u, v, h) =>
            {
                float edge = Mathf.Min(u, 1f - u);
                float edgeMask = S01(0.19f, 0.01f, edge);
                float rut = Mathf.Exp(-Mathf.Pow((u - 0.30f) / 0.085f, 2f)) + Mathf.Exp(-Mathf.Pow((u - 0.70f) / 0.085f, 2f));
                float n1 = PatrolTexLib.Fbm(u * 5f, v * 14f, 4, 101);
                float n2 = PatrolTexLib.Fbm(u * 13f, v * 34f, 3, 211);
                float n3 = PatrolTexLib.Fbm(u * 29f, v * 78f, 2, 307);
                float leaf = S01(0.62f, 0.78f, PatrolTexLib.Fbm(u * 16f, v * 42f, 3, 401)) * Mathf.Clamp01(1f - rut * 0.7f) * 0.55f;
                float shade = n1 * 0.46f + n2 * 0.30f + n3 * 0.14f;
                Color light = new Color(0.40f, 0.345f, 0.275f, 1f);
                Color dark = new Color(0.215f, 0.19f, 0.155f, 1f);
                Color c = Mix(light, dark, shade);
                c = Mix(c, new Color(0.16f, 0.155f, 0.135f), rut * 0.36f);
                c = Mix(c, new Color(0.34f, 0.24f, 0.13f), leaf * 0.45f);
                c = Mix(c, new Color(0.17f, 0.21f, 0.12f), edgeMask * 0.65f);
                c *= 0.88f + h * 0.24f;
                c.a = 1f;
                return c;
            };
            Func<float, float, float> roadHeight = (u, v) =>
            {
                float rut = Mathf.Exp(-Mathf.Pow((u - 0.30f) / 0.085f, 2f)) + Mathf.Exp(-Mathf.Pow((u - 0.70f) / 0.085f, 2f));
                float n1 = PatrolTexLib.Fbm(u * 5f, v * 14f, 4, 101);
                float n2 = PatrolTexLib.Fbm(u * 13f, v * 34f, 3, 211);
                float n3 = PatrolTexLib.Fbm(u * 29f, v * 78f, 2, 307);
                float edge = Mathf.Min(u, 1f - u);
                return n1 * 0.52f + n2 * 0.30f + n3 * 0.16f - rut * 0.20f - edge * 0.9f;
            };
            var roadT = PatrolTexLib.MakeTexture(TexDir + "/road_dirt_albedo.png", 512, (u, v) => roadBase(u, v, PatrolTexLib.Fbm(u * 3f, v * 8f, 2, 9)));
            var roadN = PatrolTexLib.MakeNormalMap(TexDir + "/road_dirt_normal.png", 512, roadHeight, 1.5f);
            lib.roadN = roadN;
            // ---- V2.2: licensed Poly Haven CC0 1k PBR maps (runtime copies under Assets/Art/Runtime) ----
            // V2.5-fix: real CC0 PBR is intentionally enabled. The earlier V2.2 fallback that hid
            // these maps is preserved in Git history; this branch must improve vision robustness
            // against the real domain instead of replacing it with procedural uniform soil.
            // V2.5 surface tiers: asphalt is the first validation domain requested after the
            // 2026-12-18 real-car reference review; red dirt/gravel remains a later hard domain.
            // PATROL_ROAD_SURFACE=mud restores stony_dirt_path; PATROL_REAL_PBR=0 still forces
            // the old procedural ablation independently of this selection.
            string roadSurface = Environment.GetEnvironmentVariable("PATROL_ROAD_SURFACE");
            if (string.IsNullOrWhiteSpace(roadSurface)) roadSurface = "asphalt";
            roadSurface = roadSurface.Trim().ToLowerInvariant();
            var phDirtRoadT = LoadPbr("stony_dirt_path/stony_dirt_path_diff_1k.jpg");
            var phDirtRoadN = LoadPbr("stony_dirt_path/stony_dirt_path_nor_gl_1k.jpg", true);
            var phDirtRoadR = LoadPbr("stony_dirt_path/stony_dirt_path_rough_1k.jpg", false, true);
            var phAsphaltT = LoadPbr("asphalt_02/asphalt_02_diff_1k.jpg");
            var phAsphaltN = LoadPbr("asphalt_02/asphalt_02_nor_gl_1k.jpg", true);
            var phAsphaltR = LoadPbr("asphalt_02/asphalt_02_rough_1k.jpg", false, true);
            var phAsphaltAO = LoadPbr("asphalt_02/asphalt_02_ao_1k.jpg", false, true);
            Texture2D phRoadT = phAsphaltT, phRoadN = phAsphaltN, phRoadR = phAsphaltR, phRoadAO = phAsphaltAO;
            if (roadSurface == "mud" || roadSurface == "dirt" || roadSurface == "gravel")
            {
                phRoadT = phDirtRoadT; phRoadN = phDirtRoadN; phRoadR = phDirtRoadR; phRoadAO = null;
            }
            var phGrassT = LoadPbr("grass_ground/grass_ground_diff_1k.jpg");
            var phGrassN = LoadPbr("grass_ground/grass_ground_nor_gl_1k.jpg", true);
            var phGrassR = LoadPbr("grass_ground/grass_ground_rough_1k.jpg", false, true);
            var phMudT = LoadPbr("brown_mud_leaves_01/brown_mud_leaves_01_diff_1k.jpg");
            var phMudN = LoadPbr("brown_mud_leaves_01/brown_mud_leaves_01_nor_gl_1k.jpg", true);
            var phMudAO = LoadPbr("brown_mud_leaves_01/brown_mud_leaves_01_ao_1k.jpg", false, true);
            var phMudR = LoadPbr("brown_mud_leaves_01/brown_mud_leaves_01_rough_1k.jpg", false, true);
            var phLeafT = LoadPbr("forest_leaves_02/forest_leaves_02_diffuse_1k.jpg");
            var phLeafN = LoadPbr("forest_leaves_02/forest_leaves_02_nor_gl_1k.jpg", true);
            var phLeafAO = LoadPbr("forest_leaves_02/forest_leaves_02_ao_1k.jpg", false, true);
            var phBarkT = LoadPbr("bark_brown_02/bark_brown_02_diff_1k.jpg");
            var phBarkN = LoadPbr("bark_brown_02/bark_brown_02_nor_gl_1k.jpg", true);
            var phBarkAO = LoadPbr("bark_brown_02/bark_brown_02_ao_1k.jpg", false, true);
            var phBarkR = LoadPbr("bark_brown_02/bark_brown_02_rough_1k.jpg", false, true);
            var phRubberT = LoadPbr("rubber_tiles/rubber_tiles_diff_1k.jpg");
            var phRubberN = LoadPbr("rubber_tiles/rubber_tiles_nor_gl_1k.jpg", true);
            // Build-time ablation: default is the V2.5 real-PBR experiment. Set PATROL_REAL_PBR=0
            // when rebuilding to reproduce the procedural appearance with the same planner code.
            if (Environment.GetEnvironmentVariable("PATROL_REAL_PBR") == "0")
            {
                Debug.Log("[PatrolMaterials] PATROL_REAL_PBR=0: using procedural fallback textures");
                phRoadT = phRoadN = phRoadR = phRoadAO = null;
                phGrassT = phGrassN = phGrassR = null;
                phMudT = phMudN = phMudAO = phMudR = null;
                phLeafT = phLeafN = phLeafAO = null;
                phBarkT = phBarkN = phBarkAO = phBarkR = null;
            }

            // ---------------- Ground ----------------
            lib.mossT = PatrolTexLib.MakeTexture(TexDir + "/ground_moss_albedo.png", 512, (u, v) =>
            {
                float n1 = PatrolTexLib.Fbm(u * 5f, v * 5f, 4, 31);
                float n2 = PatrolTexLib.Fbm(u * 19f, v * 19f, 3, 57);
                float sp = HashCell(u * 70f, v * 70f, 13);
                Color a = new Color(0.15f, 0.22f, 0.095f, 1f);
                Color b = new Color(0.26f, 0.33f, 0.14f, 1f);
                Color c = Mix(a, b, n1 * 0.65f + n2 * 0.35f);
                if (sp > 0.90f) c = Mix(c, new Color(0.34f, 0.38f, 0.18f), 0.45f);
                c *= 0.88f + n2 * 0.24f;
                c.a = 1f; return c;
            });
            lib.soilT = PatrolTexLib.MakeTexture(TexDir + "/ground_soil_albedo.png", 512, (u, v) =>
            {
                float n1 = PatrolTexLib.Fbm(u * 4.5f, v * 4.5f, 4, 77);
                float n2 = PatrolTexLib.Fbm(u * 17f, v * 17f, 3, 93);
                float ch = PatrolTexLib.Fbm(u * 28f, v * 9f, 2, 133);
                Color a = new Color(0.19f, 0.155f, 0.105f, 1f);
                Color b = new Color(0.32f, 0.26f, 0.175f, 1f);
                Color c = Mix(a, b, n1 * 0.6f + n2 * 0.4f);
                if (ch > 0.62f) c = Mix(c, new Color(0.40f, 0.28f, 0.14f), (ch - 0.62f) * 1.6f);
                c.a = 1f; return c;
            });
            lib.groundN = PatrolTexLib.MakeNormalMap(TexDir + "/ground_normal.png", 512, (u, v) =>
                PatrolTexLib.Fbm(u * 8f, v * 8f, 4, 41) * 0.7f + PatrolTexLib.Fbm(u * 26f, v * 26f, 3, 63) * 0.3f, 2.6f);

            // ---------------- Leaf (neutral, tinted by material & vertex color) ----------------
            lib.leafT = PatrolTexLib.MakeTexture(TexDir + "/leaf_albedo.png", 256, (u, v) =>
            {
                float n1 = PatrolTexLib.Fbm(u * 6f, v * 6f, 3, 5);
                float n2 = PatrolTexLib.Fbm(u * 18f, v * 18f, 3, 19);
                float cell = HashCell(u * 16f, v * 16f, 3);
                float vv = 0.76f + n1 * 0.16f + n2 * 0.12f;
                if (cell > 0.86f) vv *= 0.76f;
                if (cell < 0.10f) vv *= 1.12f;
                return new Color(vv * 0.96f, vv, vv * 0.88f, 1f);
            });
            lib.leafN = PatrolTexLib.MakeNormalMap(TexDir + "/leaf_normal.png", 256, (u, v) =>
                PatrolTexLib.Fbm(u * 12f, v * 12f, 3, 29) * 0.6f + HashCell(u * 16f, v * 16f, 3) * 0.4f, 2.4f);

            // ---------------- Bark ----------------
            lib.barkT = PatrolTexLib.MakeTexture(TexDir + "/bark_albedo.png", 256, (u, v) =>
            {
                float streak = PatrolTexLib.Fbm(u * 14f, v * 2.2f, 4, 71);
                float n2 = PatrolTexLib.Fbm(u * 30f, v * 12f, 2, 89);
                float f = 0.36f + streak * 0.38f + n2 * 0.10f;
                return new Color(0.32f * f + 0.12f, 0.28f * f + 0.095f, 0.22f * f + 0.07f, 1f);
            });
            lib.barkN = PatrolTexLib.MakeNormalMap(TexDir + "/bark_normal.png", 256, (u, v) =>
                PatrolTexLib.Fbm(u * 14f, v * 2.2f, 4, 71) * 0.8f + PatrolTexLib.Fbm(u * 30f, v * 12f, 2, 89) * 0.2f, 3.4f);

            // ---------------- Rock ----------------
            lib.rockT = PatrolTexLib.MakeTexture(TexDir + "/rock_albedo.png", 256, (u, v) =>
            {
                float n1 = PatrolTexLib.Fbm(u * 5f, v * 5f, 4, 113);
                float n2 = PatrolTexLib.Fbm(u * 17f, v * 17f, 3, 127);
                float lichen = S01(0.55f, 0.75f, PatrolTexLib.Fbm(u * 4f, v * 4f, 3, 151));
                Color rock = Mix(new Color(0.33f, 0.33f, 0.31f, 1f), new Color(0.52f, 0.50f, 0.46f, 1f), n1 * 0.65f + n2 * 0.35f);
                return Color.Lerp(rock, new Color(0.27f, 0.34f, 0.20f, 1f), lichen * 0.4f);
            });
            lib.rockN = PatrolTexLib.MakeNormalMap(TexDir + "/rock_normal.png", 256, (u, v) =>
                PatrolTexLib.Fbm(u * 6f, v * 6f, 4, 113) * 0.6f + PatrolTexLib.Fbm(u * 20f, v * 20f, 3, 127) * 0.4f, 3.0f);

            // ---------------- Metal / Tire ----------------
            lib.metalT = PatrolTexLib.MakeTexture(TexDir + "/metal_albedo.png", 128, (u, v) =>
            {
                float brush = PatrolTexLib.Fbm(u * 3f, v * 40f, 2, 17);
                float vv = 0.55f + brush * 0.28f;
                return new Color(vv, vv * 1.01f, vv * 1.03f, 1f);
            });
            lib.tireT = PatrolTexLib.MakeTexture(TexDir + "/tire_albedo.png", 128, (u, v) =>
            {
                float band = Mathf.Abs(Mathf.Sin(v * Mathf.PI * 16f));
                float vv = 0.06f + band * 0.045f + PatrolTexLib.Fbm(u * 12f, v * 22f, 2, 3) * 0.02f;
                return new Color(vv, vv, vv * 1.03f, 1f);
            });

            // V2.2 licensed PBR overrides (after procedural fallbacks are built so they are not overwritten)
            // V2.2 PBR overrides disabled after route validation (vision confidence sensitivity)
            
            

            // ---------------- Materials ----------------
            bool asphaltRoad = phRoadT != null && roadSurface == "asphalt";
            Texture roadAlbedo = phRoadT != null ? phRoadT : roadT;
            Texture roadNormal = phRoadN != null ? phRoadN : roadN;
            lib.road = GetOrCreate("Mat_Road", std);
            lib.road.SetTexture("_MainTex", roadAlbedo);
            lib.road.SetTexture("_BumpMap", roadNormal);
            if (phRoadAO != null)
            {
                lib.road.SetTexture("_OcclusionMap", phRoadAO);
                lib.road.SetFloat("_OcclusionStrength", 0.65f);
            }
            else
            {
                lib.road.SetTexture("_OcclusionMap", null);
            }
            if (phRoadR != null)
            {
                // Built-in Standard stores smoothness as a scalar/metallic-alpha map; the source
                // roughness map remains archived and is consumed by the custom ground shader.
                // Dry scanned asphalt is finer and slightly less rough than the dirt path.
                lib.road.SetFloat("_Glossiness", asphaltRoad ? 0.22f : 0.16f);
            }
            else lib.road.SetFloat("_Glossiness", 0.2f);
            lib.road.SetFloat("_BumpScale", phRoadN != null ? (asphaltRoad ? 0.48f : 0.72f) : 0.85f);
            lib.road.SetColor("_Color", asphaltRoad ? new Color(0.92f, 0.94f, 0.96f, 1f) : Color.white);
            lib.road.SetFloat("_Metallic", 0f);
            if (roadNormal != null) lib.road.EnableKeyword("_NORMALMAP"); else lib.road.DisableKeyword("_NORMALMAP");
            Vector2 roadTiling = new Vector2(1f, 5f);
            lib.road.SetTextureScale("_MainTex", roadTiling);
            lib.road.SetTextureScale("_BumpMap", roadTiling);
            Save(lib.road);

            lib.shoulder = GetOrCreate("Mat_Shoulder", std);
            lib.shoulder.SetTexture("_MainTex", phMudT != null ? phMudT : lib.soilT);
            lib.shoulder.SetTexture("_BumpMap", phMudN != null ? phMudN : lib.groundN);
            if (phMudAO != null) lib.shoulder.SetTexture("_OcclusionMap", phMudAO);
            lib.shoulder.SetFloat("_BumpScale", 0.62f);
            lib.shoulder.SetColor("_Color", Color.white);
            lib.shoulder.SetFloat("_Glossiness", 0.10f);
            lib.shoulder.SetFloat("_Metallic", 0f);
            lib.shoulder.EnableKeyword("_NORMALMAP");
            lib.shoulder.SetTextureScale("_MainTex", new Vector2(1.4f, 1.4f));
            lib.shoulder.SetTextureScale("_BumpMap", new Vector2(1.4f, 1.4f));
            Save(lib.shoulder);

            lib.ground = GetOrCreate("Mat_Ground", gnd);
            if (gnd != null)
            {
                lib.ground.SetTexture("_MainTex", phGrassT != null ? phGrassT : lib.mossT);
                lib.ground.SetTexture("_SecondTex", phMudT != null ? phMudT : lib.soilT);
                lib.ground.SetTexture("_BumpMap", phMudN != null ? phMudN : lib.groundN);
                if (phMudAO != null) lib.ground.SetTexture("_AOMap", phMudAO);
                if (phMudR != null)
                {
                    lib.ground.SetTexture("_RoughnessMap", phMudR);
                    lib.ground.SetFloat("_UseRoughnessMap", 1f);
                }
                lib.ground.SetColor("_Color", Color.white);
                lib.ground.SetFloat("_Tiling", 1f);
                lib.ground.SetFloat("_MainScale", 0.50f);
                lib.ground.SetFloat("_SecondScale", 0.42f);
                lib.ground.SetFloat("_Glossiness", 0.06f);
                lib.ground.EnableKeyword("_NORMALMAP");
                Save(lib.ground);
            }

            lib.bark = MakeStd(std, "Mat_Bark", phBarkT != null ? phBarkT : lib.barkT, phBarkN != null ? phBarkN : lib.barkN, Color.white, 0.10f, 0f, 0.72f);
            if (phBarkAO != null) lib.bark.SetTexture("_OcclusionMap", phBarkAO);
            lib.rock = MakeStd(std, "Mat_Rock", lib.rockT, lib.rockN, new Color(0.86f, 0.86f, 0.82f), 0.14f, 0f, 0.9f);
            lib.water = GetOrCreate("Mat_Water", std);
            lib.water.SetTexture("_MainTex", null);
            lib.water.SetColor("_Color", new Color(0.30f, 0.255f, 0.195f, 1f));
            lib.water.SetFloat("_Glossiness", 0.80f);
            lib.water.SetFloat("_Metallic", 0f);
            Save(lib.water);

            lib.mountain = MakeStd(std, "Mat_Mountain", lib.rockT, lib.rockN, new Color(0.40f, 0.47f, 0.50f), 0.03f, 0f, 0.35f);

            lib.marker = MakeStd(std, "Mat_Marker", lib.barkT, lib.barkN, new Color(1.3f, 1.15f, 0.9f), 0.12f, 0f, 0.8f);

            Texture2D foliageT = phLeafT != null ? phLeafT : lib.leafT;
            Texture2D foliageN = phLeafN != null ? phLeafN : lib.leafN;
            lib.conifer = MakeVeg(veg, "Mat_FoliageConifer", foliageT, foliageN, new Color(0.72f, 0.86f, 0.70f), 0.08f, 0.035f, 1.1f);
            lib.broadleaf = MakeVeg(veg, "Mat_FoliageBroadleaf", foliageT, foliageN, Color.white, 0.10f, 0.075f, 1.5f);
            lib.shrub = MakeVeg(veg, "Mat_FoliageShrub", foliageT, foliageN, new Color(0.92f, 1f, 0.88f), 0.10f, 0.06f, 1.8f);
            // V2.1: opaque lit grass-blade material with brighter tint; old opaque veg shader sampled
            // dark sub-UV blocks and rendered near-black cards under the forest lighting.
            lib.grass = MakeStd(std, "Mat_Grass", phGrassT != null ? phGrassT : lib.leafT, phGrassN != null ? phGrassN : lib.leafN, Color.white, 0.08f, 0f, 0.55f);

            // ---------------- Vehicle materials ----------------
            lib.carPaint = GetOrCreate("Mat_CarPaint", std);
            lib.carPaint.SetColor("_Color", new Color(0.80f, 0.27f, 0.045f, 1f));
            lib.carPaint.SetFloat("_Metallic", 0.28f);
            lib.carPaint.SetFloat("_Glossiness", 0.58f);
            Save(lib.carPaint);

            lib.carGraphite = GetOrCreate("Mat_CarGraphite", std);
            lib.carGraphite.SetColor("_Color", new Color(0.075f, 0.085f, 0.095f, 1f));
            lib.carGraphite.SetTexture("_MainTex", lib.metalT);
            lib.carGraphite.SetColor("_Color", new Color(0.11f, 0.12f, 0.135f, 1f));
            lib.carGraphite.SetFloat("_Metallic", 0.55f);
            lib.carGraphite.SetFloat("_Glossiness", 0.42f);
            Save(lib.carGraphite);

            lib.carMetal = GetOrCreate("Mat_CarMetal", std);
            lib.carMetal.SetColor("_Color", new Color(0.74f, 0.78f, 0.82f, 1f));
            lib.carMetal.SetTexture("_MainTex", lib.metalT);
            // With no baked reflection probes, high metallic renders near-black; keep brushed-aluminium readability.
            lib.carMetal.SetFloat("_Metallic", 0.32f);
            lib.carMetal.SetFloat("_Glossiness", 0.58f);
            Save(lib.carMetal);

            lib.carRubber = GetOrCreate("Mat_CarRubber", std);
            lib.carRubber.SetTexture("_MainTex", lib.tireT);
            
            
            lib.carRubber.SetColor("_Color", new Color(0.70f, 0.70f, 0.72f, 1f));
            lib.carRubber.SetFloat("_Metallic", 0f);
            lib.carRubber.SetFloat("_Glossiness", 0.12f);
            Save(lib.carRubber);

            lib.carGlass = GetOrCreate("Mat_CarGlass", std);
            lib.carGlass.SetColor("_Color", new Color(0.035f, 0.065f, 0.09f, 1f));
            lib.carGlass.SetFloat("_Metallic", 0.35f);
            lib.carGlass.SetFloat("_Glossiness", 0.94f);
            Save(lib.carGlass);

            lib.carLight = GetOrCreate("Mat_CarLight", std);
            lib.carLight.SetColor("_Color", new Color(1f, 0.94f, 0.78f, 1f));
            lib.carLight.EnableKeyword("_EMISSION");
            lib.carLight.SetColor("_EmissionColor", new Color(2.2f, 1.85f, 1.25f, 1f));
            lib.carLight.SetFloat("_Glossiness", 0.85f);
            Save(lib.carLight);

            lib.carTail = GetOrCreate("Mat_CarTail", std);
            lib.carTail.SetColor("_Color", new Color(0.55f, 0.035f, 0.025f, 1f));
            lib.carTail.EnableKeyword("_EMISSION");
            lib.carTail.SetColor("_EmissionColor", new Color(1.3f, 0.10f, 0.06f, 1f));
            lib.carTail.SetFloat("_Glossiness", 0.7f);
            Save(lib.carTail);

            lib.carAccent = GetOrCreate("Mat_CarAccent", std);
            lib.carAccent.SetColor("_Color", new Color(0.86f, 0.87f, 0.83f, 1f));
            lib.carAccent.SetFloat("_Metallic", 0.15f);
            lib.carAccent.SetFloat("_Glossiness", 0.5f);
            Save(lib.carAccent);

            // Field vehicle white GPS/AP dome: matte off-white plastic (NOT emissive carLight).
            lib.carWhite = GetOrCreate("Mat_CarWhite", std);
            lib.carWhite.SetColor("_Color", new Color(0.86f, 0.86f, 0.83f, 1f));
            lib.carWhite.SetFloat("_Metallic", 0.0f);
            lib.carWhite.SetFloat("_Glossiness", 0.38f);
            Save(lib.carWhite);

            lib.postFx = GetOrCreate("Mat_PostFX", postSh);
            Save(lib.postFx);
            lib.sky = GetOrCreate("Mat_Sky", skySh);
            lib.sky.SetColor("_SkyTint", new Color(0.45f, 0.66f, 0.86f, 1f));
            lib.sky.SetColor("_GroundColor", new Color(0.16f, 0.17f, 0.13f, 1f));
            lib.sky.SetColor("_HorizonColor", new Color(0.76f, 0.82f, 0.80f, 1f));
            lib.sky.SetColor("_ZenithColor", new Color(0.21f, 0.40f, 0.64f, 1f));
            lib.sky.SetFloat("_Exposure", 0.98f);
            lib.sky.SetFloat("_SunSize", 0.075f);
            lib.sky.SetVector("_SunDir", new Vector3(0.38f, 0.52f, 0.32f).normalized);
            Save(lib.sky);

            AssetDatabase.SaveAssets();
            return lib;
        }

        private static Texture2D LoadPbr(string relPath, bool normalMap = false, bool linearData = false)
        {
            string p = "Assets/Art/Runtime/PolyHaven/" + relPath;
            if (AssetImporter.GetAtPath(p) == null)
                AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
            var imp = AssetImporter.GetAtPath(p) as TextureImporter;
            if (imp != null)
            {
                bool changed = false;
                if (normalMap && imp.textureType != TextureImporterType.NormalMap) { imp.textureType = TextureImporterType.NormalMap; changed = true; }
                if (!normalMap)
                {
                    bool wantSrgb = !linearData;
                    if (imp.sRGBTexture != wantSrgb) { imp.sRGBTexture = wantSrgb; changed = true; }
                }
                if (changed) imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
        }
        private static Material MakeStd(Shader std, string name, Texture2D tex, Texture2D nrm, Color col, float gloss, float metal, float bumpScale)
        {
            var m = GetOrCreate(name, std);
            m.SetTexture("_MainTex", tex);
            if (nrm != null) { m.SetTexture("_BumpMap", nrm); m.SetFloat("_BumpScale", bumpScale); m.EnableKeyword("_NORMALMAP"); }
            m.SetColor("_Color", col);
            m.SetFloat("_Glossiness", gloss);
            m.SetFloat("_Metallic", metal);
            Save(m);
            return m;
        }

        private static Material MakeVeg(Shader veg, string name, Texture2D tex, Texture2D nrm, Color col, float gloss, float wind, float speed)
        {
            var m = GetOrCreate(name, veg);
            m.SetTexture("_MainTex", tex);
            if (nrm != null) { m.SetTexture("_BumpMap", nrm); m.EnableKeyword("_NORMALMAP"); }
            m.SetColor("_Color", col);
            m.SetFloat("_Glossiness", gloss);
            m.SetFloat("_WindStrength", wind);
            m.SetFloat("_WindSpeed", speed);
            Save(m);
            return m;
        }

        // Periodic cell hash for pebbles/speckles.
        public static float HashCell(float x, float y, int seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            uint h = (uint)(xi * 73856093 ^ yi * 19349663 ^ seed * 83492791);
            h ^= h >> 13; h *= 1274126177u; h ^= h >> 16;
            float rnd = (h & 0xffff) / 65535f;
            return rnd;
        }
    }
}


