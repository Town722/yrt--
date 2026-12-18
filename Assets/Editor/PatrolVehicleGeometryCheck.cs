using System;
using System.IO;
using System.Text;
using PatrolV2;
using UnityEditor;
using UnityEngine;

namespace PatrolV2.EditorTools
{
    /// <summary>
    /// V2.5 antenna relocation visual/geometry evidence. Editor-only, does not change runtime code,
    /// navigation algorithms, thresholds, vehicle profiles, or the saved vehicle prefab.
    /// Run via Unity batchmode -executeMethod PatrolV2.EditorTools.PatrolVehicleGeometryCheck.Capture.
    /// </summary>
    public static class PatrolVehicleGeometryCheck
    {
        private const string PrefabPath = "Assets/Prefabs/PatrolRobot_V2.prefab";

        public static void Capture()
        {
            string outDir = ArgValue("-out", "Docs/Evidence/V25/antenna_front_geometry");
            if (!Path.IsPathRooted(outDir))
                outDir = Path.Combine(Directory.GetCurrentDirectory(), outDir);
            Directory.CreateDirectory(outDir);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab == null) throw new FileNotFoundException(PrefabPath);

            var root = UnityEngine.Object.Instantiate(prefab);
            root.name = "GeometryCheckInstance";
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

            var ctrl = root.GetComponent<VehiclePhysicsController>();
            if (ctrl == null) throw new InvalidOperationException("VehiclePhysicsController missing");
            ctrl.useDefaultDL = false;
            ctrl.profileIndex = 3;
            ctrl.profileOverrideId = "FIELD_AKM_12_8KG";
            ctrl.ApplyProfile(3);
            Physics.SyncTransforms();

            // Neutral studio floor and light, created only in this temporary editor scene.
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "CaptureFloor";
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(0.35f, 1f, 0.35f);
            var floorMat = new Material(Shader.Find("Standard"));
            floorMat.color = new Color(0.62f, 0.60f, 0.55f);
            floor.GetComponent<MeshRenderer>().sharedMaterial = floorMat;

            var lightGo = new GameObject("CaptureSun");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.25f;
            lightGo.transform.rotation = Quaternion.Euler(42f, -35f, 0f);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.57f, 0.60f);

            var camGo = new GameObject("CaptureCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.78f, 0.80f, 0.82f);
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 20f;

            var target = new Vector3(0f, 0.285f, 0.15935f);
            int w = 1400, h = 900;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 4;
            cam.targetTexture = rt;

            CaptureView(cam, rt, target, new Vector3(0f, 0.10f, 1.35f), 0.355f,
                Path.Combine(outDir, "front_plusZ.png"));
            CaptureView(cam, rt, target, new Vector3(0f, 0.10f, -1.35f), 0.355f,
                Path.Combine(outDir, "rear_minusZ.png"));
            CaptureView(cam, rt, target, new Vector3(1.35f, 0.10f, 0f), 0.365f,
                Path.Combine(outDir, "right_plusX.png"));
            CaptureView(cam, rt, target, new Vector3(-1.35f, 0.10f, 0f), 0.365f,
                Path.Combine(outDir, "left_minusX.png"));
            CaptureView(cam, rt, target, new Vector3(1.05f, 0.72f, 1.10f), 0.430f,
                Path.Combine(outDir, "front_right_perspective.png"), false, 42f);

            string json = BuildJson(root, ctrl);
            File.WriteAllText(Path.Combine(outDir, "geometry_check.json"), json, Encoding.UTF8);
            Debug.Log("[VehicleGeometryCheck] wrote " + outDir);

            cam.targetTexture = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(floor);
            UnityEngine.Object.DestroyImmediate(lightGo);
            UnityEngine.Object.DestroyImmediate(camGo);
            EditorApplication.Exit(0);
        }

        private static void CaptureView(Camera cam, RenderTexture rt, Vector3 target, Vector3 offset,
            float orthoSize, string path, bool ortho = true, float fov = 40f)
        {
            cam.orthographic = ortho;
            cam.orthographicSize = orthoSize;
            cam.fieldOfView = fov;
            cam.transform.position = target + offset;
            cam.transform.rotation = Quaternion.LookRotation(target - cam.transform.position, Vector3.up);
            cam.Render();

            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            RenderTexture.active = null;
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static string BuildJson(GameObject root, VehiclePhysicsController ctrl)
        {
            Bounds renderBounds = new Bounds();
            bool hasR = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r is MeshRenderer || r is SkinnedMeshRenderer)
                {
                    if (!hasR) { renderBounds = r.bounds; hasR = true; }
                    else renderBounds.Encapsulate(r.bounds);
                }
            }

            var box = ctrl.collisionProxy != null ? ctrl.collisionProxy.GetComponent<BoxCollider>() : null;
            Bounds cb = box != null ? box.bounds : new Bounds();
            var profile = ctrl.profile;

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"profile\": \"" + profile.id + "\",");
            sb.AppendLine("  \"coordinate_frame\": \"rear axle ground origin; +X vehicle right; +Z forward; +Y up\",");
            sb.AppendLine("  \"antenna_targets_m\": {\"left_x_negative\": 0.570, \"right_x_positive\": 0.500, \"upright\": true},");
            sb.AppendLine("  \"antenna_mount_logical_z_m\": {\"left\": 0.274, \"right\": 0.298, \"x_abs\": 0.104},");
            sb.AppendLine("  \"renderer_world_bounds_mm\": " + BoundsJson(renderBounds, hasR) + ",");
            sb.AppendLine("  \"collider_world_bounds_mm\": " + BoundsJson(cb, box != null) + ",");
            if (box != null)
            {
                sb.AppendLine("  \"collider_local_size_m\": [" + F(box.size.x) + "," + F(box.size.y) + "," + F(box.size.z) + "],");
                sb.AppendLine("  \"collider_local_center_m\": [" + F(box.center.x) + "," + F(box.center.y) + "," + F(box.center.z) + "],");
            }
            sb.AppendLine("  \"camera_optical_world_m\": " + VecJson(ctrl.transform.Find("AlgCamera") != null ? ctrl.transform.Find("AlgCamera").position : Vector3.zero) + ",");
            sb.AppendLine("  \"wheelbase_m\": " + F(profile.wheelbase) + ",");
            sb.AppendLine("  \"track_m\": " + F(profile.track) + ",");
            sb.AppendLine("  \"body_spec_m\": [" + F(profile.bodyWidth) + "," + F(profile.bodyHeight) + "," + F(profile.bodyLength) + "],");
            sb.AppendLine("  \"antenna_has_dedicated_collider\": false,");
            sb.AppendLine("  \"note\": \"Antennas are visual submesh geometry only; body BoxCollider remains field chassis envelope and is not extended to 570 mm antenna tips.\"");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BoundsJson(Bounds b, bool valid)
        {
            if (!valid) return "null";
            return "{\"min_mm\":[" + F(b.min.x * 1000) + "," + F(b.min.y * 1000) + "," + F(b.min.z * 1000) +
                   "],\"max_mm\":[" + F(b.max.x * 1000) + "," + F(b.max.y * 1000) + "," + F(b.max.z * 1000) +
                   "],\"size_mm\":[" + F(b.size.x * 1000) + "," + F(b.size.y * 1000) + "," + F(b.size.z * 1000) + "]}";
        }

        private static string VecJson(Vector3 v)
        {
            return "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";
        }

        private static string F(float v)
        {
            return v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string ArgValue(string key, string def)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == key) return args[i + 1];
            return def;
        }
    }
}
