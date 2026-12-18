using System;
using System.IO;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace PatrolV2.EditorTools
{
    public static class PatrolV2Builder
    {
        private const string ScenePath = "Assets/Scenes/ForestPatrolV2.unity";
        private const string PrefabPath = "Assets/Prefabs/PatrolRobot_V2.prefab";
        private static readonly string[] LayerNames = { "Vehicle", "Road", "Terrain", "Vegetation", "Obstacle" };

        [MenuItem("PatrolV2/1. Build Scene (V2)")]
        public static void BuildAll()
        {
            try
            {
                Debug.Log("[PatrolV2Builder] === BuildAll start ===");
                SetupProject();
                CleanLegacyAssets();
                ImportNativePlugins();
                SetupLayers();
                SetupPlayerSettings();

                var mats = PatrolMaterials.BuildAll();
                Debug.Log("[PatrolV2Builder] Materials/textures done");

                var prefab = PatrolVehicleFactory.BuildPrefab(mats, PrefabPath);
                Debug.Log("[PatrolV2Builder] Vehicle prefab done: " + (prefab != null));

                // ---- New scene ----
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var worldRoot = new GameObject("World");
                var routeGo = new GameObject("SceneRoute");
                var route = routeGo.AddComponent<SceneRoute>();
                route.BuildMainRouteFromControls();
                PatrolRouteMapExporter.Export(route);
                Debug.Log("[PatrolV2Builder] Route length=" + route.totalLength.ToString("F2") + " m, points=" + route.points.Length + ", branches=" + route.branches.Length);

                GameObject terrainGo;
                var terrain = PatrolWorldFactory.BuildTerrain(route, mats, worldRoot.transform, out terrainGo);
                PatrolWorldFactory.BuildRoads(route, mats, worldRoot.transform, out GameObject roadsGo);
                PatrolWorldFactory.BuildMountains(mats, worldRoot.transform);
                PatrolWorldFactory.BuildForest(route, mats, terrain, worldRoot.transform);
                var terminalMarker = PatrolWorldFactory.BuildTerminalMarker(route, worldRoot.transform);
                Debug.Log("[PatrolV2Builder] World built, branchVariant=" + route.branchVariantUsed);

                // ---- Sun ----
                var sunGo = new GameObject("Sun");
                var sun = sunGo.AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.color = new Color(1.0f, 0.94f, 0.84f, 1f);
                sun.intensity = 1.18f;
                sun.shadows = LightShadows.Soft;
                sun.shadowStrength = 0.82f;
                sun.shadowBias = 0.05f;
                sun.shadowNormalBias = 0.35f;
                sunGo.transform.rotation = Quaternion.Euler(38f, -35f, 0f);

                // ---- Ambient / fog / skybox ----
                RenderSettings.skybox = mats.sky;
                RenderSettings.sun = sun;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = new Color(0.42f, 0.51f, 0.58f, 1f);
                RenderSettings.ambientEquatorColor = new Color(0.33f, 0.37f, 0.33f, 1f);
                RenderSettings.ambientGroundColor = new Color(0.13f, 0.14f, 0.11f, 1f);
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.ExponentialSquared;
                RenderSettings.fogDensity = 0.0052f;
                RenderSettings.fogColor = new Color(0.66f, 0.73f, 0.70f, 1f);
                RenderSettings.ambientIntensity = 1.0f;
                RenderSettings.reflectionIntensity = 0.35f;

                var weatherGo = new GameObject("Weather");
                var weather = weatherGo.AddComponent<WeatherController>();
                weather.sun = sun;
                weather.skyboxMaterial = mats.sky;
                weather.weatherIndex = 0;

                // ---- Vehicle instance ----
                var vehicleGo = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                vehicleGo.name = "PatrolRobot_V2";
                vehicleGo.transform.position = route.SpawnPoint();
                vehicleGo.transform.rotation = Quaternion.Euler(0f, route.spawnYawDeg, 0f);
                var vehicle = vehicleGo.GetComponent<VehiclePhysicsController>();
                var vision = vehicleGo.GetComponent<VisionPerception>();

                // ---- Main camera ----
                var camGo = new GameObject("Main Camera");
                camGo.tag = "MainCamera";
                var cam = camGo.AddComponent<Camera>();
                cam.fieldOfView = 54f;
                cam.nearClipPlane = 0.08f;
                cam.farClipPlane = 620f;
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.allowHDR = false;
                cam.allowMSAA = true;
                cam.cullingMask = ~0;
                cam.depth = 0;
                camGo.AddComponent<AudioListener>();
                var post = camGo.AddComponent<PatrolPostFX>();
                post.material = mats.postFx;
                Vector3 sp = route.SpawnPoint();
                Vector3 fwd = Quaternion.Euler(0f, route.spawnYawDeg, 0f) * Vector3.forward;
                camGo.transform.position = sp - fwd * 5.2f + Vector3.up * 3.0f;
                camGo.transform.rotation = Quaternion.LookRotation((sp + fwd * 2.2f + Vector3.up * 0.8f) - camGo.transform.position, Vector3.up);

                // ---- Game controller ----
                var gameGo = new GameObject("PatrolGame");
                var game = gameGo.AddComponent<PatrolGame>();
                game.route = route;
                game.terminalMarker = terminalMarker.transform;
                game.vehicle = vehicle;
                game.vision = vision;
                game.weather = weather;
                game.mainCamera = cam;
                game.autoMode = true;
                game.branchTarget = 0;
                game.viewMode = 0;
                game.cruiseSpeed = 1.0f;
                game.cliMode = false;
                game.hudVisible = true;
                var hud = gameGo.AddComponent<PatrolHud>();
                hud.game = game;
                var harness = gameGo.AddComponent<TestHarness>();
                harness.game = game;

                // ---- Save scene ----
                PatrolTexLib.EnsureDir("Assets/Scenes");
                EditorSceneManager.SaveScene(scene, ScenePath);
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                Debug.Log("[PatrolV2Builder] === BuildAll complete: " + ScenePath + " ===");
            }
            catch (Exception e)
            {
                Debug.LogError("[PatrolV2Builder] BuildAll FAILED: " + e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
        }

        public static void BuildAllAndPlayer()
        {
            BuildAll();
            BuildPlayer();
        }

        [MenuItem("PatrolV2/2. Build Windows Player")]
        public static void BuildPlayer()
        {
            string outDir = "Build";
            Directory.CreateDirectory(outDir);
            string exePath = outDir + "/Patrol.exe";
            var opts = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };
            var report = BuildPipeline.BuildPlayer(opts);
            Debug.Log("[PatrolV2Builder] BuildPlayer result=" + report.summary.result + " size=" + report.summary.totalSize + " time=" + report.summary.totalTime);
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            {
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw new Exception("Player build failed: " + report.summary.result);
            }
        }

        private static void SetupProject()
        {
            string srcFont = @"C:\Windows\Fonts\Noto Sans SC (TrueType).otf";
            string dstDir = "Assets/Resources/Fonts";
            string dstFont = dstDir + "/NotoSansSC-Regular.otf";
            if (File.Exists(srcFont))
            {
                Directory.CreateDirectory(dstDir);
                bool need = !File.Exists(dstFont) || new FileInfo(srcFont).Length != new FileInfo(dstFont).Length;
                if (need) File.Copy(srcFont, dstFont, true);
            }
            else Debug.LogWarning("[PatrolV2Builder] Noto Sans SC font not found at " + srcFont);
            if (!AssetDatabase.IsValidFolder("Assets/StreamingAssets"))
            {
                PatrolTexLib.EnsureDir("Assets/StreamingAssets");
            }
            string cfgSrc = "Assets/StreamingAssets/default.cfg";
            if (!File.Exists(cfgSrc))
                Debug.LogWarning("[PatrolV2Builder] StreamingAssets/default.cfg missing");
            AssetDatabase.Refresh();
        }

        private static void CleanLegacyAssets()
        {
            string[] legacy =
            {
                "Assets/ForestDrive.cs", "Assets/RoadTest.cs", "Assets/Editor/DriveCheck.cs",
                "Assets/Patrol.unity", "Assets/Resources/Forest.shader",
                "Assets/Resources/Forest.shader.meta"
            };
            foreach (var p in legacy)
            {
                if (File.Exists(p) || AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(p) != null)
                {
                    AssetDatabase.DeleteAsset(p);
                    Debug.Log("[PatrolV2Builder] Removed legacy V1 asset: " + p);
                }
            }
        }

        private static void ImportNativePlugins()
        {
            string[] dlls = { "Assets/Plugins/x86_64/PatrolRoad.dll", "Assets/Plugins/x86_64/opencv_world4100.dll" };
            foreach (var path in dlls)
            {
                if (!File.Exists(path)) { Debug.LogWarning("[PatrolV2Builder] Missing native plugin: " + path); continue; }
                var imp = AssetImporter.GetAtPath(path) as PluginImporter;
                if (imp == null) continue;
                imp.SetCompatibleWithAnyPlatform(false);
                imp.SetCompatibleWithEditor(true);
                imp.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, true);
                imp.SetPlatformData(BuildTarget.StandaloneWindows64, "CPU", "x86_64");
                imp.SetPlatformData(BuildTarget.StandaloneWindows64, "OS", "Windows");
                imp.SetEditorData("CPU", "x86_64");
                imp.SetEditorData("OS", "Windows");
                imp.SaveAndReimport();
            }
        }

        private static void SetupLayers()
        {
            var tm = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (tm == null || tm.Length == 0) { Debug.LogWarning("TagManager not found"); return; }
            var so = new SerializedObject(tm[0]);
            var layers = so.FindProperty("layers");
            if (layers == null || !layers.isArray) return;
            for (int i = 0; i < LayerNames.Length; i++)
            {
                int idx = 8 + i;
                if (idx < layers.arraySize)
                {
                    var el = layers.GetArrayElementAtIndex(idx);
                    if (el != null) el.stringValue = LayerNames[i];
                }
            }
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
        }

        private static void SetupPlayerSettings()
        {
            PlayerSettings.companyName = "PatrolR&D";
            PlayerSettings.productName = "Patrol";
            PlayerSettings.defaultScreenWidth = 1920;
            PlayerSettings.defaultScreenHeight = 1080;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultIsNativeResolution = false;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.colorSpace = ColorSpace.Gamma;
            QualitySettings.antiAliasing = 4;
            QualitySettings.shadowDistance = 68f;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowCascades = 4;
            QualitySettings.vSyncCount = 0;
            QualitySettings.skinWeights = SkinWeights.FourBones;
            AssetDatabase.SaveAssets();
        }

        public static void VerifySceneExists()
        {
            bool ok = File.Exists(ScenePath);
            Debug.Log("[PatrolV2Builder] Scene exists=" + ok);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
