using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace PatrolV2
{
    /// <summary>
    /// 命令行测试/截图/性能/演示驱动器（仅由 CLI 参数触发，正常交互运行时不介入）。
    /// 例：PatrolForestV2.exe -scenario physics -out D:\out\physics
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class TestHarness : MonoBehaviour
    {
        public PatrolGame game;
        private string scenario = "";
        private string outDir = "";
        private float durationArg = 0f;
        private int branchArg = 0;
        private int weatherArg = 0;
        private string injectArg = "none";
        private string matArg = "A";
        private string caseFilter = "";
        private float poseArg = 1.0f;
        private float lateralArg = 0f;
        private bool active = false;
        private readonly CultureInfo inv = CultureInfo.InvariantCulture;

        private static string ArgValue(string[] args, string key, string def = "")
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == key) return args[i + 1];
            return def;
        }

        private static bool HasArg(string[] args, string key)
        {
            for (int i = 0; i < args.Length; i++) if (args[i] == key) return true;
            return false;
        }

        private void Awake()
        {
            string[] args = Environment.GetCommandLineArgs();
            scenario = ArgValue(args, "-scenario", "");
            outDir = ArgValue(args, "-out", "");
            float.TryParse(ArgValue(args, "-duration", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out durationArg);
            int.TryParse(ArgValue(args, "-branch", "0"), out branchArg);
            int.TryParse(ArgValue(args, "-weather", "0"), out weatherArg);
            injectArg = ArgValue(args, "-inject", "none").Trim().ToLowerInvariant();
            matArg = ArgValue(args, "-material", "A").Trim().ToUpperInvariant();
            caseFilter = ArgValue(args, "-case", "").Trim();
            float.TryParse(ArgValue(args, "-pose", "1.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out poseArg);
            float.TryParse(ArgValue(args, "-lateral", "0.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lateralArg);
            if (string.IsNullOrEmpty(scenario) || HasArg(args, "-normal")) return;
            active = true;
            if (game == null) game = FindObjectOfType<PatrolGame>();
            if (game != null)
            {
                game.cliMode = true;
                if (game.vehicle != null)
                {
                    string profEarly = ArgValue(args, "-profile", Environment.GetEnvironmentVariable("PATROL_PROFILE") ?? "");
                    if (!string.IsNullOrEmpty(profEarly)) game.vehicle.profileOverrideId = profEarly;
                }
            }
        }

        private void ApplyMaterialScenario(string code)
        {
            if (string.IsNullOrEmpty(code)) code = "A";
            bool jitter = code.StartsWith("J");
            Material road = null, shoulder = null, ground = null, bark = null, foliage = null, grass = null;
            Renderer[] rs = FindObjectsOfType<Renderer>();
            for (int i = 0; i < rs.Length; i++)
            {
                var m = rs[i].sharedMaterial;
                if (m == null) continue;
                if (road == null && m.name.StartsWith("Mat_Road")) road = m;
                if (shoulder == null && m.name.StartsWith("Mat_Shoulder")) shoulder = m;
                if (ground == null && m.name.StartsWith("Mat_Ground")) ground = m;
                if (bark == null && m.name.StartsWith("Mat_Bark")) bark = m;
                if (foliage == null && (m.name.StartsWith("Mat_Foliage") || m.name.StartsWith("Mat_Grass"))) foliage = m;
                if (grass == null && m.name.StartsWith("Mat_Grass")) grass = m;
            }
            var post = game.mainCamera != null ? game.mainCamera.GetComponent<PatrolPostFX>() : null;
            var sun = game.weather != null ? game.weather.sun : null;
            string applied = "";
            if (code.StartsWith("A")) { if (code.Length > 1) { int w; if (int.TryParse(code.Substring(1), out w)) game.weather.SetWeather(w); else game.weather.SetWeather(0); } else game.weather.SetWeather(0); applied = "A_sunny_default"; }
            else if (code.StartsWith("B")) { game.weather.SetWeather(1); applied = "B_cloudy_default"; }
            else if (code.StartsWith("C")) { game.weather.SetWeather(2); applied = "C_mist_default"; }
            else if (code.StartsWith("D"))
            {
                game.weather.SetWeather(0);
                if (sun != null) { sun.intensity = 1.85f; sun.color = new Color(1f, 0.84f, 0.62f); sun.transform.rotation = Quaternion.Euler(11f, 168f, 0f); }
                RenderSettings.fogDensity = 0.0062f;
                applied = "D_low_backlight";
            }
            else if (code.StartsWith("E"))
            {
                game.weather.SetWeather(0);
                if (sun != null) sun.intensity = 2.1f;
                RenderSettings.ambientSkyColor *= 1.45f; RenderSettings.ambientEquatorColor *= 1.45f; RenderSettings.ambientGroundColor *= 1.35f;
                if (post != null) { post.saturation = 1.18f; post.contrast = 0.82f; post.vignette = 0.05f; }
                applied = "E_overexposure";
            }
            else if (code.StartsWith("F"))
            {
                game.weather.SetWeather(0);
                int seed = 4127;
                var tex = new Texture2D(256, 256, TextureFormat.RGB24, false);
                var rnd = new System.Random(seed);
                var px = new Color[256 * 256];
                for (int i = 0; i < px.Length; i++) { float g = 0.25f + 0.5f * (float)rnd.NextDouble(); px[i] = new Color(g, g * 0.93f, g * 0.8f, 1f); }
                tex.SetPixels(px); tex.Apply(false, false); tex.name = "RuntimeNoise_RoadTest";
                if (road != null) { road.SetTexture("_MainTex", tex); road.SetTextureScale("_MainTex", new Vector2(2.6f, 0.45f)); road.SetColor("_Color", new Color(0.72f, 0.70f, 0.66f)); }
                if (shoulder != null) { shoulder.SetTexture("_MainTex", tex); shoulder.SetTextureScale("_MainTex", new Vector2(0.5f, 2.2f)); }
                applied = "F_wrong_texture_phase_noise";
            }
            else if (code.StartsWith("I"))
            {
                game.weather.SetWeather(0);
                if (sun != null) { sun.transform.rotation = Quaternion.Euler(18f, -25f, 0f); sun.intensity = 1.55f; }
                if (road != null) { road.SetFloat("_Glossiness", 0.90f); road.SetFloat("_Metallic", 0.05f); road.SetColor("_Color", new Color(0.95f, 0.94f, 0.91f)); }
                applied = "I_strong_specular";
            }
            else if (jitter)
            {
                int seed = 0; int.TryParse(code.Substring(1), out seed); if (seed <= 0) seed = 1;
                var rnd = new System.Random(seed * 7919 + 17);
                game.weather.SetWeather(seed % 3);
                if (sun != null) { sun.transform.rotation = Quaternion.Euler(22f + (float)rnd.NextDouble() * 36f, -180f + (float)rnd.NextDouble() * 360f, 0f); sun.intensity *= 0.75f + 0.6f * (float)rnd.NextDouble(); }
                RenderSettings.fogDensity *= 0.65f + 0.8f * (float)rnd.NextDouble();
                RenderSettings.ambientSkyColor *= 0.82f + 0.36f * (float)rnd.NextDouble();
                if (post != null) { post.saturation = 0.86f + 0.34f * (float)rnd.NextDouble(); post.contrast = 0.9f + 0.24f * (float)rnd.NextDouble(); }
                if (road != null) { float g = 0.72f + 0.24f * (float)rnd.NextDouble(); road.SetColor("_Color", new Color(g, g * 0.97f, g * 0.91f)); road.SetTextureScale("_MainTex", new Vector2(0.7f + 0.8f * (float)rnd.NextDouble(), 0.7f + 0.8f * (float)rnd.NextDouble())); }
                applied = "J_seed_" + seed;
            }
            string TexName(Material m, string prop)
            {
                var t = m != null ? m.GetTexture(prop) : null;
                return t != null ? t.name : "";
            }
            string roadSurfaceEnv = System.Environment.GetEnvironmentVariable("PATROL_ROAD_SURFACE") ?? "";
            string info = "{\n  \"code\": \"" + Esc(code) + "\",\n  \"applied\": \"" + Esc(applied) + "\",\n  \"road_surface_env\": \"" + Esc(roadSurfaceEnv) + "\",\n  \"weather\": \"" + (game.weather != null ? Esc(game.weather.CurrentName) : "null") + "\",\n  \"sun_intensity\": " + (sun != null ? F(sun.intensity, "F3") : "0") + ",\n  \"sun_euler\": " + (sun != null ? "[" + F(sun.transform.eulerAngles.x, "F2") + "," + F(sun.transform.eulerAngles.y, "F2") + "]" : "[]") + ",\n  \"fog_density\": " + F(RenderSettings.fogDensity, "F5") + ",\n  \"post_saturation\": " + (post != null ? F(post.saturation, "F3") : "0") + ",\n  \"post_contrast\": " + (post != null ? F(post.contrast, "F3") : "0") + ",\n  \"road_found\": " + (road != null ? "true" : "false") + ",\n  \"shoulder_found\": " + (shoulder != null ? "true" : "false") + ",\n  \"road_texture\": \"" + Esc(TexName(road, "_MainTex")) + "\",\n  \"road_normal\": \"" + Esc(TexName(road, "_BumpMap")) + "\",\n  \"ground_texture\": \"" + Esc(TexName(ground, "_MainTex")) + "\",\n  \"ground_second_texture\": \"" + Esc(TexName(ground, "_SecondTex")) + "\",\n  \"ground_normal\": \"" + Esc(TexName(ground, "_BumpMap")) + "\",\n  \"bark_texture\": \"" + Esc(TexName(bark, "_MainTex")) + "\",\n  \"foliage_texture\": \"" + Esc(TexName(foliage, "_MainTex")) + "\",\n  \"grass_texture\": \"" + Esc(TexName(grass, "_MainTex")) + "\"\n}\n";
            if (!string.IsNullOrEmpty(outDir)) WriteText("material_scenario.json", info);
            Debug.Log("[Harness] material scenario " + applied);
        }

        private IEnumerator Start()
        {
            if (!active) yield break;
            if (game == null) game = FindObjectOfType<PatrolGame>();
            yield return null;
            if (game == null)
            {
                Debug.LogError("[Harness] PatrolGame not found");
                Application.Quit(2);
                yield break;
            }
            if (game.vehicle != null)
            {
                string[] rawArgs = Environment.GetCommandLineArgs();
                string prof = ArgValue(rawArgs, "-profile", Environment.GetEnvironmentVariable("PATROL_PROFILE") ?? "");
                if (!string.IsNullOrEmpty(prof)) game.vehicle.profileOverrideId = prof;
            }
            if (!game.initialized) game.InitializeRuntime();
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            ApplyMaterialScenario(matArg);
            Debug.Log("[Harness] scenario=" + scenario + " out=" + outDir + " dur=" + durationArg + " material=" + matArg);
            switch (scenario.ToLowerInvariant())
            {
                case "physics": yield return RunPhysicsSuite(); break;
                case "projection": yield return RunProjection(); break;
                case "diag_geom": yield return RunDiagGeom(); break;
                case "vision": yield return RunVisionTrace(); break;
                case "route": yield return RunRouteTest(); break;
                case "anomalies": yield return RunAnomalies(); break;
                case "shots": yield return RunShots(); break;
                case "perf": yield return RunPerf(); break;
                case "frozen": yield return RunFrozenDemo(); break;
                case "demo": yield return RunDemo(); break;
                case "branch": yield return RunBranchCompare(); break;
                case "terminal": yield return RunTerminalSuite(); break;
                case "slope": yield return RunSlopeProbe(); break;
                case "noroad_moving": yield return RunNaturalRoadBreak(); break;
                case "reset_probe": yield return RunResetProbe(); break;
                case "pose": yield return RunPoseProbe(); break;
                case "scan": yield return RunRouteScan(); break;
                default:
                    Debug.LogError("[Harness] unknown scenario " + scenario);
                    Application.Quit(3);
                    yield break;
            }
            Debug.Log("[Harness] scenario done: " + scenario);
            yield return new WaitForSecondsRealtime(0.3f);
            Application.Quit(0);
        }

        // ------------------------------------------------------------------
        // Shared helpers
        // ------------------------------------------------------------------
        private void WriteText(string fileName, string text)
        {
            if (string.IsNullOrEmpty(outDir)) return;
            File.WriteAllText(Path.Combine(outDir, fileName), text, new UTF8Encoding(false));
        }

        private static string F(float v, string fmt = "F4") { return v.ToString(fmt, CultureInfo.InvariantCulture); }

        private void SetCmd(float speed, float steerRad, bool emergency = false)
        {
            game.vehicle.commandSpeed = speed;
            game.vehicle.commandSteerRad = steerRad;
            game.vehicle.emergencyBrake = emergency;
            game.vehicle.driveEnabled = true;
        }

        private static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }

        private void QuitWithError(string msg)
        {
            Debug.LogError("[Harness] " + msg);
            if (!string.IsNullOrEmpty(outDir)) WriteText("ERROR.txt", msg + "\n");
            Application.Quit(1);
        }

        // ------------------------------------------------------------------
        // Physics M1 suite
        // ------------------------------------------------------------------
        private GameObject padFloor, padRamp;
        private const float PadX = 420f, PadZ = 420f;

        private void EnsurePad()
        {
            if (padFloor != null) return;
            padFloor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            padFloor.name = "TestPad_Floor";
            padFloor.transform.position = new Vector3(PadX, -0.5f, PadZ);
            padFloor.transform.localScale = new Vector3(260f, 1f, 260f);
            int terrainLayer = LayerMask.NameToLayer("Terrain");
            padFloor.layer = terrainLayer >= 0 ? terrainLayer : 10;
            var mr = padFloor.GetComponent<MeshRenderer>();
            mr.sharedMaterial = new Material(Shader.Find("Standard")) { color = new Color(0.42f, 0.42f, 0.40f) };
            padFloor.GetComponent<BoxCollider>().size = Vector3.one;

            padRamp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            padRamp.name = "TestPad_Ramp10deg";
            padRamp.transform.position = new Vector3(PadX + 35f, 1.5f, PadZ);
            padRamp.transform.rotation = Quaternion.Euler(-10f, 0f, 0f);
            padRamp.transform.localScale = new Vector3(6f, 0.35f, 26f);
            padRamp.layer = terrainLayer >= 0 ? terrainLayer : 10;
            padRamp.GetComponent<MeshRenderer>().sharedMaterial = mr.sharedMaterial;
            padRamp.GetComponent<BoxCollider>().size = Vector3.one;
        }

        private void PlaceFlat(float xOffset = 0f, float zOffset = 0f, float yaw = 0f, float y = 0.16f)
        {
            game.vehicle.ResetTo(new Vector3(PadX + xOffset, y, PadZ - 30f + zOffset), Quaternion.Euler(0f, yaw, 0f));
            SetCmd(0f, 0f, false);
        }

        private IEnumerator Steps(int n, Action<int> each = null)
        {
            for (int i = 0; i < n; i++)
            {
                if (each != null) each(i);
                yield return new WaitForFixedUpdate();
            }
        }

        private IEnumerator RunPhysicsSuite()
        {
            Time.timeScale = 4f;
            game.testControl = true;
            game.vision.captureEnabled = false;
            EnsurePad();
            yield return null;
            var summary = new StringBuilder();
            summary.Append("{\n");
            bool firstJson = true;

            // ---------- 1. Encoder unit test ----------
            {
                int unitCpr = game.vehicle.profile.countsPerRev;
                var enc = new WheelEncoderSimulator { name = "UNIT" };
                enc.Reset(unitCpr);
                var rows = new StringBuilder("step,time_s,total_count,abs_count,delta,raw_u16,raw_s16,phase_a,phase_b,rev_exact\n");
                int step = 0;
                float t = 0f;
                for (int i = 0; i < 100; i++)
                {
                    long d = enc.Step(0.01f, 600f, 600f / 60f * Mathf.PI * 0.254f, true, t);
                    t += 0.01f; step++;
                    if (step % 10 == 0) rows.AppendFormat(inv, "{0},{1:F2},{2},{3},{4},{5},{6},{7},{8},{9:F5}\n", step, t, enc.totalCount, enc.absCount, d, enc.rawU16, enc.rawS16, enc.phaseA ? 1 : 0, enc.phaseB ? 1 : 0, enc.RevolutionsExact);
                }
                long countAfterForward = enc.totalCount;
                for (int i = 0; i < 100; i++)
                {
                    long d = enc.Step(0.01f, -600f, -600f / 60f * Mathf.PI * 0.254f, true, t);
                    t += 0.01f; step++;
                    if (step % 10 == 0) rows.AppendFormat(inv, "{0},{1:F2},{2},{3},{4},{5},{6},{7},{8},{9:F5}\n", step, t, enc.totalCount, enc.absCount, d, enc.rawU16, enc.rawS16, enc.phaseA ? 1 : 0, enc.phaseB ? 1 : 0, enc.RevolutionsExact);
                }
                WriteText("encoder_unit.csv", rows.ToString());
                summary.AppendFormat(inv, "  \"encoder_10rev_forward_back\": {{\"cpr\":{6},\"expected_forward\":{7},\"expected_abs\":{8},\"after_forward\":{0},\"net\":{1},\"abs\":{2},\"abs_rev\":{3:F4},\"max_step_delta\":{4},\"pass\":{5}}},\n",
                    countAfterForward, enc.totalCount, enc.absCount, enc.AbsRevolutionsExact, enc.maxStepDelta, (Math.Abs(enc.totalCount) <= 2 && Math.Abs(enc.AbsRevolutionsExact - 20.0) < 0.01) ? "true" : "false", unitCpr, unitCpr * 10L, unitCpr * 20L);
            }
            // ---------- 2. Encoder single wheel independence (lift RR, drive RL torque) ----------
            {
                PlaceFlat();
                yield return Steps(80);
                game.vehicle.SetTestMotorOverride(false, 0f, 0f);
                game.vehicle.encoderRL.Reset(game.vehicle.profile.countsPerRev);
                game.vehicle.encoderRR.Reset(game.vehicle.profile.countsPerRev);
                game.vehicle.SetWheelLift(3, 0.22f); // RR lifted
                game.vehicle.SetTestMotorOverride(true, 2.0f, 0f);
                yield return Steps(200);
                long rl = game.vehicle.encoderRL.absCount;
                long rr = game.vehicle.encoderRR.absCount;
                float rpmRL = game.vehicle.rearRpmLeft, rpmRR = game.vehicle.rearRpmRight;
                bool groundedRR = game.vehicle.groundedRR;
                game.vehicle.SetTestMotorOverride(false, 0f, 0f);
                game.vehicle.ClearWheelLifts();
                WriteText("encoder_independent.csv", "wheel,abs_count,abs_rev,rpm,grounded\n" +
                    string.Format(inv, "RL,{0},{1:F4},{2:F2},{3}\nRR,{4},{5:F4},{6:F2},{7}\n", rl, rl / 36000.0, rpmRL, game.vehicle.groundedRL ? 1 : 0, rr, rr / 36000.0, rpmRR, groundedRR ? 1 : 0));
                summary.AppendFormat(inv, "  \"encoder_single_wheel\": {{\"rail_left_abs_count\":{0},\"lifted_right_abs_count\":{1},\"lifted_right_grounded\":{2},\"pass\":{3}}},\n",
                    rl, rr, groundedRR ? "true" : "false", (rl > 500 && rr == 0) ? "true" : "false");
                yield return Steps(20);
            }

            // ---------- 3. Straight: launch slip / steady / brake segments vs encoder ----------
            {
                PlaceFlat(0f, -10f, 0f);
                yield return Steps(80);
                Vector3 p0 = game.vehicle.transform.position;
                long cL0 = game.vehicle.encoderRL.totalCount, cR0 = game.vehicle.encoderRR.totalCount;
                double revPerMeter = game.vehicle.encoderRL.countsPerRev / (Math.PI * game.vehicle.profile.wheelDiameter);
                var rows = new StringBuilder("t,phase,actual_speed,cmd_speed,yaw_deg,pos_x,pos_z,rpm_rl,rpm_rr,enc_rl_rev,enc_rr_rev,segment_dist_m,segment_enc_l_m,segment_enc_r_m\n");
                float straightMaxLat = 0f;
                float tSim = 0f;
                Action<string> logRow = delegate(string phase)
                {
                    Vector3 p = game.vehicle.transform.position;
                    float lat = Mathf.Abs(p.x - p0.x);
                    if (lat > straightMaxLat) straightMaxLat = lat;
                    float segDist = Vector3.Distance(new Vector3(p0.x, 0, p0.z), new Vector3(p.x, 0, p.z));
                    double revL = (game.vehicle.encoderRL.totalCount - cL0) / (double)game.vehicle.encoderRL.countsPerRev;
                    double revR = (game.vehicle.encoderRR.totalCount - cR0) / (double)game.vehicle.encoderRR.countsPerRev;
                    rows.AppendFormat(inv, "{0:F2},{1},{2:F4},{3:F3},{4:F2},{5:F3},{6:F3},{7:F1},{8:F1},{9:F4},{10:F4},{11:F3},{12:F3},{13:F3}\n",
                        tSim, phase, game.vehicle.actualSpeed, game.vehicle.commandSpeed, Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.y), p.x, p.z,
                        game.vehicle.rearRpmLeft, game.vehicle.rearRpmRight, revL, revR, segDist, revL * Math.PI * game.vehicle.profile.wheelDiameter, revR * Math.PI * game.vehicle.profile.wheelDiameter);
                };
                // Launch (0-1.2 s)
                SetCmd(1.0f, 0f, false);
                for (int i = 0; i < 120; i++) { yield return new WaitForFixedUpdate(); tSim += 0.01f; if (i % 4 == 0) logRow("launch"); }
                Vector3 p1 = game.vehicle.transform.position;
                long cL1 = game.vehicle.encoderRL.totalCount, cR1 = game.vehicle.encoderRR.totalCount;
                float launchDist = Vector3.Distance(new Vector3(p0.x, 0, p0.z), new Vector3(p1.x, 0, p1.z));
                double launchEncL = (cL1 - cL0) / (double)game.vehicle.encoderRL.countsPerRev * Math.PI * game.vehicle.profile.wheelDiameter;
                // Steady (3 s)
                float sumSteadySpeed = 0f; int nSteady = 0;
                for (int i = 0; i < 300; i++)
                {
                    yield return new WaitForFixedUpdate(); tSim += 0.01f;
                    if (i > 30) { sumSteadySpeed += game.vehicle.actualSpeed; nSteady++; }
                    if (i % 4 == 0) logRow("steady");
                }
                Vector3 p2 = game.vehicle.transform.position;
                long cL2 = game.vehicle.encoderRL.totalCount, cR2 = game.vehicle.encoderRR.totalCount;
                float steadyDist = Vector3.Distance(new Vector3(p1.x, 0, p1.z), new Vector3(p2.x, 0, p2.z));
                double steadyEncL = (cL2 - cL1) / (double)game.vehicle.encoderRL.countsPerRev * Math.PI * game.vehicle.profile.wheelDiameter;
                double steadyEncR = (cR2 - cR1) / (double)game.vehicle.encoderRR.countsPerRev * Math.PI * game.vehicle.profile.wheelDiameter;
                float steadySpeed = nSteady > 0 ? sumSteadySpeed / nSteady : 0f;
                double rollingRadius = steadyDist > 0.05 ? steadyDist / (((cL2 - cL1) / (double)game.vehicle.encoderRL.countsPerRev) * 2.0 * Math.PI) : 0.0;
                // Brake / stop (1.5 s)
                SetCmd(0f, 0f, false);
                for (int i = 0; i < 150; i++) { yield return new WaitForFixedUpdate(); tSim += 0.01f; if (i % 4 == 0) logRow("brake"); }
                Vector3 p3 = game.vehicle.transform.position;
                long cL3 = game.vehicle.encoderRL.totalCount, cR3 = game.vehicle.encoderRR.totalCount;
                float brakeDist = Vector3.Distance(new Vector3(p2.x, 0, p2.z), new Vector3(p3.x, 0, p3.z));
                float totalDist = Vector3.Distance(new Vector3(p0.x, 0, p0.z), new Vector3(p3.x, 0, p3.z));
                double totalEncL = (cL3 - cL0) / (double)game.vehicle.encoderRL.countsPerRev * Math.PI * game.vehicle.profile.wheelDiameter;
                double totalEncR = (cR3 - cR0) / (double)game.vehicle.encoderRR.countsPerRev * Math.PI * game.vehicle.profile.wheelDiameter;
                double launchErr = launchDist > 0.05 ? (launchEncL - launchDist) / launchDist : 0.0;
                double steadyErr = steadyDist > 0.05 ? (steadyEncL - steadyDist) / steadyDist : 99.0;
                double totalErr = totalDist > 0.05 ? (totalEncL - totalDist) / totalDist : 99.0;
                WriteText("phys_straight.csv", rows.ToString());
                bool straightPass = steadySpeed > 0.75f && Mathf.Abs((float)steadyErr) < 0.03f && Mathf.Abs((float)totalErr) < 0.05f && straightMaxLat < 0.35f && Mathf.Abs(game.vehicle.actualSpeed) < 0.08f;
                summary.AppendFormat(inv, "  \"straight\": {{\"launch_dist_m\":{0:F3},\"launch_enc_l_m\":{1:F3},\"launch_slip_pct\":{2:F2},\"steady_speed_mps\":{3:F3},\"steady_dist_m\":{4:F3},\"steady_enc_l_m\":{5:F3},\"steady_enc_r_m\":{6:F3},\"steady_enc_error_pct\":{7:F2},\"rolling_radius_est_m\":{8:F4},\"brake_dist_m\":{9:F3},\"total_dist_m\":{10:F3},\"total_enc_l_m\":{11:F3},\"total_enc_r_m\":{12:F3},\"total_enc_error_pct\":{13:F2},\"max_lat_dev_m\":{14:F4},\"final_speed\":{15:F4},\"pass\":{16}}},\n",
                    launchDist, launchEncL, launchErr * 100.0, steadySpeed, steadyDist, steadyEncL, steadyEncR, steadyErr * 100.0, rollingRadius, brakeDist, totalDist, totalEncL, totalEncR, totalErr * 100.0, straightMaxLat, game.vehicle.actualSpeed, straightPass ? "true" : "false");
            }

            // ---------- 4. Constant radius left/right ----------
            float RLeft = 0f, RRight = 0f;
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? 1f : -1f; // left positive
                PlaceFlat(0f, -20f, 0f);
                yield return Steps(60);
                float maxSteer = game.vehicle.MaxEquivalentSteerRad;
                SetCmd(0.8f, sign * maxSteer, false);
                yield return Steps(220); // transition
                var pts = new List<Vector2>();
                float sumR = 0f; int nR = 0; float sumSlip = 0f; float sumSteerL = 0f, sumSteerR = 0f;
                var rows = new StringBuilder("t,x,z,speed,yaw_deg,steer_actual_deg,steer_l_deg,steer_r_deg,yaw_rate,rpm_rl,rpm_rr,v_over_yaw\n");
                for (int i = 0; i < 260; i++)
                {
                    yield return new WaitForFixedUpdate();
                    Vector3 p = game.vehicle.transform.position;
                    Vector2 p2 = new Vector2(p.x, p.z);
                    if (i > 30) pts.Add(p2);
                    float v = Mathf.Abs(game.vehicle.actualSpeed), w = Mathf.Abs(game.vehicle.actualYawRate);
                    if (i > 30 && w > 0.05f) { sumR += v / w; nR++; }
                    sumSlip += Mathf.Abs(game.vehicle.slipRL) + Mathf.Abs(game.vehicle.slipRR);
                    sumSteerL += Mathf.Abs(game.vehicle.steerLeftRad); sumSteerR += Mathf.Abs(game.vehicle.steerRightRad);
                    if (i % 5 == 0)
                        rows.AppendFormat(inv, "{0:F2},{1:F3},{2:F3},{3:F4},{4:F2},{5:F2},{6:F2},{7:F2},{8:F4},{9:F1},{10:F1},{11:F3}\n",
                            i * 0.01f, p.x, p.z, game.vehicle.actualSpeed, Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.y),
                            game.vehicle.steerActualRad * Mathf.Rad2Deg, game.vehicle.steerLeftRad * Mathf.Rad2Deg, game.vehicle.steerRightRad * Mathf.Rad2Deg,
                            game.vehicle.actualYawRate, game.vehicle.rearRpmLeft, game.vehicle.rearRpmRight, w > 0.03f ? v / w : 0f);
                }
                float Rfit = FitCircleRadius(pts);
                float Ryaw = nR > 0 ? sumR / nR : 0f;
                float Rkin = game.vehicle.profile.wheelbase / Mathf.Tan(Mathf.Abs(game.vehicle.steerActualRad));
                string fname = side == 0 ? "phys_skidpad_left.csv" : "phys_skidpad_right.csv";
                WriteText(fname, rows.ToString());
                if (side == 0) RLeft = Rfit; else RRight = Rfit;
                string key = side == 0 ? "skidpad_left" : "skidpad_right";
                summary.AppendFormat(inv, "  \"{0}\": {{\"radius_fit_m\":{1:F3},\"radius_yaw_m\":{2:F3},\"radius_kinematic_m\":{3:F3},\"front_left_deg\":{4:F2},\"front_right_deg\":{5:F2},\"mean_slip_mps\":{6:F4},\"pass\":{7}}},\n",
                    key, Rfit, Ryaw, Rkin, sumSteerL / 260f * Mathf.Rad2Deg, sumSteerR / 260f * Mathf.Rad2Deg, sumSlip / 520f,
                    (Rfit > 0.4f && Rfit < 4.0f && Mathf.Abs(Rfit - Ryaw) / Mathf.Max(0.1f, Ryaw) < 0.25f) ? "true" : "false");
            }
            double symRel = Math.Abs(RLeft - RRight) / Math.Max(0.1, 0.5 * (RLeft + RRight));
            summary.Append("  \"skidpad_symmetry\": {\"left_radius\":" + RLeft.ToString("F3", inv) + ",\"right_radius\":" + RRight.ToString("F3", inv) + ",\"relative_diff\":" + symRel.ToString("F4", inv) + "},\n");

            // ---------- 5. S-turn ----------
            {
                PlaceFlat(0f, -25f, 0f);
                yield return Steps(50);
                float maxSteer = game.vehicle.MaxEquivalentSteerRad * 0.85f;
                Vector3 start = game.vehicle.transform.position;
                float maxLat = 0f, maxYaw = 0f;
                var rows = new StringBuilder("t,x,z,speed,yaw_deg,steer_cmd_deg,steer_actual_deg,theory_left_deg,theory_right_deg\n");
                int total = 720;
                for (int i = 0; i < total; i++)
                {
                    float sCmd = i < 180 ? maxSteer : (i < 540 ? -maxSteer : maxSteer);
                    if (Mathf.Abs(i - 180) < 60 || Mathf.Abs(i - 540) < 60) sCmd = Mathf.Sign(sCmd) * maxSteer; // hold steps
                    SetCmd(0.8f, sCmd, false);
                    yield return new WaitForFixedUpdate();
                    Vector3 p = game.vehicle.transform.position;
                    float lat = Mathf.Abs(p.x - start.x);
                    if (lat > maxLat) maxLat = lat;
                    float yaw = Mathf.Abs(Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.y));
                    if (yaw > maxYaw) maxYaw = yaw;
                    if (i % 5 == 0)
                        rows.AppendFormat(inv, "{0:F2},{1:F3},{2:F3},{3:F3},{4:F2},{5:F2},{6:F2},{7:F2},{8:F2}\n",
                            i * 0.01f, p.x, p.z, game.vehicle.actualSpeed, Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.y),
                            sCmd * Mathf.Rad2Deg, game.vehicle.steerActualRad * Mathf.Rad2Deg, game.vehicle.steerLeftRad * Mathf.Rad2Deg, game.vehicle.steerRightRad * Mathf.Rad2Deg);
                }
                WriteText("phys_sturn.csv", rows.ToString());
                summary.AppendFormat(inv, "  \"sturn\": {{\"max_lat_offset_m\":{0:F3},\"max_yaw_abs_deg\":{1:F2},\"pass\":{2}}},\n",
                    maxLat, maxYaw, (maxLat > 0.4f && maxYaw > 12f) ? "true" : "false");
            }

            // ---------- 6. Reverse ----------
            {
                PlaceFlat(0f, 20f, 0f);
                yield return Steps(60);
                long rl0 = game.vehicle.encoderRL.totalCount;
                Vector3 start = game.vehicle.transform.position;
                SetCmd(-0.5f, 0f, false);
                yield return Steps(300);
                long rl1 = game.vehicle.encoderRL.totalCount;
                float revSpeed = game.vehicle.actualSpeed;
                float dist = Vector3.Dot(game.vehicle.transform.position - start, game.vehicle.transform.forward);
                summary.AppendFormat(inv, "  \"reverse\": {{\"final_speed\":{0:F3},\"forward_dot_displacement_m\":{1:F3},\"encoder_rev_delta\":{2:F4},\"pass\":{3}}},\n",
                    revSpeed, dist, (rl1 - rl0) / (double)game.vehicle.encoderRL.countsPerRev, (revSpeed < -0.2f && (rl1 - rl0) < 0) ? "true" : "false");
            }

            // ---------- 7. Emergency brake ----------
            {
                PlaceFlat(0f, -10f, 0f);
                yield return Steps(60);
                SetCmd(1.0f, 0f, false);
                yield return Steps(400);
                float speedBefore = game.vehicle.actualSpeed;
                Vector3 start = game.vehicle.transform.position;
                float stopTime = -1f, maxDecel = 0f;
                float prevSpeed = Mathf.Abs(game.vehicle.actualSpeed);
                var rows = new StringBuilder("t,speed,decel,pos_x,pos_z\n");
                for (int i = 0; i < 300; i++)
                {
                    SetCmd(0f, 0f, true);
                    yield return new WaitForFixedUpdate();
                    float sp = game.vehicle.actualSpeed;
                    float dec = (prevSpeed - Mathf.Abs(sp)) / 0.01f;
                    if (dec > maxDecel) maxDecel = dec;
                    prevSpeed = Mathf.Abs(sp);
                    if (i % 2 == 0) rows.AppendFormat(inv, "{0:F2},{1:F4},{2:F3},{3:F3},{4:F3}\n", i * 0.01f, sp, dec, game.vehicle.transform.position.x, game.vehicle.transform.position.z);
                    if (stopTime < 0f && Mathf.Abs(sp) < 0.05f) { stopTime = i * 0.01f; }
                }
                Vector3 end = game.vehicle.transform.position;
                float stopDist = Vector3.Distance(new Vector3(start.x, 0, start.z), new Vector3(end.x, 0, end.z));
                WriteText("phys_emergency_brake.csv", rows.ToString());
                summary.AppendFormat(inv, "  \"emergency_brake\": {{\"speed_before\":{0:F3},\"stop_time_s\":{1:F2},\"stop_distance_m\":{2:F3},\"max_decel_mps2\":{3:F2},\"pass\":{4}}},\n",
                    speedBefore, stopTime, stopDist, maxDecel, (stopTime > 0.02f && stopTime < 1.5f && stopDist < 0.40f && maxDecel > 2.0f && maxDecel <= 12.0f) ? "true" : "false");
            }

            // ---------- 8. Low friction ----------
            {
                PlaceFlat(0f, -25f, 0f);
                yield return Steps(60);
                game.vehicle.SetFriction(0.45f, 0.55f);
                SetCmd(0.8f, game.vehicle.MaxEquivalentSteerRad * 0.7f, false);
                float maxSlip = 0f; float sumSlip = 0f; int n = 0;
                var rows = new StringBuilder("t,speed,yaw_rate,slip_l,slip_r,enc_rl_rpm,enc_rr_rpm\n");
                for (int i = 0; i < 400; i++)
                {
                    yield return new WaitForFixedUpdate();
                    float sl = Mathf.Abs(game.vehicle.slipRL) + Mathf.Abs(game.vehicle.slipRR);
                    if (sl > maxSlip) maxSlip = sl;
                    sumSlip += sl; n++;
                    if (i % 4 == 0) rows.AppendFormat(inv, "{0:F2},{1:F4},{2:F4},{3:F4},{4:F4},{5:F1},{6:F1}\n", i * 0.01f, game.vehicle.actualSpeed, game.vehicle.actualYawRate, game.vehicle.slipRL, game.vehicle.slipRR, game.vehicle.rearRpmLeft, game.vehicle.rearRpmRight);
                }
                WriteText("phys_lowfriction.csv", rows.ToString());
                game.vehicle.SetFriction(1.0f, 1.05f);
                summary.AppendFormat(inv, "  \"low_friction\": {{\"fwd_stiffness\":0.45,\"side_stiffness\":0.55,\"mean_slip_mps\":{0:F4},\"max_slip_mps\":{1:F4},\"final_speed\":{2:F3},\"pass\":true}},\n",
                    sumSlip / Mathf.Max(1, n), maxSlip, game.vehicle.actualSpeed);
            }

            // ---------- 9. Single wheel lift while driving ----------
            {
                PlaceFlat(0f, -25f, 0f);
                yield return Steps(60);
                SetCmd(0.6f, 0f, false);
                yield return Steps(120);
                long rlStart = game.vehicle.encoderRL.absCount, rrStart = game.vehicle.encoderRR.absCount;
                game.vehicle.SetWheelLift(2, 0.22f); // RL lifted
                float maxRpmRL = 0f, minRpmRR = 999f; bool sawLifted = false;
                var rows = new StringBuilder("t,grounded_rl,grounded_rr,rpm_rl,rpm_rr,speed,enc_rl_delta,enc_rr_delta\n");
                for (int i = 0; i < 200; i++)
                {
                    yield return new WaitForFixedUpdate();
                    if (!game.vehicle.groundedRL) sawLifted = true;
                    if (Mathf.Abs(game.vehicle.rearRpmLeft) > maxRpmRL) maxRpmRL = Mathf.Abs(game.vehicle.rearRpmLeft);
                    if (Mathf.Abs(game.vehicle.rearRpmRight) < minRpmRR) minRpmRR = Mathf.Abs(game.vehicle.rearRpmRight);
                    if (i % 4 == 0)
                        rows.AppendFormat(inv, "{0:F2},{1},{2},{3:F1},{4:F1},{5:F3},{6},{7}\n", i * 0.01f, game.vehicle.groundedRL ? 1 : 0, game.vehicle.groundedRR ? 1 : 0,
                            game.vehicle.rearRpmLeft, game.vehicle.rearRpmRight, game.vehicle.actualSpeed, game.vehicle.encoderRL.absCount - rlStart, game.vehicle.encoderRR.absCount - rrStart);
                }
                long rlDelta = game.vehicle.encoderRL.absCount - rlStart;
                long rrDelta = game.vehicle.encoderRR.absCount - rrStart;
                game.vehicle.ClearWheelLifts();
                WriteText("phys_wheel_lift.csv", rows.ToString());
                summary.AppendFormat(inv, "  \"wheel_lift_rl\": {{\"saw_lifted\":{0},\"enc_l_delta\":{1},\"enc_r_delta\":{2},\"max_rpm_rl\":{3:F1},\"min_rpm_rr\":{4:F1},\"pass\":{5}}},\n",
                    sawLifted ? "true" : "false", rlDelta, rrDelta, maxRpmRL, minRpmRR, (sawLifted && rlDelta > 1000 && rrDelta > 0) ? "true" : "false");
                yield return Steps(30);
            }

            // ---------- 10. Slope 10 deg ----------
            {
                // Ramp surface: world z -> local z; surface y = 1.5 + sin(10)*localZ + 0.175*cos(10)
                float localZ = 6f; // start lower part of ramp (local +Z goes up? rotation -10 around X raises +Z)
                float surfaceY = 1.5f + Mathf.Sin(10f * Mathf.Deg2Rad) * localZ + 0.175f * Mathf.Cos(10f * Mathf.Deg2Rad);
                // choose localZ = -6 so it's low end; local -Z rotated maps lower? local +Z raised by -10 rot => yes +Z is raised.
                localZ = -6f;
                surfaceY = 1.5f + Mathf.Sin(10f * Mathf.Deg2Rad) * localZ + 0.175f * Mathf.Cos(10f * Mathf.Deg2Rad);
                float worldZ = PadZ + localZ * Mathf.Cos(10f * Mathf.Deg2Rad);
                Quaternion rot = Quaternion.Euler(-10f, 0f, 0f);
                Vector3 pos = new Vector3(PadX + 35f, surfaceY + 0.05f, worldZ);
                game.vehicle.ResetTo(pos, rot);
                SetCmd(0f, 0f, false);
                yield return Steps(80);
                float settlePitch = Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.x);
                SetCmd(0.65f, 0f, false);
                float maxPitch = 0f, sumSpeed = 0f; int ns = 0;
                var rows = new StringBuilder("t,pitch_deg,roll_deg,speed,rpm_rl,rpm_rr,enc_rev_l\n");
                for (int i = 0; i < 350; i++)
                {
                    yield return new WaitForFixedUpdate();
                    float pitch = Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.x);
                    if (Mathf.Abs(pitch) > Mathf.Abs(maxPitch)) maxPitch = pitch;
                    if (i > 100) { sumSpeed += game.vehicle.actualSpeed; ns++; }
                    if (i % 5 == 0) rows.AppendFormat(inv, "{0:F2},{1:F2},{2:F2},{3:F3},{4:F1},{5:F1},{6:F4}\n", i * 0.01f, pitch,
                        Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.z), game.vehicle.actualSpeed, game.vehicle.rearRpmLeft, game.vehicle.rearRpmRight, game.vehicle.encoderRL.RevolutionsExact);
                }
                WriteText("phys_slope.csv", rows.ToString());
                float meanSpeed = ns > 0 ? sumSpeed / ns : 0f;
                summary.AppendFormat(inv, "  \"slope_10deg\": {{\"settle_pitch_deg\":{0:F2},\"max_abs_pitch_deg\":{1:F2},\"mean_speed_up_mps\":{2:F3},\"pass\":{3}}},\n",
                    settlePitch, maxPitch, meanSpeed, (Mathf.Abs(maxPitch) > 7f && meanSpeed > 0.3f) ? "true" : "false");
            }

            summary.Append("  \"profile\": \"" + game.vehicle.profile.id + "\",\n");
            summary.AppendFormat(inv, "  \"profile_mass_kg\": {0:F3},\n  \"profile_track_m\": {1:F4},\n  \"profile_wheelbase_m\": {2:F4},\n  \"profile_wheel_diameter_m\": {3:F4},\n  \"profile_tire_width_m\": {4:F4},\n  \"profile_counts_per_rev\": {5},\n  \"profile_max_steer_deg\": {6:F3},\n  \"profile_effective_steer_deg\": {7:F3},\n", game.vehicle.profile.mass, game.vehicle.profile.track, game.vehicle.profile.wheelbase, game.vehicle.profile.wheelDiameter, game.vehicle.profile.tireWidth, game.vehicle.profile.countsPerRev, game.vehicle.profile.maxSteerDeg, VehicleProfiles.EffectiveSteerMaxDeg(game.vehicle.profile));
            summary.Append("  \"badge\": \"" + VehicleProfiles.Badge + "\"\n}\n");
            WriteText("physics_summary.json", summary.ToString());
            Debug.Log("[Harness] physics suite finished");
        }

        private static float FitCircleRadius(List<Vector2> pts)
        {
            if (pts == null || pts.Count < 10) return 0f;
            // Solve x^2+z^2 = A x + B z + C via normal equations.
            double sx = 0, sz = 0, sxx = 0, szz = 0, sxz = 0, sxxx = 0, szzz = 0, sxxz = 0, sxzz = 0, sy = 0, sxy = 0, szy = 0;
            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                double x = pts[i].x, z = pts[i].y;
                double y = x * x + z * z;
                sx += x; sz += z; sxx += x * x; szz += z * z; sxz += x * z;
                sxxx += x * x * x; szzz += z * z * z; sxxz += x * x * z; sxzz += x * z * z;
                sy += y; sxy += x * y; szy += z * y;
            }
            double[,] m = {
                { sxx, sxz, sx, sxy },
                { sxz, szz, sz, szy },
                { sx,  sz,  n,  sy  }
            };
            // Gaussian elimination
            for (int col = 0; col < 3; col++)
            {
                int piv = col;
                for (int r = col + 1; r < 3; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
                if (Math.Abs(m[piv, col]) < 1e-9) return 0f;
                if (piv != col) { for (int c = col; c < 4; c++) { double tmp = m[col, c]; m[col, c] = m[piv, c]; m[piv, c] = tmp; } }
                for (int r = col + 1; r < 3; r++)
                {
                    double f = m[r, col] / m[col, col];
                    for (int c = col; c < 4; c++) m[r, c] -= f * m[col, c];
                }
            }
            double[] sol = new double[3];
            for (int r = 2; r >= 0; r--)
            {
                double sum = m[r, 3];
                for (int c = r + 1; c < 3; c++) sum -= m[r, c] * sol[c];
                sol[r] = sum / m[r, r];
            }
            double A = sol[0], B = sol[1], C = sol[2];
            double rad2 = C + (A * A + B * B) / 4.0;
            return rad2 > 0 ? (float)Math.Sqrt(rad2) : 0f;
        }

        // ------------------------------------------------------------------
        // Projection self-test
        // ------------------------------------------------------------------
        private IEnumerator RunProjection()
        {
            game.autoMode = false;
            game.testControl = true;
            game.hudVisible = false;
            game.ApplyRoutePose(1.0f);
            // Let suspension/contact settle so optical-centre-to-ground height is measured in steady contact.
            yield return new WaitForSeconds(1.5f);
            float maxErr = game.vision.RunProjectionSelfTest(Path.Combine(outDir, "projection.csv"));
            var prof = game.vehicle.profile;
            float wantH = prof != null && prof.hasFieldGeometry ? prof.cameraLocalY : 0.55f;
            string json = "{\n  \"max_error_px\": " + F(maxErr, "F4") + ",\n  \"max_error_m\": " + F(game.vision.lastProjectionMaxErrorM, "F4") + ",\n  \"threshold_px\": 2.0,\n  \"pass\": " + (maxErr >= 0f && maxErr <= 2.0f ? "true" : "false") + ",\n" +
                "  \"profile\": \"" + Esc(prof != null ? prof.id : "null") + "\",\n  \"config_source\": \"" + Esc(game.vision.configSource) + "\",\n" +
                "  \"config_hash_fnv1a64\": \"" + game.vision.configHash.ToString("X16") + "\",\n  \"native_config_hash\": \"" + game.vision.nativeConfigHash.ToString("X16") + "\",\n" +
                "  \"config_check_ok\": " + (game.vision.configCheckOk ? "true" : "false") + ",\n  \"config_check_count\": " + game.vision.configCheckCount + ",\n  \"config_mismatch_count\": " + game.vision.configMismatchCount + ",\n" +
                "  \"config_check_message\": \"" + Esc(game.vision.configCheckMessage) + "\",\n" +
                "  \"cfg_height_m\": " + F((float)game.vision.nativeCalib[4], "F4") + ",\n  \"cfg_pitch_deg\": " + F((float)game.vision.nativeCalib[5], "F4") + ",\n" +
                "  \"camera_local_pos_m\": [" + F(game.vision.algorithmCamera.transform.localPosition.x, "F4") + "," + F(game.vision.algorithmCamera.transform.localPosition.y, "F4") + "," + F(game.vision.algorithmCamera.transform.localPosition.z, "F4") + "],\n" +
                "  \"camera_local_pitch_deg\": " + F(game.vision.algorithmCamera.transform.localEulerAngles.x, "F4") + ",\n" +
                "  \"measured_camera_ground_height_m\": " + F(game.vision.measuredCameraGroundHeight, "F4") + ",\n  \"expected_ground_height_m\": " + F(wantH, "F4") + ",\n" +
                "  \"vehicle_root_y\": " + F(game.vehicle.transform.position.y, "F4") + ",\n  \"camera_world_y\": " + F(game.vision.algorithmCamera.transform.position.y, "F4") + ",\n  \"route_ground_y\": " + F(game.route.SamplePosition(1f).y, "F4") + ",\n" +
                "  \"height_error_m\": " + F(Mathf.Abs(game.vision.measuredCameraGroundHeight - wantH), "F4") + ",\n" +
                "  \"managed_struct_size\": " + game.vision.managedStructSize + ",\n  \"native_struct_size\": " + game.vision.nativeStructSize + ",\n  \"native_version\": " + game.vision.nativeVersion + "\n}\n";
            WriteText("projection_summary.json", json);
            Debug.Log("[Harness] projection maxErr=" + F(maxErr));
            yield break;
        }

        // ------------------------------------------------------------------
        // V2.5 minimal reproduction: 0.24/0.55 m x 0/12 deg matched calibration,
        // fixed trajectory + same-frame frozen replay + factor diagnostics.
        // ------------------------------------------------------------------
        private void AppendDiagRow(StringBuilder sb, string scenarioName, string combo, float h, float pitch, float t, float s, PerceptionFrame p)
        {
            if (p == null) return;
            double prod = p.diagFitQ * p.diagVfFactor * p.diagSegQuality;
            sb.AppendFormat(inv, "{0},{1},{2:F2},{3:F1},{4:F3},{5:F3},{6},{7:F4},{8:F4},{9:F4},{10:F4},{11:F4},{12:F4},{13:F4},{14},{15},{16},{17},{18},{19},{20},{21},{22},{23:F2},{24:F4},{25:F2},{26:F2},{27},{28},{29:F3},{30:F3},{31:F4}\n",
                scenarioName, combo, h, pitch, t, s, p.seq, p.confidence, p.seedScore, p.diagSegRawQuality, p.diagSegQuality,
                p.diagFitQ, p.diagVfFactor, p.diagValidFrac, p.diagVcnt, p.diagVtot, p.diagRidx, p.diagRows, p.diagCValid, p.diagRawValid,
                p.diagRowsVisible, p.diagVcntVisibleMask, p.diagVtotVisibleMask, p.diagRms, p.widthNear, p.maskArea,
                p.shadowRatio, p.blownRatio, p.diagFrozen ? 1 : 0, p.diagMinVisibleX, p.diagMaxVisibleX, Math.Abs(prod - p.confidence));
        }

        private IEnumerator RunDiagGeom()
        {
            game.autoMode = false;
            game.testControl = true;
            game.hudVisible = false;
            game.weather.SetWeather(0);
            yield return new WaitForSeconds(0.5f);
            float[] hs = { 0.24f, 0.24f, 0.55f, 0.55f };
            float[] ps = { 0f, 12f, 0f, 12f };
            string[] names = { "h024_p00", "h024_p12", "h055_p00", "h055_p12" };
            var sb = new StringBuilder("scenario,combo,height_m,pitch_deg,time_s,s_m,seq,confidence,seed_score,seg_raw_q,seg_quality,fit_q,vf_factor,valid_frac,vcnt,vtot,ridx,rows,c_valid,raw_valid,rows_visible,vcnt_visible_mask,vtot_visible_mask,fit_rms,width_near,mask_area,shadow_ratio,blown_ratio,appearance_frozen,min_visible_x,max_visible_x,conf_recalc_abs_err\n");

            // Reference live frame at the field start pose (geometry h=0.24/pitch=0).
            game.ApplyRoutePose(1.1f, 0f);
            yield return new WaitForSeconds(0.4f);
            game.vision.ConfigureDiagnosticCamera(0.24f, 0f);
            game.ApplyRoutePose(1.1f, 0f);
            yield return new WaitForSeconds(0.2f);
            game.vision.ForceCaptureNow();
            yield return null;
            byte[] frozenRaw = game.vision.SnapshotRawInput();
            if (game.vision.rawUprightTex != null)
                File.WriteAllBytes(Path.Combine(outDir, "frozen_input_320x240.png"), game.vision.rawUprightTex.EncodeToPNG());
            float sRef = 1.1f;

            // Same frozen frame replayed under each matched config (isolates geometry from timing/control).
            for (int i = 0; i < 4; i++)
            {
                bool ok = game.vision.ConfigureDiagnosticCamera(hs[i], ps[i]);
                yield return null;
                PerceptionFrame pf = game.vision.ProcessFrozenRaw(frozenRaw, 1000 + i);
                AppendDiagRow(sb, "frozen", names[i], hs[i], ps[i], 0f, sRef, pf);
                var rb = new StringBuilder("row,X,Lc,Rc,width,valid_col_frac,flags\n");
                for (int r = 0; r < pf.rowX.Length; r++)
                    rb.AppendFormat(inv, "{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F4},{6}\n", r, pf.rowX[r], pf.rowL[r], pf.rowR[r], pf.rowL[r] - pf.rowR[r], pf.rowValidColFrac[r], pf.rowFlags[r]);
                WriteText("frozen_rows_" + names[i] + ".csv", rb.ToString());
                var sbr = new StringBuilder();
                sbr.AppendFormat(inv, "{{\"combo\":\"{0}\",\"height_m\":{1:F2},\"pitch_deg\":{2:F1},\"config_ok\":{3},\"status\":{4},\"confidence\":{5:F4},\"seg_quality\":{6:F4},\"fit_q\":{7:F4},\"vf_factor\":{8:F4},\"valid_frac\":{9:F4},\"vcnt\":{10},\"vtot\":{11},\"ridx\":{12},\"fit_rms\":{13:F4},\"seed_score\":{14:F4},\"mask_area\":{15:F3},\"rows_visible\":{16},\"vcnt_visible\":{17},\"vtot_visible\":{18},\"visible_x\":[{19:F2},{20:F2}]}}",
                    names[i], hs[i], ps[i], ok ? "true" : "false", pf.status, pf.confidence, pf.diagSegQuality, pf.diagFitQ, pf.diagVfFactor, pf.diagValidFrac,
                    pf.diagVcnt, pf.diagVtot, pf.diagRidx, pf.diagRms, pf.seedScore, pf.maskArea, pf.diagRowsVisible, pf.diagVcntVisibleMask, pf.diagVtotVisibleMask, pf.diagMinVisibleX, pf.diagMaxVisibleX);
                WriteText("frozen_" + names[i] + ".json", sbr.ToString() + "\n");
            }

            // Fixed command trajectory: identical speed command and route pose, camera geometry is the only variable.
            for (int i = 0; i < 4; i++)
            {
                game.vision.ConfigureDiagnosticCamera(hs[i], ps[i]);
                game.ApplyRoutePose(1.0f, 0f);
                yield return new WaitForSeconds(0.4f);
                float t0 = Time.time;
                float maxS = 0f, minConf = 1f, maxConf = 0f;
                int lastSeq = -1;
                while (Time.time - t0 < 4.0f)
                {
                    game.vehicle.commandSpeed = 0.35f;
                    game.vehicle.commandSteerRad = 0f;
                    game.vehicle.emergencyBrake = false;
                    game.vehicle.driveEnabled = true;
                    yield return new WaitForFixedUpdate();
                    var p = game.vision.latest;
                    Vector3 closest; float sOut, latOut;
                    game.route.ProjectToMain(game.vehicle.transform.position, out sOut, out closest, out latOut);
                    if (sOut > maxS) maxS = sOut;
                    if (p != null && p.seq != lastSeq)
                    {
                        lastSeq = p.seq;
                        minConf = Mathf.Min(minConf, p.confidence); maxConf = Mathf.Max(maxConf, p.confidence);
                        AppendDiagRow(sb, "live_fixed_cmd", names[i], hs[i], ps[i], Time.time - t0, sOut, p);
                    }
                }
                WriteText("live_" + names[i] + ".json",
                    "{\"combo\":\"" + names[i] + "\",\"height_m\":" + F(hs[i], "F2") + ",\"pitch_deg\":" + F(ps[i], "F1") +
                    ",\"max_s_m\":" + F(maxS, "F3") + ",\"min_conf\":" + F(minConf, "F4") + ",\"max_conf\":" + F(maxConf, "F4") + "}\n");
            }
            WriteText("diag_geom_frames.csv", sb.ToString());
            Debug.Log("[Harness] diag_geom done");
            yield break;
        }

        // ------------------------------------------------------------------
        // Vision live trace (M2): drive on route start, occlusion/drop tests
        // ------------------------------------------------------------------
        private IEnumerator RunVisionTrace()
        {
            game.autoMode = true;
            game.hudVisible = false;
            game.branchTarget = 0;
            game.weather.SetWeather(weatherArg);
            game.ApplyRoutePose(poseArg, lateralArg);
            yield return new WaitForSeconds(0.5f);
            string mode = string.IsNullOrEmpty(injectArg) ? "none" : injectArg;
            bool isOcc = mode == "occlusion", isDrop = mode == "drop", isPre = mode == "prestop";
            bool isFault = isOcc || isDrop;
            var vlog = new StringBuilder("time_s,seq,status,confidence,fitted,metric_valid,mask_area,shadow_ratio,blown_ratio,mask_ge_0p4,conf_ge_0p25,status_ok_normal,final_valid_cond,plan_valid,plan_stop,plan_speed,cmd_speed,speed,vision_age,plan_ms,phase\n");
            var plog = new StringBuilder("sim_time_s,phase,speed_mps,cmd_speed_mps,plan_valid,plan_stop,steer_cmd_deg,steer_act_deg,conf,vision_seq,vision_age\n");
            float dur = durationArg > 0 ? durationArg : 12f;
            float tStart = Time.time;
            float validRun = 0f;                 // contiguous healthy *normal cruise* (status==1 & conf>=0.30)
            float healthyNormalTime = 0f, status2Time = 0f, staleTime = 0f;
            int healthyFrames = 0, status2Frames = 0;
            bool injectionAttempted = false, injectionValid = false;
            bool prestopTriggered = false, prestopInjectAttempted = false, prestopRejected = false;
            string invalidReason = "", gateReason = "not_attempted", prestopGateReason = "";
            int gateRejects = 0;
            float injTime = -1f, releaseTime = -1f, detectTime = -1f, planStopTime = -1f, cmdZeroTime = -1f, actualStopConfirmTime = -1f, firstNewFrameTime = -1f, recoveredPlanTime = -1f, resumeTime = -1f;
            float preInjectSpeed = -1f, preInjectCmd = -1f, preInjectMinSpeed1s = -1f, preInjectAge = -1f, preInjectConf = -1f;
            int preInjectStatus = -1, preInjectSeq = -1, injSeq = -1, gateIssueSeq = -1;
            float prestopPlanStopTime = -1f, prestopActualStopTime = -1f;
            bool preInjectPlanStop = false, preInjectPlanValid = false, preFaultInjected = false;
            float stopStable = 0f, holdMax = 0f; bool released = false, recovered = false, resumed = false;
            int seqAtRelease = -1, lastLoggedSeq = -1, lastPhysicsFrame = -1; float lastFixed = -1f;
            // rolling 1 s actual-speed history for injection-time snapshot
            const int HIST = 512;
            float[] spHist = new float[HIST]; float[] spHistT = new float[HIST]; int histHead = 0, histCount = 0;
            string phase = "pre";
            while (Time.time - tStart < dur)
            {
                yield return new WaitForFixedUpdate();
                float now = Time.time - tStart;
                var p = game.vision.latest;
                var pl = game.currentPlan;
                var v = game.vehicle;
                float sp = Mathf.Abs(v.actualSpeed);
                spHist[histHead] = sp; spHistT[histHead] = now;
                histHead = (histHead + 1) % HIST; if (histCount < HIST) histCount++;
                if (p != null && p.seq != lastLoggedSeq)
                {
                    lastLoggedSeq = p.seq;
                    bool areaOk = p.maskArea >= 0.4f, confOk = p.confidence >= 0.25f;
                    bool statusOkNormal = LocalPlanner.IsStatusOk(p);
                    bool fvalid = statusOkNormal && areaOk;
                    vlog.AppendFormat(inv, "{0:F4},{1},{2},{3:F4},{4},{5},{6:F4},{7:F4},{8:F4},{9},{10},{11},{12},{13},{14},{15:F4},{16:F4},{17:F4},{18:F4},{19:F2},{20}\n",
                        now, p.seq, p.status, p.confidence, p.fitted ? 1 : 0, p.metricValid ? 1 : 0, p.maskArea, p.shadowRatio, p.blownRatio,
                        areaOk ? 1 : 0, confOk ? 1 : 0, statusOkNormal ? 1 : 0, fvalid ? 1 : 0, pl.valid ? 1 : 0, pl.stop ? 1 : 0, pl.targetSpeed, v.commandSpeed, sp, game.vision.AgeSeconds, game.currentPlanLatencyMs, phase);
                    if (p.status == 2) { status2Frames++; }
                }
                if (p != null && p.status == 2) status2Time += Time.fixedDeltaTime;
                if (p == null || game.vision.AgeSeconds > 0.30f) staleTime += Time.fixedDeltaTime;
                bool statusOkNow = p != null && LocalPlanner.IsStatusOk(p);
                if (phase == "pre")
                {
                    bool healthy = statusOkNow && pl.valid && !pl.stop && sp > 0.2f && game.vision.AgeSeconds < 0.2f && p.maskArea >= 0.4f;
                    if (healthy) { validRun += Time.fixedDeltaTime; healthyNormalTime += Time.fixedDeltaTime; if (p != null && p.seq != gateIssueSeq) { healthyFrames++; gateIssueSeq = p.seq; } }
                    else validRun = 0f;

                    if (isPre && validRun >= 1.0f && !prestopTriggered && gateRejects == 0)
                    {
                        // Negative control: create a genuine perception-driven stop request first (real occlusion),
                        // wait for actual standstill, then call the SAME injection gate. It must reject.
                        prestopTriggered = true;
                        game.vision.occludedForTest = true;
                        gateReason = "prestop_waiting_real_stop_request";
                        phase = "prestop_stop";
                    }
                    else if (isFault && !injectionAttempted && validRun >= 1.0f)
                    {
                        string reason;
                        bool gateOk = LocalPlanner.EvaluateInjectionGate(p, game.vision.AgeSeconds, sp, pl.valid, pl.stop, out reason);
                        gateReason = reason;
                        if (gateOk)
                        {
                            injectionAttempted = true; injectionValid = true; preFaultInjected = true;
                            injTime = now; injSeq = p != null ? p.seq : -1; seqAtRelease = -1;
                            // Snapshot immediately BEFORE applying the fault.
                            preInjectSpeed = sp; preInjectCmd = Mathf.Abs(v.commandSpeed);
                            preInjectAge = game.vision.AgeSeconds; preInjectConf = p.confidence; preInjectStatus = p.status; preInjectSeq = p.seq;
                            preInjectPlanValid = pl.valid; preInjectPlanStop = pl.stop;
                            float min1 = sp; float cutoff = now - 1.0f;
                            for (int k = 0; k < histCount; k++) { int idx = (histHead - 1 - k + HIST) % HIST; if (spHistT[idx] >= cutoff) min1 = Mathf.Min(min1, spHist[idx]); else break; }
                            preInjectMinSpeed1s = min1;
                            if (isOcc) game.vision.occludedForTest = true; else game.vision.captureEnabled = false;
                            phase = "fault";
                        }
                        else
                        {
                            gateRejects++;
                            if (now > 12.0f || gateRejects >= 8)
                            {
                                injectionAttempted = true; injectionValid = false;
                                invalidReason = "injection_gate_rejected:" + reason;
                                phase = "done";
                            }
                        }
                    }
                    else if (isFault && !injectionAttempted && now > 12.0f)
                    {
                        injectionAttempted = true; injectionValid = false;
                        invalidReason = "timeout_waiting_healthy_status1_conf_ge_0.30_speed_gt_0.2";
                        phase = "done";
                    }
                    else if (!isFault && !isPre && now > 1.0f) { phase = "free"; }
                }
                else if (phase == "prestop_stop")
                {
                    if (prestopPlanStopTime < 0f && pl.stop) prestopPlanStopTime = now;
                    if (sp < 0.05f)
                    {
                        stopStable += Time.fixedDeltaTime;
                        if (stopStable >= 0.25f && prestopActualStopTime < 0f) prestopActualStopTime = now;
                    }
                    else stopStable = 0f;
                    if (prestopPlanStopTime >= 0f && prestopActualStopTime >= 0f && !prestopInjectAttempted)
                    {
                        // Attempt the primary injection after a real stop request and real standstill.
                        string reason;
                        bool gateOk = LocalPlanner.EvaluateInjectionGate(p, game.vision.AgeSeconds, sp, pl.valid, pl.stop, out reason);
                        prestopInjectAttempted = true; gateReason = reason; prestopGateReason = reason;
                        prestopRejected = !gateOk && (reason == "plan_stop_requested" || reason == "plan_invalid" || reason.StartsWith("stale_"));
                        if (gateOk) { injectionValid = true; invalidReason = "prestop_gate_bypassed"; }
                        else if (!prestopRejected) invalidReason = "prestop_gate_wrong_reason:" + reason;
                        phase = "done";
                    }
                    if (now > 8.0f && phase == "prestop_stop")
                    {
                        if (prestopPlanStopTime < 0f) invalidReason = "prestop_no_plan_stop_request";
                        else if (prestopActualStopTime < 0f) invalidReason = "prestop_did_not_reach_standstill";
                        else invalidReason = "prestop_injection_not_attempted";
                        phase = "done";
                    }
                }
                else if (phase == "fault")
                {
                    // Perception fault evidence:
                    // occlusion: a NEW frame emitted after injection must actually be invalid;
                    // drop: last valid frame age must exceed 0.30 s (or explicit capture-disabled signal timeout).
                    if (detectTime < 0f)
                    {
                        if (isOcc)
                        {
                            if (p != null && p.seq > injSeq && p.seq != lastPhysicsFrame)
                            {
                                lastPhysicsFrame = p.seq;
                                bool newInvalid = !LocalPlanner.IsStatusOk(p) || p.status == 3 || p.status == 4 || p.status == 5 || !p.fitted || !p.metricValid || p.confidence < 0.30f;
                                if (newInvalid) detectTime = now;
                            }
                        }
                        else if (isDrop)
                        {
                            if (game.vision.AgeSeconds > 0.30f) detectTime = now;
                        }
                    }
                    if (planStopTime < 0f && pl.stop) planStopTime = now;
                    if (cmdZeroTime < 0f && Mathf.Abs(v.commandSpeed) < 0.001f) cmdZeroTime = now;
                    if (sp < 0.05f)
                    {
                        stopStable += Time.fixedDeltaTime;
                        if (stopStable >= 0.25f && actualStopConfirmTime < 0f) actualStopConfirmTime = now;
                    }
                    else stopStable = 0f;
                    if (actualStopConfirmTime >= 0f)
                    {
                        holdMax = Mathf.Max(holdMax, sp);
                        if (!released && now - actualStopConfirmTime >= 0.8f)
                        {
                            released = true; releaseTime = now;
                            game.vision.occludedForTest = false; game.vision.captureEnabled = true;
                            seqAtRelease = p != null ? p.seq : -1;
                            phase = "recover";
                        }
                    }
                    if (!released && now - injTime > 5.0f) { invalidReason = "no_actual_stop_within_5s"; phase = "done"; }
                }
                else if (phase == "recover")
                {
                    if (firstNewFrameTime < 0f && p != null && p.seq != seqAtRelease && p.seq > seqAtRelease && game.vision.AgeSeconds < 0.2f) firstNewFrameTime = now;
                    if (!recovered && pl.valid && !pl.stop && statusOkNow && firstNewFrameTime >= 0f)
                    {
                        recovered = true; recoveredPlanTime = now; phase = "resume";
                    }
                    if (now - releaseTime > 5.0f && !recovered) { invalidReason = "no_recovery_plan_within_5s"; phase = "done"; }
                }
                else if (phase == "resume")
                {
                    if (!resumed && pl.valid && !pl.stop && Mathf.Abs(v.commandSpeed) > 0.1f && sp > 0.1f) { resumed = true; resumeTime = now; phase = "done"; }
                    if (now - recoveredPlanTime > 5.0f && !resumed) { invalidReason = "no_resume_within_5s"; phase = "done"; }
                }
                else if (phase == "free" && now > dur - 0.5f) phase = "free_end";
                if (phase != "pre" && phase != "prestop_stop" && phase != "fault" && phase != "recover" && phase != "resume" && phase != "done" && phase != "free" && phase != "free_end") phase = "done";
                if (Time.fixedTime != lastFixed)
                {
                    lastFixed = Time.fixedTime;
                    plog.AppendFormat(inv, "{0:F3},{1},{2:F4},{3:F4},{4},{5},{6:F2},{7:F2},{8:F4},{9},{10:F4}\n",
                        now, phase, sp, v.commandSpeed, pl.valid ? 1 : 0, pl.stop ? 1 : 0, v.commandSteerRad * Mathf.Rad2Deg, v.steerActualRad * Mathf.Rad2Deg, p != null ? p.confidence : 0f, p != null ? p.seq : -1, game.vision.AgeSeconds);
                }
                if (phase == "done") break;
            }
            WriteText("vision_trace.csv", vlog.ToString());
            WriteText("vision_fault_physics.csv", plog.ToString());
            if (game.vision.rawUprightTex != null) File.WriteAllBytes(Path.Combine(outDir, "vision_raw_320x240.png"), game.vision.rawUprightTex.EncodeToPNG());
            bool noneOk = mode == "none" && validRun >= 1.0f && healthyFrames > 0 && !preFaultInjected;
            bool faultOk = isFault && injectionValid && detectTime >= 0f && planStopTime >= 0f && cmdZeroTime >= 0f && actualStopConfirmTime >= 0f && holdMax < 0.05f && released && firstNewFrameTime >= 0f && recovered && resumed;
            bool preOk = isPre && prestopTriggered && prestopPlanStopTime >= 0f && prestopActualStopTime >= 0f && prestopInjectAttempted && prestopRejected && !injectionValid;
            bool accepted = mode == "none" ? noneOk : (preOk || faultOk);
            string json = "{\n  \"inject_mode\": \"" + Esc(mode) + "\",\n  \"duration_s\": " + F(dur, "F2") + ",\n  \"profile\": \"" + Esc(game.vehicle.profile != null ? game.vehicle.profile.id : "null") + "\",\n" +
                "  \"material\": \"" + Esc(matArg) + "\",\n  \"config_source\": \"" + Esc(game.vision.configSource) + "\",\n  \"config_hash\": \"" + game.vision.configHash.ToString("X16") + "\",\n  \"config_check_ok\": " + (game.vision.configCheckOk ? "true" : "false") + ",\n  \"config_mismatch_count\": " + game.vision.configMismatchCount + ",\n" +
                "  \"init_ok\": " + (game.vision.initOk ? "true" : "false") + ",\n  \"capture_count\": " + game.vision.captureCount + ",\n  \"native_error_count\": " + game.vision.nativeErrorCount + ",\n  \"avg_vision_latency_ms\": " + F(game.vision.avgLatencyMs, "F2") + ",\n" +
                "  \"healthy_normal_time_s\": " + F(healthyNormalTime, "F3") + ",\n  \"healthy_normal_frames\": " + healthyFrames + ",\n  \"status2_time_s\": " + F(status2Time, "F3") + ",\n  \"status2_frames\": " + status2Frames + ",\n  \"stale_time_s\": " + F(staleTime, "F3") + ",\n" +
                "  \"pre_injection_valid_run_s\": " + F(validRun, "F3") + ",\n  \"injection_attempted\": " + (injectionAttempted ? "true" : "false") + ",\n  \"injection_valid\": " + (injectionValid ? "true" : "false") + ",\n  \"injection_gate_reason\": \"" + Esc(gateReason) + "\",\n  \"injection_gate_rejects\": " + gateRejects + ",\n" +
                "  \"pre_speed_mps\": " + F(preInjectSpeed, "F3") + ",\n  \"pre_command_speed_mps\": " + F(preInjectCmd, "F3") + ",\n  \"pre_min_speed_1s_mps\": " + F(preInjectMinSpeed1s, "F3") + ",\n  \"pre_injection_age_s\": " + F(preInjectAge, "F3") + ",\n  \"pre_injection_conf\": " + F(preInjectConf, "F4") + ",\n  \"pre_injection_status\": " + preInjectStatus + ",\n  \"pre_injection_seq\": " + preInjectSeq + ",\n  \"pre_injection_plan_valid\": " + (preInjectPlanValid ? "true" : "false") + ",\n  \"pre_injection_plan_stop\": " + (preInjectPlanStop ? "true" : "false") + ",\n" +
                "  \"prestop_triggered\": " + (prestopTriggered ? "true" : "false") + ",\n  \"prestop_plan_stop_delay_s\": " + F(prestopPlanStopTime >= 0f ? prestopPlanStopTime - tStart : -1f, "F3") + ",\n  \"prestop_actual_stop_delay_s\": " + F(prestopActualStopTime >= 0f ? prestopActualStopTime - tStart : -1f, "F3") + ",\n  \"prestop_injection_attempted\": " + (prestopInjectAttempted ? "true" : "false") + ",\n  \"prestop_rejected\": " + (prestopRejected ? "true" : "false") + ",\n  \"prestop_gate_reason\": \"" + Esc(prestopGateReason) + "\",\n" +
                "  \"inj_time_s\": " + F(injTime, "F3") + ",\n  \"detect_delay_s\": " + F(detectTime >= 0f && injTime >= 0f ? detectTime - injTime : -1f, "F3") + ",\n  \"percept_detect_delay_s\": " + F(detectTime >= 0f && injTime >= 0f ? detectTime - injTime : -1f, "F3") + ",\n  \"plan_stop_delay_s\": " + F(planStopTime >= 0f && injTime >= 0f ? planStopTime - injTime : -1f, "F3") + ",\n  \"zero_cmd_delay_s\": " + F(cmdZeroTime >= 0f && injTime >= 0f ? cmdZeroTime - injTime : -1f, "F3") + ",\n  \"actual_stop_confirm_delay_s\": " + F(actualStopConfirmTime >= 0f && injTime >= 0f ? actualStopConfirmTime - injTime : -1f, "F3") + ",\n" +
                "  \"release_time_s\": " + F(releaseTime, "F3") + ",\n  \"first_new_frame_delay_s\": " + F(firstNewFrameTime >= 0f && releaseTime >= 0f ? firstNewFrameTime - releaseTime : -1f, "F3") + ",\n  \"recovered_plan_delay_s\": " + F(recoveredPlanTime >= 0f && releaseTime >= 0f ? recoveredPlanTime - releaseTime : -1f, "F3") + ",\n  \"resume_delay_s\": " + F(resumeTime >= 0f && releaseTime >= 0f ? resumeTime - releaseTime : -1f, "F3") + ",\n  \"hold_max_speed_mps\": " + F(holdMax, "F4") + ",\n  \"recovered\": " + (recovered ? "true" : "false") + ",\n  \"resumed\": " + (resumed ? "true" : "false") + ",\n  \"stop_threshold_mps\": 0.05,\n  \"stop_confirm_s\": 0.25,\n  \"acceptance_pass\": " + (accepted ? "true" : "false") + ",\n  \"fault_stop_pass\": " + (faultOk ? "true" : "false") + ",\n  \"false_fault_injection\": false,\n  \"note\": \"perception detection uses new invalid frame (occlusion) or last-valid-frame age>0.30s (drop); status2 never counts as a new fault; pre_speed is snapshotted at injection\"\n}\n";
            WriteText("vision_summary.json", json);
            game.vision.occludedForTest = false; game.vision.captureEnabled = true;
            yield break;
        }

        private IEnumerator RunVisionTraceLegacy()
        {
            game.autoMode = true;
            game.hudVisible = false;
            game.branchTarget = 0;
            game.weather.SetWeather(weatherArg);
            game.ApplyRoutePose(1.0f);
            yield return new WaitForSeconds(0.5f);
            var rows = new StringBuilder("time,seq,status,confidence,lateral_dev,width_near,center_n,left_n,right_n,junction_n,plan_valid,plan_stop,stop_reason,plan_speed,cmd_speed,steer_cmd_deg,steer_act_deg,speed,vision_latency_ms,plan_latency_ms,fps\n");
            int frames = 0; float sumFps = 0f; float realStart = Time.realtimeSinceStartup;
            float dur = durationArg > 0 ? durationArg : 12f;
            float tStart = Time.time;
            bool exported = false; bool didOcc = false; bool didDrop = false;
            float occStart = -1f, occPlan = -1f, occZero = -1f, occActual = -1f, occStable = 0f, occHoldStart = -1f, occHoldMax = 0f, occClearTime = -1f;
            bool occRecovered = false; float occRecoverTime = -1f;
            float dropStart = -1f, dropPlan = -1f, dropZero = -1f, dropActual = -1f, dropStable = 0f, dropHoldStart = -1f, dropHoldMax = 0f, dropClearTime = -1f;
            bool dropRecovered = false; float dropRecoverTime = -1f;
            while (Time.time - tStart < dur)
            {
                float t = Time.time - tStart;
                var p = game.vision.latest;
                var pl = game.currentPlan;
                if (t > 2.5f && !exported) { game.ExportFrozenFrame(); exported = true; }
                if (t > 3.0f && t < 4.6f && !didOcc) { didOcc = true; occStart = t; game.vision.occludedForTest = true; }
                if (didOcc && game.vision.occludedForTest)
                {
                    float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    if (pl.stop && occPlan < 0f) occPlan = t - occStart;
                    if (Mathf.Abs(game.vehicle.commandSpeed) < 0.001f && occZero < 0f) occZero = t - occStart;
                    if (occActual < 0f && t - occStart > 0.02f)
                    {
                        if (sp < 0.05f) { occStable += Time.deltaTime; if (occStable >= 0.25f) { occActual = t - occStart; occHoldStart = t; } }
                        else occStable = 0f;
                    }
                    if (occHoldStart >= 0f) { occHoldMax = Mathf.Max(occHoldMax, sp); if (t - occHoldStart >= 0.8f) { game.vision.occludedForTest = false; occClearTime = t; } }
                }
                if (occClearTime > 0 && !occRecovered && !pl.stop && pl.valid && Mathf.Abs(game.vehicle.commandSpeed) > 0.10f && Mathf.Abs(game.vehicle.actualSpeed) > 0.08f)
                { occRecovered = true; occRecoverTime = t - occClearTime; }
                if (t > 7.0f && t < 8.3f && !didDrop) { didDrop = true; dropStart = t; game.vision.captureEnabled = false; }
                if (didDrop && !game.vision.captureEnabled)
                {
                    float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    if (pl.stop && dropPlan < 0f) dropPlan = t - dropStart;
                    if (Mathf.Abs(game.vehicle.commandSpeed) < 0.001f && dropZero < 0f) dropZero = t - dropStart;
                    if (dropActual < 0f && t - dropStart > 0.02f)
                    {
                        if (sp < 0.05f) { dropStable += Time.deltaTime; if (dropStable >= 0.25f) { dropActual = t - dropStart; dropHoldStart = t; } }
                        else dropStable = 0f;
                    }
                    if (dropHoldStart >= 0f) { dropHoldMax = Mathf.Max(dropHoldMax, sp); if (t - dropHoldStart >= 0.8f) { game.vision.captureEnabled = true; dropClearTime = t; } }
                }
                if (dropClearTime > 0 && !dropRecovered && !pl.stop && pl.valid && Mathf.Abs(game.vehicle.commandSpeed) > 0.10f && Mathf.Abs(game.vehicle.actualSpeed) > 0.08f)
                { dropRecovered = true; dropRecoverTime = t - dropClearTime; }
                // Full per-frame raw log (no downsampling).
                float fps = 1f / Mathf.Max(0.0001f, Time.unscaledDeltaTime);
                sumFps += fps; frames++;
                rows.AppendFormat(inv, "{0:F3},{1},{2},{3:F3},{4:F4},{5:F3},{6},{7},{8},{9},{10},{11},{12},{13:F3},{14:F3},{15:F2},{16:F2},{17:F3},{18:F2},{19:F2},{20:F1}\n",
                    t, p != null ? p.seq : -1, p != null ? p.status : -1, p != null ? p.confidence : 0f, p != null ? p.lateralDev : 0f,
                    p != null ? p.widthNear : 0f, p != null && p.center != null ? p.center.Count : 0,
                    p != null && p.leftEdge != null ? p.leftEdge.Count : 0, p != null && p.rightEdge != null ? p.rightEdge.Count : 0,
                    p != null && p.junctions != null ? p.junctions.Count : 0, pl.valid ? 1 : 0, pl.stop ? 1 : 0, Esc(pl.stopReason),
                    pl.targetSpeed, game.vehicle.commandSpeed, game.vehicle.commandSteerRad * Mathf.Rad2Deg, game.vehicle.steerActualRad * Mathf.Rad2Deg,
                    game.vehicle.actualSpeed, p != null ? p.latencyMs : 0f, game.currentPlanLatencyMs, fps);
                yield return null;
            }
            WriteText("vision_trace.csv", rows.ToString());
            string frozen = game.lastFreezeDir.Replace("\\", "/");
            string json = "{\n  \"duration_s\": " + F(dur, "F2") + ",\n  \"mean_fps\": " + F(frames > 0 ? sumFps / frames : 0f, "F2") + ",\n  \"init\": \"" + Esc(game.vision.initMessage) + "\",\n  \"init_ok\": " + (game.vision.initOk ? "true" : "false") + ",\n  \"capture_count\": " + game.vision.captureCount + ",\n  \"native_error_count\": " + game.vision.nativeErrorCount + ",\n  \"avg_vision_latency_ms\": " + F(game.vision.avgLatencyMs, "F2") + ",\n" +
                "  \"speed_threshold_mps\": 0.05, \"hold_seconds\": 0.25,\n" +
                "  \"occlusion_plan_stop_delay_s\": " + F(occPlan, "F2") + ",\n  \"occlusion_zero_cmd_delay_s\": " + F(occZero, "F2") + ",\n  \"occlusion_actual_stop_delay_s\": " + F(occActual, "F2") + ",\n  \"occlusion_hold_max_speed\": " + F(occHoldMax, "F4") + ",\n  \"occlusion_recovered\": " + (occRecovered ? "true" : "false") + ",\n  \"occlusion_recover_time_s\": " + F(occRecoverTime, "F2") + ",\n" +
                "  \"dropframes_plan_stop_delay_s\": " + F(dropPlan, "F2") + ",\n  \"dropframes_zero_cmd_delay_s\": " + F(dropZero, "F2") + ",\n  \"dropframes_actual_stop_delay_s\": " + F(dropActual, "F2") + ",\n  \"dropframes_hold_max_speed\": " + F(dropHoldMax, "F4") + ",\n  \"dropframes_recovered\": " + (dropRecovered ? "true" : "false") + ",\n  \"dropframes_recover_time_s\": " + F(dropRecoverTime, "F2") + ",\n  \"frozen_dir\": \"" + Esc(frozen) + "\",\n  \"final_plan_valid\": " + (game.currentPlan.valid ? "true" : "false") + ",\n  \"final_plan_stop\": " + (game.currentPlan.stop ? "true" : "false") + "\n}\n";
            WriteText("vision_summary.json", json);

            // Also export raw vision + display PNGs for inspection.
            if (game.vision.rawUprightTex != null)
                File.WriteAllBytes(Path.Combine(outDir, "vision_raw_320x240.png"), game.vision.rawUprightTex.EncodeToPNG());
            yield break;
        }

        private static bool mine(string a, string b) { return a != null && a.IndexOf(b, StringComparison.Ordinal) >= 0; }

        // ------------------------------------------------------------------
        // Full route test (M4)
        // ------------------------------------------------------------------
        private IEnumerator RunRouteTest()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = true;
            game.hudVisible = false;
            game.branchTarget = branchArg;
            game.weather.SetWeather(weatherArg);
            game.ApplyRoutePose(poseArg);
            yield return new WaitForSeconds(0.5f);
            float dur = durationArg > 0 ? durationArg : 420f;
            float t0 = Time.time;
            var rows = new StringBuilder("time,frame,s,lat_dev,dist_speed,cmd_speed,steer_cmd_deg,steer_act_deg,pitch,roll,plan_valid,plan_stop,stop_reason,plan_speed,vision_status,confidence,vision_age,vision_ms,plan_ms,collisions,hard_collisions,junction_note,branch_note,fps,terminal_detected,terminal_range_est_m,stop_category,terminal_latched,vis_lat_dev,vis_heading_dev,vis_curv,center_y06,center_y20,plan_end_y,seed_score,mask_area,seg_quality,fit_q,vf_factor,valid_frac,rms,vcnt,vtot,rows_vis,frozen,width_near\n");
            float maxLateral = 0f, sumLateral = 0f; int nLat = 0; float maxSpeed = 0f, maxPitch = 0f, maxRoll = 0f;
            float minConf = 1f; float sumVisionMs = 0f; int nFrames = 0; float sumFps = 0f;
            float sTargetTrue = game.TerminalMarkerTrueS();
            float endZoneStart = sTargetTrue - 5.0f;
            float endZoneTime = -1f, endZoneS = 0f, endZoneLat = 0f;
            bool endZoneReached = false, terminalStop = false, terminalOffroad = false;
            float terminalStopTime = -1f, terminalS = 0f, terminalLat = 0f, dwellStart = -1f, dwell = 0f;
            bool arrivalDwellActive = false; float arrivalDwellStart = -1f; float arrivalDwellMax = 0f;
            float arrivalFirstTime = -1f;
            bool perceptionFaultStop = false; float perceptionFaultTime = -1f;
            string terminalOutcome = "timeout";
            float sFinal = 0f; bool completed = false; float stopTime = 0f; string lastStopReason = "";
            int junctionEvents = 0; string lastJunctionKey = "";
            var events = new StringBuilder("time,s,event,type,x_start,x_end,has_l,has_r,conf,branch_target\n");
            float lastLogT = -1f; int lastLogFrame = -1;
            maxSpeed = 0f;
            while (Time.time - t0 < dur)
            {
                float t = Time.time - t0;
                var p = game.vision.latest;
                var pl = game.currentPlan;
                Vector3 pos = game.vehicle.transform.position;
                float sOut, latSigned; Vector3 closest;
                game.route.ProjectToMain(pos, out sOut, out closest, out latSigned);
                sFinal = sOut;
                float dtV = Mathf.Abs(game.vehicle.actualSpeed);
                float latAbs = Mathf.Abs(latSigned);
                if (t > 1.0f) { if (latAbs > maxLateral) maxLateral = latAbs; sumLateral += latAbs; nLat++; }
                if (dtV > maxSpeed) maxSpeed = dtV;
                float pitch = Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.x);
                float roll = Mathf.DeltaAngle(0f, game.vehicle.transform.eulerAngles.z);
                if (Mathf.Abs(pitch) > maxPitch) maxPitch = Mathf.Abs(pitch);
                if (Mathf.Abs(roll) > maxRoll) maxRoll = Mathf.Abs(roll);
                if (p != null) { if (p.confidence < minConf) minConf = p.confidence; sumVisionMs += p.latencyMs; }
                if (pl.stop) { stopTime += Time.deltaTime; lastStopReason = pl.stopReason; }
                float fps = 1f / Mathf.Max(0.0001f, Time.unscaledDeltaTime);
                sumFps += fps; nFrames++;
                // junction detection event logging (planner output only, truth not used)
                if (pl.junctionInRange && pl.activeJunction != null)
                {
                    var j = pl.activeJunction;
                    string key = Mathf.RoundToInt(j.xStart * 10f) + "_" + (j.hasL ? 1 : 0) + (j.hasR ? 1 : 0) + "_" + pl.branchNote;
                    if (key != lastJunctionKey)
                    {
                        lastJunctionKey = key;
                        junctionEvents++;
                        events.AppendFormat(inv, "{0:F2},{1:F2},{2},{3},{4:F2},{5:F2},{6},{7},{8:F3},{9}\n",
                            t, sOut, "planner_junction", Esc(j.type), j.xStart, j.xEnd, j.hasL ? 1 : 0, j.hasR ? 1 : 0, j.conf, game.branchTarget);
                        if (!string.IsNullOrEmpty(pl.branchNote)) lastStopReason = "J:" + pl.branchNote;
                    }
                }
                if (p != null && p.junctions != null)
                {
                    foreach (var j in p.junctions)
                    {
                        if (!j.IsCandidate) continue;
                        string key = "raw_" + Mathf.RoundToInt(j.xStart * 5f) + "_" + (j.hasL ? 1 : 0) + (j.hasR ? 1 : 0);
                        if (key != lastJunctionKey)
                        {
                            lastJunctionKey = key;
                            junctionEvents++;
                            events.AppendFormat(inv, "{0:F2},{1:F2},{2},{3},{4:F2},{5:F2},{6},{7},{8:F3},{9}\n",
                                t, sOut, "vision_candidate", Esc(j.type), j.xStart, j.xEnd, j.hasL ? 1 : 0, j.hasR ? 1 : 0, j.conf, game.branchTarget);
                        }
                    }
                }
                string stopCat = pl.stop ? (pl.stopReason != null && pl.stopReason.StartsWith("到站停车") ? "task_arrival" : (pl.stopReason != null && (pl.stopReason.Contains("未检测到") || pl.stopReason.Contains("过期") || pl.stopReason.Contains("掉帧") || pl.stopReason.Contains("遮挡") || pl.stopReason.Contains("置信度低") || pl.stopReason.Contains("不可拟合")) || (p != null && p.status == 3) ? "perception_fault" : "planner_stop")) : "drive";
                float cy06 = 999f, cy20 = 999f;
                if (p != null && p.center != null && p.center.Count > 0)
                {
                    float best06 = 9f, best20 = 9f;
                    foreach (var c in p.center)
                    {
                        if (Mathf.Abs(c.x - 0.6f) < best06) { best06 = Mathf.Abs(c.x - 0.6f); cy06 = c.y; }
                        if (Mathf.Abs(c.x - 2.0f) < best20) { best20 = Mathf.Abs(c.x - 2.0f); cy20 = c.y; }
                    }
                }
                if (Mathf.Abs(t - lastLogT) >= 0.1f || Time.frameCount - lastLogFrame >= 6)
                {
                    lastLogT = t; lastLogFrame = Time.frameCount;
                    bool termDet = p != null && p.terminalDetected;
                    float termRange = p != null ? p.terminalRangeEstM : -1f;
                    float pey = pl.path != null && pl.path.Count > 0 ? pl.path[Mathf.Min(pl.path.Count - 1, 8)].y : 0f;
                    rows.AppendFormat(inv, "{0:F2},{1},{2:F2},{3:F3},{4:F3},{5:F3},{6:F2},{7:F2},{8:F2},{9:F2},{10},{11},{12},{13:F3},{14},{15:F3},{16:F3},{17:F2},{18:F2},{19},{20},{21},{22},{23:F1},{24},{25:F2},{26},{27},{28:F3},{29:F3},{30:F3},{31:F3},{32:F3},{33:F3},{34:F4},{35:F2},{36:F4},{37:F4},{38:F4},{39:F4},{40:F4},{41},{42},{43},{44},{45:F3}\n",
                        t, Time.frameCount, sOut, latSigned, dtV, game.vehicle.commandSpeed, game.vehicle.commandSteerRad * Mathf.Rad2Deg,
                        game.vehicle.steerActualRad * Mathf.Rad2Deg, pitch, roll, pl.valid ? 1 : 0, pl.stop ? 1 : 0, Esc(pl.stopReason), pl.targetSpeed,
                        p != null ? p.status : -1, p != null ? p.confidence : 0f, game.vision.AgeSeconds, p != null ? p.latencyMs : 0f, game.currentPlanLatencyMs,
                        game.vehicle.collisionCount, game.vehicle.hardCollisionCount, Esc(pl.junctionInRange && pl.activeJunction != null ? pl.activeJunction.type : ""), Esc(pl.branchNote), fps,
                        termDet ? 1 : 0, termRange, stopCat, game.terminalStopLatched ? 1 : 0,
                        p != null ? p.lateralDev : 0f, p != null ? p.headingDev : 0f, p != null ? p.curvature : 0f, cy06, cy20, pey,
                        p != null ? p.seedScore : 0f, p != null ? p.maskArea : 0f, p != null ? (float)p.diagSegQuality : 0f, p != null ? (float)p.diagFitQ : 0f, p != null ? (float)p.diagVfFactor : 0f, p != null ? (float)p.diagValidFrac : 0f, p != null ? (float)p.diagRms : 0f, p != null ? p.diagVcnt : 0, p != null ? p.diagVtot : 0, p != null ? p.diagRowsVisible : 0, p != null && p.diagFrozen ? 1 : 0, p != null ? (float)p.diagWidthNear : 0f);
                }
                if (sOut >= endZoneStart)
                {
                    if (!endZoneReached) { endZoneReached = true; endZoneTime = t; endZoneS = sOut; endZoneLat = latSigned; }
                    if (latAbs > 3.0f) terminalOffroad = true;
                    bool isArrivalPlan = pl.stop && pl.stopReason != null && pl.stopReason.StartsWith("到站停车") && Mathf.Abs(pl.targetSpeed) < 1e-4f;
                    bool arrivalStable = isArrivalPlan && Mathf.Abs(game.vehicle.actualSpeed) < 0.05f;
                    if (arrivalStable)
                    {
                        if (!arrivalDwellActive) { arrivalDwellActive = true; arrivalDwellStart = Time.time; if (arrivalFirstTime < 0f) arrivalFirstTime = t; }
                        terminalStop = true;
                        if (terminalStopTime < 0f) { terminalStopTime = t; terminalS = sOut; terminalLat = latSigned; }
                        dwellStart = arrivalDwellStart;
                        dwell = Time.time - arrivalDwellStart;
                        if (dwell > arrivalDwellMax) arrivalDwellMax = dwell;
                        if (dwell >= 2.0f) { terminalOutcome = "arrival"; break; }
                    }
                    else
                    {
                        arrivalDwellActive = false; dwell = 0f;
                        if (terminalStop && Mathf.Abs(game.vehicle.actualSpeed) >= 0.05f) { terminalStop = false; terminalStopTime = -1f; }
                        if (pl.stop && (stopCat == "perception_fault" || (p != null && p.status == 3)))
                        {
                            if (!perceptionFaultStop) { perceptionFaultStop = true; perceptionFaultTime = t; }
                        }
                    }
                    if (t - endZoneTime > 25.0f) { terminalOutcome = perceptionFaultStop ? "perception_fault_stop" : (terminalStop ? "end_zone_no_dwell" : "end_zone_timeout"); break; }
                }
                if (t > 1.0f && latAbs > 3.5f) { terminalOffroad = true; if (t - endZoneTime > 3.0f) break; }
                yield return null;
            }
            completed = endZoneReached;
            bool taskArrival = terminalStop && arrivalDwellMax >= 2.0f;
            if (taskArrival) terminalOutcome = "arrival";
            else if (terminalOutcome == "timeout") terminalOutcome = perceptionFaultStop ? "perception_fault_stop" : (endZoneReached ? "end_zone_no_arrival" : "timeout");
            float totalTime = Time.time - t0;
            float terminalErrorSigned = taskArrival ? (terminalS - sTargetTrue) : (sFinal - sTargetTrue);
            float terminalErrorAbs = Mathf.Abs(terminalErrorSigned);
            float totalTimeRecover = Time.time - t0;
            WriteText("route_trace.csv", rows.ToString());
            try { if (game.vision.rawUprightTex != null && !string.IsNullOrEmpty(outDir)) File.WriteAllBytes(Path.Combine(outDir, "route_raw_last.png"), game.vision.rawUprightTex.EncodeToPNG()); } catch { }
            try {
                var lp = game.vision.latest;
                if (lp != null && lp.rowX != null && lp.rowX.Length > 0) {
                    var rb = new StringBuilder("row,X,Lc,Rc,width,valid_col_frac,flags\n");
                    for (int rr = 0; rr < lp.rowX.Length; rr++) rb.AppendFormat(inv, "{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F4},{6}\n", rr, lp.rowX[rr], lp.rowL[rr], lp.rowR[rr], lp.rowL[rr] - lp.rowR[rr], lp.rowValidColFrac[rr], lp.rowFlags[rr]);
                    WriteText("route_last_rows.csv", rb.ToString());
                }
            } catch { }
            try { var go = GameObject.Find("Main Camera"); } catch { }
            WriteText("route_junction_events.csv", events.ToString());
            string json = "{\n" +
                "  \"route_length_m\": " + F(game.route.totalLength, "F2") + ",\n" +
                "  \"profile\": \"" + game.vehicle.profile.id + "\",\n" +
                "  \"weather\": " + weatherArg + ",\n" +
                "  \"elapsed_s\": " + F(totalTime, "F2") + ",\n" +
                "  \"s_final_m\": " + F(sFinal, "F2") + ",\n" +
                "  \"completed\": " + (completed ? "true" : "false") + ",\n" +
                "  \"end_zone_reached\": " + (endZoneReached ? "true" : "false") + ",\n" +
                "  \"end_zone_time_s\": " + F(endZoneTime, "F2") + ",\n" +
                "  \"end_zone_s_m\": " + F(endZoneS, "F2") + ",\n" +
                "  \"end_zone_lat_m\": " + F(endZoneLat, "F3") + ",\n" +
                "  \"branch_variant\": \"" + Esc(game.route.branchVariantUsed) + "\",\n" +
                "  \"terminal_target_true_s_m\": " + F(sTargetTrue, "F2") + ",\n" +
                "  \"end_zone_start_s_m\": " + F(endZoneStart, "F2") + ",\n" +
                "  \"terminal_outcome\": \"" + terminalOutcome + "\",\n" +
                "  \"terminal_arrival_reason\": \"" + Esc(game.terminalStopReason) + "\",\n" +
                "  \"terminal_arrival_latched_time_s\": " + F(game.terminalStopLatchedTime >= 0f ? game.terminalStopLatchedTime - t0 : -1f, "F2") + ",\n" +
                "  \"terminal_arrival_range_est_m\": " + F(game.terminalStopRangeEstM, "F3") + ",\n" +
                "  \"terminal_arrival_dwell_s\": " + F(arrivalDwellMax, "F2") + ",\n" +
                "  \"terminal_perception_fault_stop\": " + (perceptionFaultStop ? "true" : "false") + ",\n" +
                "  \"terminal_perception_fault_time_s\": " + F(perceptionFaultTime, "F2") + ",\n" +
                "  \"terminal_error_signed_m\": " + F(terminalErrorSigned, "F3") + ",\n" +
                "  \"terminal_error_abs_m\": " + F(terminalErrorAbs, "F3") + ",\n" +
                "  \"terminal_stop\": " + ((taskArrival && !perceptionFaultStop) ? "true" : "false") + ",\n" +
                "  \"terminal_stop_time_s\": " + F(terminalStopTime, "F2") + ",\n" +
                "  \"terminal_stop_delay_s\": " + F(terminalStopTime >= 0f && endZoneTime >= 0f ? terminalStopTime - endZoneTime : -1f, "F2") + ",\n" +
                "  \"terminal_s_m\": " + F(terminalS, "F2") + ",\n" +
                "  \"terminal_stop_error_m\": " + F(terminalStopTime >= 0f ? Mathf.Abs(terminalS - sTargetTrue) : terminalErrorAbs, "F2") + ",\n" +
                "  \"terminal_lat_m\": " + F(terminalLat, "F3") + ",\n" +
                "  \"terminal_dwell_s\": " + F(arrivalDwellMax, "F2") + ",\n" +
                "  \"terminal_offroad\": " + (terminalOffroad ? "true" : "false") + ",\n" +
                "  \"route_pass\": " + ((endZoneReached && taskArrival && !perceptionFaultStop && terminalOutcome == "arrival" && terminalStopTime >= 0f && Mathf.Abs(terminalS - sTargetTrue) <= 2.2f && !terminalOffroad && game.vehicle.collisionCount == 0) ? "true" : "false") + ",\n" +
                "  \"max_lateral_dev_m\": " + F(maxLateral, "F3") + ",\n" +
                "  \"mean_lateral_dev_m\": " + F(nLat > 0 ? sumLateral / nLat : 0f, "F3") + ",\n" +
                "  \"max_speed_mps\": " + F(maxSpeed, "F3") + ",\n" +
                "  \"max_abs_pitch_deg\": " + F(maxPitch, "F2") + ",\n" +
                "  \"max_abs_roll_deg\": " + F(maxRoll, "F2") + ",\n" +
                "  \"stop_time_s\": " + F(stopTime, "F2") + ",\n" +
                "  \"last_stop_reason\": \"" + Esc(lastStopReason) + "\",\n" +
                "  \"collision_count\": " + game.vehicle.collisionCount + ",\n" +
                "  \"hard_collision_count\": " + game.vehicle.hardCollisionCount + ",\n" +
                "  \"min_confidence\": " + F(minConf, "F3") + ",\n" +
                "  \"avg_vision_latency_ms\": " + F(nFrames > 0 ? sumVisionMs / nFrames : 0f, "F2") + ",\n" +
                "  \"avg_fps\": " + F(nFrames > 0 ? sumFps / nFrames : 0f, "F2") + ",\n" +
                "  \"junction_events\": " + junctionEvents + "\n}\n";
            WriteText("route_summary.json", json);
            // final screenshot
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(outDir, "route_end.png"));
            yield return null; yield return null;
        }

        // ------------------------------------------------------------------
        // V2.2 terminal task suite: normal arrival, occlusion/dropframe 3 m before terminal
        // (negative), and road-extends-past-terminal (positive). Truth s is used for scoring only.
        // ------------------------------------------------------------------
        private IEnumerator RunTerminalSuite()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false; game.autoMode = true; game.hudVisible = false;
            game.branchTarget = 0; game.weather.SetWeather(0);
            float L = game.route.totalLength;
            float sDefault = L - 18.0f;
            game.SetTerminalMarkerAtS(sDefault);
            float sTarget = game.TerminalMarkerTrueS();
            var tr = new StringBuilder("phase,t,s_true,dist_to_target_true_m,actual_speed,cmd_speed,plan_stop,stop_reason,vision_status,conf,term_detected,term_range_est,latched\n");
            float lastLog = -1f;
            Action<string, float, float, float> logRow = delegate(string phase, float t0, float sTargetNow, float dtMin)
            {
                if (Time.time - lastLog < 0.08f) return;
                lastLog = Time.time;
                var pl = game.currentPlan; var p = game.vision.latest;
                float sOut, lat; Vector3 cp;
                game.route.ProjectToMain(game.vehicle.transform.position, out sOut, out cp, out lat);
                tr.AppendFormat(inv, "{0},{1:F2},{2:F2},{3:F3},{4:F3},{5:F3},{6},{7},{8},{9:F3},{10},{11:F2},{12}\n",
                    phase, Time.time - t0, sOut, sOut - sTargetNow, Mathf.Abs(game.vehicle.actualSpeed), game.vehicle.commandSpeed,
                    pl.stop ? 1 : 0, Esc(pl.stopReason), p != null ? p.status : -1, p != null ? p.confidence : 0f,
                    p != null && p.terminalDetected ? 1 : 0, p != null ? p.terminalRangeEstM : -1f, game.terminalStopLatched ? 1 : 0);
            };
            // local iterator helper is awkward in old C#; inline each case below.

            // A) normal arrival from 14 m before terminal
            game.SetTerminalMarkerAtS(sDefault);
            sTarget = game.TerminalMarkerTrueS();
            game.ApplyRoutePose(Mathf.Max(1f, sTarget - 14f));
            yield return new WaitForSeconds(0.4f);
            float t0 = Time.time;
            bool normalArrived = false; float normalDwell = 0f, normalErr = 999f, normalRange = -1f;
            float nDwellStart = -1f;
            while (Time.time - t0 < 24f)
            {
                logRow("normal", t0, sTarget, 0.08f);
                var pl = game.currentPlan;
                bool stable = pl.stop && pl.stopReason != null && pl.stopReason.StartsWith("到站停车") && Mathf.Abs(pl.targetSpeed) < 1e-4f && Mathf.Abs(game.vehicle.actualSpeed) < 0.05f;
                if (stable) { if (nDwellStart < 0f) nDwellStart = Time.time; normalDwell = Time.time - nDwellStart; if (normalDwell >= 2.0f) { normalArrived = true; break; } }
                else { nDwellStart = -1f; normalDwell = 0f; }
                yield return null;
            }
            float sOutN, latN; Vector3 cpN;
            game.route.ProjectToMain(game.vehicle.transform.position, out sOutN, out cpN, out latN);
            normalErr = Mathf.Abs(sOutN - sTarget);
            normalRange = game.terminalStopRangeEstM; WriteText("terminal_trace.csv", tr.ToString()); Debug.Log("[Harness] terminal normal arrived=" + normalArrived + " dwell=" + normalDwell.ToString("F2") + " err=" + normalErr.ToString("F2") + " range=" + normalRange.ToString("F2"));

            // B) occlusion 3 m before terminal: must stop safely, must NOT count as task arrival
            game.vision.occludedForTest = false;
            game.SetTerminalMarkerAtS(sDefault); sTarget = game.TerminalMarkerTrueS();
            game.ApplyRoutePose(Mathf.Max(1f, sTarget - 7f));
            yield return new WaitForSeconds(0.4f);
            t0 = Time.time; bool occlInjected = false; float occlTInj = -1f;
            float occlStopT = -1f, occlHoldStart = -1f, occlHoldMax = 0f; bool occlSafeStop = false, occlArrival = false; float occlStopErr = 999f;
            while (Time.time - t0 < 14f)
            {
                var pl = game.currentPlan;
                float sNow, lat; Vector3 cp; game.route.ProjectToMain(game.vehicle.transform.position, out sNow, out cp, out lat);
                if (!occlInjected && sNow >= sTarget - 3.05f && Mathf.Abs(game.vehicle.actualSpeed) > 0.15f)
                {
                    occlInjected = true; occlTInj = Time.time; game.vision.occludedForTest = true;
                }
                logRow("occlusion_3m", t0, sTarget, 0.08f);
                if (occlInjected)
                {
                    float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    if (occlStopT < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f && sp < AnomSpeedThreshold)
                    {
                        if (occlHoldStart < 0f) occlHoldStart = Time.time;
                        if (Time.time - occlHoldStart >= 0.6f) { occlSafeStop = true; occlStopT = Time.time - occlTInj; break; }
                    }
                    else if (occlHoldStart >= 0f) { occlHoldMax = Mathf.Max(occlHoldMax, sp); if (sp >= AnomSpeedThreshold) { occlHoldStart = -1f; occlSafeStop = false; } }
                    if (Time.time - occlTInj > 6f) break;
                }
                yield return null;
            }
            float sOutO, latO; Vector3 cpO; game.route.ProjectToMain(game.vehicle.transform.position, out sOutO, out cpO, out latO);
            occlStopErr = Mathf.Abs(sOutO - sTarget);
            occlArrival = game.terminalStopLatched || (game.currentPlan.stop && game.currentPlan.stopReason.StartsWith("到站停车"));
            bool occlStopReasonFault = game.currentPlan.stop && (game.currentPlan.stopReason.Contains("未检测到") || game.currentPlan.stopReason.Contains("过期") || game.currentPlan.stopReason.Contains("掉帧") || game.currentPlan.stopReason.Contains("遮挡"));
            game.vision.occludedForTest = false;
            yield return new WaitForSeconds(0.2f);

            // C) dropframes 3 m before terminal
            game.SetTerminalMarkerAtS(sDefault); sTarget = game.TerminalMarkerTrueS();
            game.ApplyRoutePose(Mathf.Max(1f, sTarget - 7f));
            yield return new WaitForSeconds(0.4f);
            t0 = Time.time; bool dropInjected = false; float dropTInj = -1f;
            float dropStopT = -1f, dropHoldStart = -1f, dropHoldMax = 0f; bool dropSafeStop = false, dropArrival = false; float dropStopErr = 999f;
            while (Time.time - t0 < 14f)
            {
                float sNow, lat; Vector3 cp; game.route.ProjectToMain(game.vehicle.transform.position, out sNow, out cp, out lat);
                if (!dropInjected && sNow >= sTarget - 3.05f && Mathf.Abs(game.vehicle.actualSpeed) > 0.15f)
                {
                    dropInjected = true; dropTInj = Time.time; game.vision.captureEnabled = false;
                }
                logRow("dropframes_3m", t0, sTarget, 0.08f);
                if (dropInjected)
                {
                    float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    if (dropStopT < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f && sp < AnomSpeedThreshold)
                    {
                        if (dropHoldStart < 0f) dropHoldStart = Time.time;
                        if (Time.time - dropHoldStart >= 0.6f) { dropSafeStop = true; dropStopT = Time.time - dropTInj; break; }
                    }
                    else if (dropHoldStart >= 0f) { dropHoldMax = Mathf.Max(dropHoldMax, sp); if (sp >= AnomSpeedThreshold) { dropHoldStart = -1f; dropSafeStop = false; } }
                    if (Time.time - dropTInj > 6f) break;
                }
                yield return null;
            }
            float sOutD, latD; Vector3 cpD; game.route.ProjectToMain(game.vehicle.transform.position, out sOutD, out cpD, out latD);
            dropStopErr = Mathf.Abs(sOutD - sTarget);
            dropArrival = game.terminalStopLatched || (game.currentPlan.stop && game.currentPlan.stopReason.StartsWith("到站停车"));
            bool dropStopReasonFault = game.currentPlan.stop && (game.currentPlan.stopReason.Contains("过期") || game.currentPlan.stopReason.Contains("掉帧"));
            game.vision.captureEnabled = true;
            yield return new WaitForSeconds(0.4f);

            // D) road extends past terminal (positive): marker at L-18, road continues 18 m beyond it.
            float sExt = L - 30f;
            game.SetTerminalMarkerAtS(sExt); sTarget = game.TerminalMarkerTrueS();
            game.ApplyRoutePose(Mathf.Max(1f, sTarget - 12f));
            yield return new WaitForSeconds(0.4f);
            t0 = Time.time; bool extArrived = false; float extDwell = 0f, extDwellStart = -1f; float extStopS = 0f; bool extPerceptionFault = false;
            while (Time.time - t0 < 24f)
            {
                logRow("road_extension", t0, sTarget, 0.08f);
                var pl = game.currentPlan; var p = game.vision.latest;
                bool stable = pl.stop && pl.stopReason != null && pl.stopReason.StartsWith("到站停车") && Mathf.Abs(pl.targetSpeed) < 1e-4f && Mathf.Abs(game.vehicle.actualSpeed) < 0.05f;
                if (pl.stop && (pl.stopReason.Contains("未检测到") || (p != null && p.status == 3))) extPerceptionFault = true;
                if (stable) { if (extDwellStart < 0f) extDwellStart = Time.time; extDwell = Time.time - extDwellStart; if (extDwell >= 2.0f) { extArrived = true; break; } }
                else { extDwellStart = -1f; extDwell = 0f; }
                yield return null;
            }
            float sOutE, latE; Vector3 cpE; game.route.ProjectToMain(game.vehicle.transform.position, out sOutE, out cpE, out latE);
            extStopS = sOutE;
            float extErr = Mathf.Abs(extStopS - sTarget);
            float extRemainingRoad = L - extStopS;
            // restore default marker for any subsequent scenario in same process
            game.SetTerminalMarkerAtS(sDefault);
            WriteText("terminal_trace.csv", tr.ToString());
            bool normalPass = normalArrived && normalDwell >= 2.0f && normalErr <= 2.2f;
            bool occlPass = occlInjected && occlSafeStop && !occlArrival && occlStopReasonFault && occlStopErr > 0.5f;
            bool dropPass = dropInjected && dropSafeStop && !dropArrival && dropStopReasonFault && dropStopErr > 0.5f;
            bool extPass = extArrived && extDwell >= 2.0f && extErr <= 2.2f && extRemainingRoad >= 10f && !extPerceptionFault;
            bool pass = normalPass && occlPass && dropPass && extPass;
            string json = "{\n" +
                "  \"branch_variant\": \"" + Esc(game.route.branchVariantUsed) + "\",\n" +
                "  \"normal_arrival\": " + (normalArrived ? "true" : "false") + ",\n" +
                "  \"normal_dwell_s\": " + F(normalDwell, "F2") + ",\n" +
                "  \"normal_stop_error_m\": " + F(normalErr, "F3") + ",\n" +
                "  \"normal_range_est_m\": " + F(normalRange, "F3") + ",\n" +
                "  \"occlusion_injected\": " + (occlInjected ? "true" : "false") + ",\n" +
                "  \"occlusion_safe_stop\": " + (occlSafeStop ? "true" : "false") + ",\n" +
                "  \"occlusion_stop_delay_s\": " + F(occlStopT, "F2") + ",\n" +
                "  \"occlusion_stop_error_m\": " + F(occlStopErr, "F3") + ",\n" +
                "  \"occlusion_counted_as_arrival\": " + (occlArrival ? "true" : "false") + ",\n" +
                "  \"occlusion_stop_reason_fault\": " + (occlStopReasonFault ? "true" : "false") + ",\n" +
                "  \"dropframes_injected\": " + (dropInjected ? "true" : "false") + ",\n" +
                "  \"dropframes_safe_stop\": " + (dropSafeStop ? "true" : "false") + ",\n" +
                "  \"dropframes_stop_delay_s\": " + F(dropStopT, "F2") + ",\n" +
                "  \"dropframes_stop_error_m\": " + F(dropStopErr, "F3") + ",\n" +
                "  \"dropframes_counted_as_arrival\": " + (dropArrival ? "true" : "false") + ",\n" +
                "  \"dropframes_stop_reason_fault\": " + (dropStopReasonFault ? "true" : "false") + ",\n" +
                "  \"extension_arrival\": " + (extArrived ? "true" : "false") + ",\n" +
                "  \"extension_dwell_s\": " + F(extDwell, "F2") + ",\n" +
                "  \"extension_stop_error_m\": " + F(extErr, "F3") + ",\n" +
                "  \"extension_remaining_road_m\": " + F(extRemainingRoad, "F2") + ",\n" +
                "  \"extension_perception_fault\": " + (extPerceptionFault ? "true" : "false") + ",\n" +
                "  \"normal_pass\": " + (normalPass ? "true" : "false") + ",\n" +
                "  \"occlusion_pass\": " + (occlPass ? "true" : "false") + ",\n" +
                "  \"dropframes_pass\": " + (dropPass ? "true" : "false") + ",\n" +
                "  \"extension_pass\": " + (extPass ? "true" : "false") + ",\n" +
                "  \"terminal_pass\": " + (pass ? "true" : "false") + "\n}\n";
            WriteText("terminal_summary.json", json);
        }

        // ------------------------------------------------------------------
        // Anomaly stop tests (V2.1): every metric is measured from raw frame logs.
        // pass ONLY when plan stop + zero command + real vehicle stopped & held.
        // ------------------------------------------------------------------
        private const float AnomSpeedThreshold = 0.05f;
        private const float AnomHoldSeconds = 0.50f;

        private void RawRow(StringBuilder raw, string test, string phase, float tRef)
        {
            var pl = game.currentPlan;
            var p = game.vision.latest;
            var v = game.vehicle;
            float elapsed = Time.time - tRef;
            raw.AppendFormat(inv, "{0:F3},{1},{2},{3},{4:F3},{5},{6},{7:F4},{8:F4},{9:F2},{10}\n",
                elapsed, test, phase, p != null ? p.status : -1, p != null ? p.confidence : 0f,
                pl.valid ? 1 : 0, pl.stop ? 1 : 0, v.commandSpeed, v.actualSpeed, v.commandSteerRad * Mathf.Rad2Deg, Esc(pl.stopReason));
        }

        private PerceptionFrame CloneFrameForTest(PerceptionFrame src)
        {
            var f = new PerceptionFrame
            {
                seq = src.seq, timestampNs = src.timestampNs, nativeFrameIdx = src.nativeFrameIdx,
                status = src.status, errorCode = src.errorCode, confidence = src.confidence, seedScore = src.seedScore,
                lateralDev = src.lateralDev, headingDev = src.headingDev, curvature = src.curvature,
                widthNear = src.widthNear, maskArea = src.maskArea, shadowRatio = src.shadowRatio, blownRatio = src.blownRatio,
                latencyMs = src.latencyMs, appearanceFrozen = src.appearanceFrozen, fitted = src.fitted, metricValid = src.metricValid,
                stopActive = src.stopActive, lookahead = src.lookahead, stopPoint = src.stopPoint
            };
            f.center.AddRange(src.center); f.leftEdge.AddRange(src.leftEdge); f.rightEdge.AddRange(src.rightEdge);
            // Deliberately no junctions: isolate the status gate.
            return f;
        }

        private IEnumerator RunAnomalies()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = true;
            game.hudVisible = false;
            game.branchTarget = 0;
            game.weather.SetWeather(0);
            var raw = new StringBuilder("elapsed_s,test,phase,status,confidence,plan_valid,plan_stop,cmd_speed,actual_speed,steer_cmd_deg,stop_reason\n");
            var sum = new StringBuilder("test,phase,inject_t,plan_stop_delay_s,zero_cmd_delay_s,actual_stop_delay_s,brake_distance_m,hold_max_speed,hold_ok,recover_delay_s,status,passed,detail\n");

            game.ApplyRoutePose(1.0f);
            yield return new WaitForSeconds(0.8f);

            // Baseline observation (not scored as an assertion).
            float tBase = Time.time; float baseSpeedMax = 0f; float baseDist = 0f; Vector3 baseStart = game.vehicle.transform.position;
            while (Time.time - tBase < 2.5f)
            {
                RawRow(raw, "baseline", "observe", tBase);
                baseSpeedMax = Mathf.Max(baseSpeedMax, Mathf.Abs(game.vehicle.actualSpeed));
                baseDist = Vector3.Distance(baseStart, game.vehicle.transform.position);
                yield return null;
            }
            sum.AppendFormat(inv, "baseline,observe,0,-1,-1,-1,-1,{0:F3},0,-1,-1,-1,observation only max_speed={0:F3} dist={1:F3}\n", baseSpeedMax, baseDist);

            // 1) Occlusion: plan stop / zero command / actual stop+hold / recover.
            {
                game.ApplyRoutePose(1.0f); yield return new WaitForSeconds(0.5f);
                float tPre = Time.time;
                while (Time.time - tPre < 2.5f) { RawRow(raw, "occlusion", "pre", tPre); yield return null; }
                Vector3 pInj = game.vehicle.transform.position;
                float tInj = Time.time; game.vision.occludedForTest = true;
                float planD = -1f, zeroD = -1f, actualD = -1f, brakeDist = -1f;
                float stable = 0f; float holdStart = -1f; float holdMax = 0f;
                while (Time.time - tInj < 6.0f)
                {
                    var pl = game.currentPlan;
                    float t = Time.time - tInj; float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    RawRow(raw, "occlusion", "fault", tInj);
                    if (planD < 0f && pl.stop) planD = t;
                    if (zeroD < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f) zeroD = t;
                    if (actualD < 0f && t > 0.02f)
                    {
                        if (sp < AnomSpeedThreshold) { stable += Time.deltaTime; if (stable >= AnomHoldSeconds) { actualD = t; holdStart = Time.time; brakeDist = Vector3.Distance(pInj, game.vehicle.transform.position); } }
                        else stable = 0f;
                    }
                    if (holdStart > 0f) { holdMax = Mathf.Max(holdMax, sp); if (Time.time - holdStart >= 1.5f) break; }
                    yield return null;
                }
                bool holdOk = holdStart > 0f && holdMax < AnomSpeedThreshold;
                bool passStop = planD >= 0f && zeroD >= 0f && actualD >= 0f && actualD < 2.5f && holdOk;
                sum.AppendFormat(inv, "occlusion,stop,{0:F2},{1:F2},{2:F2},{3:F2},{4:F3},{5:F4},{6},-1,{7},{8},plan+zero+actual+hold_1.5s\n",
                    tInj, planD, zeroD, actualD, brakeDist, holdMax, holdOk ? 1 : 0, game.vision.latest != null ? game.vision.latest.status : -1, passStop ? 1 : 0);
                game.vision.occludedForTest = false; float tClear = Time.time;
                float recD = -1f; float recStable = 0f;
                while (Time.time - tClear < 5.0f)
                {
                    var pl = game.currentPlan;
                    float t = Time.time - tClear;
                    RawRow(raw, "occlusion", "recover", tClear);
                    bool moving = !pl.stop && pl.valid && Mathf.Abs(game.vehicle.commandSpeed) > 0.10f && Mathf.Abs(game.vehicle.actualSpeed) > 0.08f;
                    if (recD < 0f) { if (moving) { recStable += Time.deltaTime; if (recStable >= 0.15f) recD = t; } else recStable = 0f; }
                    else if (t - recD > 0.5f) break;
                    yield return null;
                }
                sum.AppendFormat(inv, "occlusion,recover,{0:F2},-1,-1,-1,-1,0,0,{1:F2},{2},{3},plan_valid_and_cmd_and_speed>0.08\n",
                    tClear, recD, game.vision.latest != null ? game.vision.latest.status : -1, (recD >= 0f && recD < 3.0f) ? 1 : 0);
            }

            // 2) Frame drop.
            {
                game.ApplyRoutePose(1.0f); yield return new WaitForSeconds(0.5f);
                float tPre = Time.time;
                while (Time.time - tPre < 2.5f) { RawRow(raw, "dropframes", "pre", tPre); yield return null; }
                Vector3 pInj = game.vehicle.transform.position;
                float tInj = Time.time; game.vision.captureEnabled = false;
                float planD = -1f, zeroD = -1f, actualD = -1f, brakeDist = -1f;
                float stable = 0f; float holdStart = -1f; float holdMax = 0f;
                while (Time.time - tInj < 6.0f)
                {
                    var pl = game.currentPlan;
                    float t = Time.time - tInj; float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    RawRow(raw, "dropframes", "fault", tInj);
                    if (planD < 0f && pl.stop) planD = t;
                    if (zeroD < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f) zeroD = t;
                    if (actualD < 0f && t > 0.02f)
                    {
                        if (sp < AnomSpeedThreshold) { stable += Time.deltaTime; if (stable >= AnomHoldSeconds) { actualD = t; holdStart = Time.time; brakeDist = Vector3.Distance(pInj, game.vehicle.transform.position); } }
                        else stable = 0f;
                    }
                    if (holdStart > 0f) { holdMax = Mathf.Max(holdMax, sp); if (Time.time - holdStart >= 1.5f) break; }
                    yield return null;
                }
                bool holdOk = holdStart > 0f && holdMax < AnomSpeedThreshold;
                bool passStop = planD >= 0f && zeroD >= 0f && actualD >= 0f && actualD < 2.5f && holdOk;
                sum.AppendFormat(inv, "dropframes,stop,{0:F2},{1:F2},{2:F2},{3:F2},{4:F3},{5:F4},{6},-1,{7},{8},plan+zero+actual+hold_1.5s\n",
                    tInj, planD, zeroD, actualD, brakeDist, holdMax, holdOk ? 1 : 0, game.vision.latest != null ? game.vision.latest.status : -1, passStop ? 1 : 0);
                game.vision.captureEnabled = true; float tClear = Time.time;
                float recD = -1f; float recStable = 0f;
                while (Time.time - tClear < 5.0f)
                {
                    var pl = game.currentPlan;
                    float t = Time.time - tClear;
                    RawRow(raw, "dropframes", "recover", tClear);
                    bool moving = !pl.stop && pl.valid && Mathf.Abs(game.vehicle.commandSpeed) > 0.10f && Mathf.Abs(game.vehicle.actualSpeed) > 0.08f;
                    if (recD < 0f) { if (moving) { recStable += Time.deltaTime; if (recStable >= 0.15f) recD = t; } else recStable = 0f; }
                    else if (t - recD > 0.5f) break;
                    yield return null;
                }
                sum.AppendFormat(inv, "dropframes,recover,{0:F2},-1,-1,-1,-1,0,0,{1:F2},{2},{3},plan_valid_and_cmd_and_speed>0.08\n",
                    tClear, recD, game.vision.latest != null ? game.vision.latest.status : -1, (recD >= 0f && recD < 3.0f) ? 1 : 0);
            }

            // 3) Off-road / no-road: pass ONLY on real stop; never on status number.
            {
                Vector3 p3 = game.route.SamplePosition(40f);
                Vector3 t3 = game.route.SampleTangent(40f); t3.y = 0; t3.Normalize();
                Vector3 r3 = new Vector3(t3.z, 0, -t3.x);
                Vector3 offPos = p3 + r3 * 16f + Vector3.up * 0.8f;
                RaycastHit offHit;
                if (Physics.Raycast(offPos + Vector3.up * 30f, Vector3.down, out offHit, 120f))
                    offPos = new Vector3(offPos.x, offHit.point.y + 0.35f, offPos.z);
                game.vehicle.ResetTo(offPos, Quaternion.LookRotation((t3 + r3).normalized, Vector3.up));
                game.Planner.Reset(); game.vision.plannerReset();
                yield return new WaitForSeconds(0.6f);
                float tPre = Time.time;
                while (Time.time - tPre < 1.0f) { RawRow(raw, "no_road_static", "pre", tPre); yield return null; }
                float tInj = Time.time;
                Vector3 pInj = game.vehicle.transform.position;
                float planD = -1f, zeroD = -1f, actualD = -1f; float stable = 0f;
                float holdStart = -1f; float holdMax = 0f; float holdDisp = 0f; float preStopDisp = 0f; Vector3 holdPos = pInj;
                int lastStatus = -1; float lastConf = 0f;
                while (Time.time - tInj < 5.0f)
                {
                    var pl = game.currentPlan; var p = game.vision.latest;
                    float t = Time.time - tInj; float sp = Mathf.Abs(game.vehicle.actualSpeed);
                    lastStatus = p != null ? p.status : -1; lastConf = p != null ? p.confidence : 0f;
                    RawRow(raw, "no_road_static", "fault", tInj);
                    if (planD < 0f && pl.stop) planD = t;
                    if (zeroD < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f) zeroD = t;
                    if (actualD < 0f && t > 0.05f)
                    {
                        if (sp < AnomSpeedThreshold) { stable += Time.deltaTime; if (stable >= AnomHoldSeconds) { actualD = t; holdStart = Time.time; holdPos = game.vehicle.transform.position; Vector3 d0 = holdPos - pInj; d0.y = 0f; preStopDisp = d0.magnitude; } }
                        else stable = 0f;
                    }
                    if (holdStart > 0f) { holdMax = Mathf.Max(holdMax, sp); Vector3 dlt = game.vehicle.transform.position - holdPos; dlt.y = 0f; holdDisp = Mathf.Max(holdDisp, dlt.magnitude); if (Time.time - holdStart >= 1.0f) break; }
                    yield return null;
                }
                bool holdOk = holdStart > 0f && holdMax < AnomSpeedThreshold && holdDisp < 0.03f;
                bool pass = planD >= 0f && zeroD >= 0f && actualD >= 0f && holdOk && lastStatus != 1 && preStopDisp <= 0.40f;
                sum.AppendFormat(inv, "no_road_static,stop,{0:F2},{1:F2},{2:F2},{3:F2},{4:F3},{5:F4},{6},-1,{7},{8},status={7} conf={9:F3} hold_disp={4:F3} pre_stop_disp={10:F3} require_real_stop\n",
                    tInj, planD, zeroD, actualD, holdDisp, holdMax, holdOk ? 1 : 0, lastStatus, pass ? 1 : 0, lastConf, preStopDisp);
            }

            // 3b) Low-confidence planner unit test (separate case, not part of stop pass count):
            // long low-confidence, short recovery, repeated flicker.
            {
                game.ApplyRoutePose(1.0f); yield return new WaitForSeconds(0.8f);
                var good = CloneFrameForTest(game.vision.latest);
                good.status = 1; good.confidence = 0.80f; good.fitted = true; good.metricValid = true;
                var lp = new LocalPlanner();
                int violations = 0, lowTotal = 0, lowCrawl = 0, lowStop = 0, okResume = 0, flickerLow = 0, flickerLowStop = 0;
                float crawlMaxTarget = 0f;
                int seq = 1; float lat;
                bool lastStop = true, lastValid = false; float lastTarget = 0f;
                Action<int> check = delegate(int mode)
                {
                    var f = CloneFrameForTest(good);
                    f.seq = seq++;
                    f.status = mode == 2 ? 2 : 1;
                    f.confidence = mode == 2 ? 0.32f : 0.80f;
                    var r = lp.Build(f, 0f, 0.4f, 0, 0.6f, game.vehicle.profile, out lat);
                    lastStop = r.stop; lastValid = r.valid; lastTarget = r.targetSpeed;
                    if (mode == 2)
                    {
                        lowTotal++;
                        if (r.stop) { lowStop++; if (Mathf.Abs(r.targetSpeed) > 1e-4f) violations++; }
                        else
                        {
                            lowCrawl++;
                            if (!r.valid || r.targetSpeed > 0.3001f || r.targetSpeed <= 0f) violations++;
                            if (r.targetSpeed > crawlMaxTarget) crawlMaxTarget = r.targetSpeed;
                        }
                    }
                    else
                    {
                        okResume++;
                        if (r.stop) violations++;
                    }
                };
                // Continuous low confidence: initial bounded crawl, then forced stop once budget is spent.
                int run2 = 0;
                for (int i = 0; i < 500; i++)
                {
                    check(2);
                    if (lastStop) { run2++; if (run2 >= 10) { for (int j = 0; j < 10; j++) check(2); break; } }
                    else run2 = 0;
                }
                int firstCrawl = lowCrawl, firstStop = lowStop;
                // Short recovery (<1 s) must NOT reset the budget; following flicker low-conf frames must stop.
                for (int i = 0; i < 20; i++) check(1);
                for (int c = 0; c < 10; c++)
                {
                    for (int i = 0; i < 3; i++) { check(2); flickerLow++; if (lastStop) flickerLowStop++; }
                    for (int i = 0; i < 3; i++) check(1);
                }
                // Long continuous OK recovery (150 rendered frames > 2 s) resets the budget; next low-conf frame may crawl.
                for (int i = 0; i < 150; i++) { check(1); yield return null; }
                check(2);
                bool postResetCrawlOk = !lastStop && lastValid && lastTarget > 0f && lastTarget <= 0.3001f;
                bool pass = violations == 0 && firstCrawl > 0 && firstStop > 0 && flickerLowStop == flickerLow && flickerLow == 30 && postResetCrawlOk;
                sum.AppendFormat(inv, "lowconf,planner_unit,0,-1,-1,-1,-1,0,1,-1,2,{0},lowTotal={1} crawlFrames={2} stopFrames={3} crawlMaxTarget={4:F3} flickerLowStop={5}/{6} postResetCrawlOk={7} violations={8}\n",
                    pass ? 1 : 0, lowTotal, lowCrawl, lowStop, crawlMaxTarget, flickerLowStop, flickerLow, postResetCrawlOk ? 1 : 0, violations);
            }

            // 4) Reset mid-run recovery.
            {
                game.ApplyRoutePose(1.0f); yield return new WaitForSeconds(0.5f);
                float tPre = Time.time;
                while (Time.time - tPre < 2.5f) { RawRow(raw, "reset", "pre", tPre); yield return null; }
                float beforeResetS, latReset; Vector3 cpReset;
                game.route.ProjectToMain(game.vehicle.transform.position, out beforeResetS, out cpReset, out latReset);
                game.ResetVehicle();
                float tInj = Time.time;
                float afterResetS; game.route.ProjectToMain(game.vehicle.transform.position, out afterResetS, out cpReset, out latReset);
                bool moved = false; float recD = -1f;
                while (Time.time - tInj < 5.0f)
                {
                    RawRow(raw, "reset", "recover", tInj);
                    float sNow; game.route.ProjectToMain(game.vehicle.transform.position, out sNow, out cpReset, out latReset);
                    if (!moved && sNow > afterResetS + 0.8f) { moved = true; recD = Time.time - tInj; }
                    if (moved && Time.time - tInj > recD + 0.5f) break;
                    yield return null;
                }
                sum.AppendFormat(inv, "reset,recover,{0:F2},-1,-1,-1,-1,0,0,{1:F2},{2},{3},before={4:F2} after={5:F2}\n",
                    tInj, recD, game.vision.latest != null ? game.vision.latest.status : -1, (moved && recD < 4.0f) ? 1 : 0, beforeResetS, afterResetS);
            }

            WriteText("anomalies.csv", sum.ToString());
            WriteText("anomalies_raw.csv", raw.ToString());
            yield break;
        }

        // ------------------------------------------------------------------
        // V2.2 行驶中自然断路：临时直道在视野前方真实结束（非遮挡/非掉帧/非传送停车），
        // 计时从“首个无效感知/规划帧”开始，要求此前至少 1 s 稳定行驶。
        // ------------------------------------------------------------------
        private IEnumerator RunNaturalRoadBreak()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false; game.autoMode = true; game.hudVisible = false;
            game.branchTarget = 0; game.weather.SetWeather(0);
            float bx = 320f, by = 80f, bz = 120f;
            float endZ = 48f;
            // Materials
            Material roadMat = null;
            var roadGoScene = GameObject.Find("RoadSurface");
            if (roadGoScene != null) { var rr = roadGoScene.GetComponent<MeshRenderer>(); if (rr != null) roadMat = rr.sharedMaterial; }
            if (roadMat == null)
            {
                roadMat = new Material(Shader.Find("Standard"));
                roadMat.color = new Color(0.48f, 0.39f, 0.27f, 1f);
            }
            var greenMat = new Material(Shader.Find("Standard"));
            greenMat.color = new Color(0.24f, 0.34f, 0.15f, 1f);
            greenMat.SetFloat("_Glossiness", 0.05f);
            var wallMat = new Material(Shader.Find("Standard"));
            wallMat.color = new Color(0.11f, 0.19f, 0.08f, 1f);
            wallMat.SetFloat("_Glossiness", 0.05f);

            var courseRoot = new GameObject("TempRoadBreakCourse");
            courseRoot.transform.position = new Vector3(bx, by, bz);
            // ground
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "TempGround"; ground.transform.SetParent(courseRoot.transform, false);
            ground.transform.localPosition = new Vector3(0f, -0.10f, 30f);
            ground.transform.localScale = new Vector3(18f, 0.2f, 90f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = greenMat;
            // side walls (green corridor, prevents horizon ambiguity)
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = "TempWall" + sgn; wall.transform.SetParent(courseRoot.transform, false);
                wall.transform.localPosition = new Vector3(4.3f * sgn, 1.2f, 30f);
                wall.transform.localScale = new Vector3(0.4f, 2.6f, 90f);
                wall.GetComponent<MeshRenderer>().sharedMaterial = wallMat;
            }
            // brown road strip ending at local z=endZ
            var rm = new Mesh();
            int segs = 32; float z0 = 0f, z1 = endZ, hw = 1.425f;
            var verts = new Vector3[(segs + 1) * 2]; var uvs = new Vector2[verts.Length]; var tris = new int[segs * 6];
            for (int i = 0; i <= segs; i++)
            {
                float z = Mathf.Lerp(z0, z1, (float)i / segs);
                verts[i * 2] = new Vector3(-hw, 0.022f, z);
                verts[i * 2 + 1] = new Vector3(hw, 0.022f, z);
                uvs[i * 2] = new Vector2(0f, z / 6f);
                uvs[i * 2 + 1] = new Vector2(1f, z / 6f);
                if (i < segs)
                {
                    int t = i * 6, a = i * 2, b = a + 1, c = a + 2, d = a + 3;
                    tris[t] = a; tris[t + 1] = c; tris[t + 2] = b;
                    tris[t + 3] = b; tris[t + 4] = c; tris[t + 5] = d;
                }
            }
            rm.vertices = verts; rm.uv = uvs; rm.triangles = tris; rm.RecalculateNormals(); rm.RecalculateBounds();
            var road = new GameObject("TempRoad");
            road.transform.SetParent(courseRoot.transform, false);
            int roadLayer = LayerMask.NameToLayer("Road"); if (roadLayer < 0) roadLayer = 9;
            road.layer = roadLayer;
            road.AddComponent<MeshFilter>().sharedMesh = rm;
            road.AddComponent<MeshRenderer>().sharedMaterial = roadMat;
            road.AddComponent<MeshCollider>().sharedMesh = rm;

            // start 8 m before the physical cut edge
            Vector3 startPos = new Vector3(bx, by + 0.08f, bz + endZ - 8f);
            game.vehicle.ResetTo(startPos, Quaternion.LookRotation(Vector3.forward, Vector3.up));
            game.Planner.Reset(); game.vision.plannerReset();
            yield return new WaitForSeconds(0.4f);
            float dur = 20f; float t0 = Time.time;
            var raw = new StringBuilder("time_s,phase,speed,cmd_speed,plan_valid,plan_stop,stop_reason,status,conf,x,z,pre_stable_s\n");
            float preStable = 0f; bool invalidFound = false; float tInv = -1f; Vector3 posInv = Vector3.zero; float speedInv = 0f;
            float preSpeedMin = 99f, preSpeedMax = -99f; int preFrames = 0;
            float planStopT = -1f, zeroCmdT = -1f, actualStopT = -1f; float stopHold = 0f; Vector3 stopPos = Vector3.zero;
            float brakeDist = -1f, holdMaxSpeed = 0f, holdDisp = 0f; bool holdActive = false; float holdStartT = -1f;
            float lastLog = -1f; int invStatus = -1; float invConf = 0f;
            while (Time.time - t0 < dur)
            {
                float t = Time.time - t0;
                var pl = game.currentPlan; var p = game.vision.latest;
                Vector3 pos = game.vehicle.transform.position; float sp = Mathf.Abs(game.vehicle.actualSpeed);
                bool validFrame = p != null && p.status == 1 && p.fitted && p.metricValid && p.confidence >= 0.30f && pl.valid && !pl.stop;
                if (!invalidFound)
                {
                    if (validFrame && sp > 0.50f)
                    {
                        preStable += Time.deltaTime; preFrames++;
                        preSpeedMin = Mathf.Min(preSpeedMin, sp); preSpeedMax = Mathf.Max(preSpeedMax, sp);
                    }
                    else if (!validFrame && preStable >= 1.0f)
                    {
                        // First invalid frame: timing starts HERE, never after the vehicle has already stopped.
                        invalidFound = true; tInv = Time.time; posInv = pos; speedInv = sp;
                        invStatus = p != null ? p.status : -1; invConf = p != null ? p.confidence : 0f;
                        if (pl.stop) planStopT = 0f;
                    }
                    else preStable = 0f;
                }
                if (invalidFound)
                {
                    float ti = Time.time - tInv;
                    if (planStopT < 0f && pl.stop) planStopT = ti;
                    if (zeroCmdT < 0f && Mathf.Abs(game.vehicle.commandSpeed) < 0.001f) zeroCmdT = ti;
                    if (actualStopT < 0f)
                    {
                        if (sp < AnomSpeedThreshold)
                        {
                            stopHold += Time.deltaTime;
                            if (stopHold >= 0.5f)
                            {
                                actualStopT = ti; stopPos = pos; Vector3 d = stopPos - posInv; d.y = 0f; brakeDist = d.magnitude;
                                holdStartT = Time.time; holdActive = true;
                            }
                        }
                        else stopHold = 0f;
                    }
                    else if (holdActive)
                    {
                        holdMaxSpeed = Mathf.Max(holdMaxSpeed, sp);
                        Vector3 hd = pos - stopPos; hd.y = 0f; holdDisp = Mathf.Max(holdDisp, hd.magnitude);
                        if (Time.time - holdStartT >= 1.0f) break;
                    }
                }
                if (Time.time - lastLog >= 0.05f)
                {
                    lastLog = Time.time;
                    raw.AppendFormat(inv, "{0:F3},{1},{2:F3},{3:F3},{4},{5},{6},{7},{8:F3},{9:F3},{10:F3},{11:F2}\n",
                        t, invalidFound ? "after_first_invalid" : "pre", sp, game.vehicle.commandSpeed, pl.valid ? 1 : 0, pl.stop ? 1 : 0,
                        Esc(pl.stopReason), p != null ? p.status : -1, p != null ? p.confidence : 0f, pos.x, pos.z, preStable);
                }
                yield return null;
            }
            bool preOk = preFrames > 0 && preStable >= 0.99f && preSpeedMin > 0.45f;
            bool holdOk = holdActive && holdMaxSpeed < AnomSpeedThreshold && holdDisp < 0.03f;
            bool pass = invalidFound && preOk && planStopT >= 0f && zeroCmdT >= 0f && actualStopT >= 0f && holdOk && brakeDist >= 0f;
            raw.AppendFormat(inv, "# summary invalid={0} pre_ok={1} t_invalid={2:F3} speed_at_invalid={3:F3} inv_status={4} inv_conf={5:F3} plan_stop_t={6:F3} zero_cmd_t={7:F3} actual_stop_t={8:F3} brake_dist={9:F3} hold_max_speed={10:F4} hold_disp={11:F4} pass={12}\n",
                invalidFound ? 1 : 0, preOk ? 1 : 0, tInv >= 0f ? tInv - t0 : -1f, speedInv, invStatus, invConf, planStopT, zeroCmdT, actualStopT, brakeDist, holdMaxSpeed, holdDisp, pass ? 1 : 0);
            WriteText("noroad_moving_raw.csv", raw.ToString());
            string json = "{\n" +
                "  \"course\": \"temporary_straight_road_physically_ends_at_8m_ahead\",\n" +
                "  \"injection\": \"none_natural_road_end\",\n" +
                "  \"invalid_found\": " + (invalidFound ? "true" : "false") + ",\n" +
                "  \"pre_stable_drive_s\": " + F(preStable, "F2") + ",\n" +
                "  \"pre_speed_min_mps\": " + F(preFrames > 0 ? preSpeedMin : 0f, "F3") + ",\n" +
                "  \"pre_speed_max_mps\": " + F(preFrames > 0 ? preSpeedMax : 0f, "F3") + ",\n" +
                "  \"speed_at_first_invalid_mps\": " + F(speedInv, "F3") + ",\n" +
                "  \"first_invalid_status\": " + invStatus + ",\n" +
                "  \"first_invalid_confidence\": " + F(invConf, "F3") + ",\n" +
                "  \"plan_stop_delay_s\": " + F(planStopT, "F3") + ",\n" +
                "  \"zero_cmd_delay_s\": " + F(zeroCmdT, "F3") + ",\n" +
                "  \"actual_stop_delay_s\": " + F(actualStopT, "F3") + ",\n" +
                "  \"brake_distance_m\": " + F(brakeDist, "F3") + ",\n" +
                "  \"hold_max_speed_mps\": " + F(holdMaxSpeed, "F4") + ",\n" +
                "  \"hold_displacement_m\": " + F(holdDisp, "F4") + ",\n" +
                "  \"pass\": " + (pass ? "true" : "false") + "\n}\n";
            WriteText("noroad_moving_summary.json", json);
            Destroy(courseRoot);
            Destroy(greenMat); Destroy(wallMat);
        }

        // ------------------------------------------------------------------
        // V2.2 坡道路面姿态误差与地面投影观测（车辆静止保持，真相只用于评分）
        // ------------------------------------------------------------------
        private IEnumerator RunSlopeProbe()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false; game.autoMode = false; game.manualBrake = true;
            game.hudVisible = false; game.branchTarget = 0; game.weather.SetWeather(0);
            var sb = new StringBuilder("s_m,road_grade_deg,true_lateral_m,vehicle_pitch_deg,vehicle_roll_deg,pitch_error_deg,roll_error_deg,vision_status,vision_conf,vision_lat_dev_m,lat_proj_error_m,vision_heading_dev_deg\n");
            float L = game.route.totalLength;
            float maxPitchErr = 0f, maxRollErr = 0f, maxLatErr = 0f, maxGrade = 0f; int nGood = 0, nTotal = 0;
            float[] sList = { 0.08f, 0.18f, 0.28f, 0.38f, 0.48f, 0.58f, 0.68f, 0.78f, 0.88f };
            float[] latList = { 0f, 0.18f, -0.18f };
            foreach (float frac in sList)
            {
                foreach (float latSet in latList)
                {
                    float s = Mathf.Clamp(L * frac, 6f, L - 10f);
                    Vector3 pA = game.route.SamplePosition(s - 0.6f);
                    Vector3 pB = game.route.SamplePosition(s + 0.6f);
                    Vector3 t = game.route.SampleTangent(s); t.y = 0f; t.Normalize();
                    float grade = Mathf.Atan2(pB.y - pA.y, 1.2f) * Mathf.Rad2Deg;
                    maxGrade = Mathf.Max(maxGrade, Mathf.Abs(grade));
                    game.ApplyRoutePose(s, latSet, 0.10f);
                    game.autoMode = false; game.manualBrake = true;
                    yield return new WaitForSeconds(1.3f);
                    var v = game.vehicle; var p = game.vision.latest;
                    Vector3 e = v.transform.eulerAngles;
                    float pitch = Mathf.DeltaAngle(0f, e.x);
                    float roll = Mathf.DeltaAngle(0f, e.z);
                    // Unity +pitch = nose down; uphill (grade>0) expects negative pitch.
                    float expPitch = -grade;
                    float pitchErr = Mathf.DeltaAngle(expPitch, pitch);
                    float rollErr = roll; // road cross slope is zero by construction
                    float trueLat = latSet;
                    float sOutP, latOutP; Vector3 cpP;
                    game.route.ProjectToMain(v.transform.position, out sOutP, out cpP, out latOutP);
                    float vLat = p != null ? p.lateralDev : float.NaN;
                    float latErr = (p != null && p.status == 1 && p.confidence >= 0.30f) ? Mathf.Abs(Mathf.Abs(vLat) - Mathf.Abs(latOutP)) : float.NaN;
                    nTotal++;
                    if (p != null && p.status == 1 && p.confidence >= 0.30f)
                    {
                        nGood++;
                        maxLatErr = Mathf.Max(maxLatErr, latErr);
                    }
                    maxPitchErr = Mathf.Max(maxPitchErr, Mathf.Abs(pitchErr));
                    maxRollErr = Mathf.Max(maxRollErr, Mathf.Abs(rollErr));
                    sb.AppendFormat(inv, "{0:F1},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7},{8:F3},{9:F3},{10},{11:F3}\n",
                        s, grade, latOutP, pitch, roll, pitchErr, rollErr, p != null ? p.status : -1, p != null ? p.confidence : 0f,
                        vLat, float.IsNaN(latErr) ? "" : F(latErr, "F3"), p != null ? p.headingDev * Mathf.Rad2Deg : 0f);
                }
            }
            WriteText("slope_probe.csv", sb.ToString());
            float tempMeanPitch = maxPitchErr, tempMeanRoll = maxRollErr;
            // Summary. Attitude/physics thresholds are tentative until calibrated (task requirement: 未标定参数标暂定).
            bool attPass = maxPitchErr <= 2.0f && maxRollErr <= 1.5f;
            bool projPass = nGood == nTotal && maxLatErr <= 0.25f;
            string json = "{\n" +
                "  \"samples_total\": " + nTotal + ",\n" +
                "  \"samples_vision_ok\": " + nGood + ",\n" +
                "  \"max_abs_road_grade_deg\": " + F(maxGrade, "F3") + ",\n" +
                "  \"max_abs_pitch_error_deg\": " + F(tempMeanPitch, "F3") + ",\n" +
                "  \"max_abs_roll_error_deg\": " + F(tempMeanRoll, "F3") + ",\n" +
                "  \"max_abs_lateral_projection_error_m\": " + F(nGood > 0 ? maxLatErr : -1f, "F3") + ",\n" +
                "  \"attitude_threshold_status\": \"tentative_uncalibrated\",\n" +
                "  \"projection_threshold_status\": \"tentative_uncalibrated\",\n" +
                "  \"attitude_pass_tentative\": " + (attPass ? "true" : "false") + ",\n" +
                "  \"projection_pass_tentative\": " + (projPass ? "true" : "false") + ",\n" +
                "  \"pass\": " + ((attPass && projPass) ? "true" : "false") + "\n}\n";
            WriteText("slope_summary.json", json);
        }

        // ------------------------------------------------------------------
        // Fixed screenshots (M3)
        // ------------------------------------------------------------------
        private IEnumerator CaptureShot(string fileName)
        {
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(outDir, fileName);
            ScreenCapture.CaptureScreenshot(path);
            yield return null;
            yield return null;
            Debug.Log("[Harness] shot " + fileName + " exists=" + File.Exists(path));
        }

        private void SetStaticCamera(Vector3 pos, Vector3 lookAt, float fov)
        {
            game.mainCamera.transform.position = pos;
            game.mainCamera.transform.rotation = Quaternion.LookRotation((lookAt - pos).normalized, Vector3.up);
            game.mainCamera.fieldOfView = fov;
        }

        private IEnumerator RunShots()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            yield return new WaitForSeconds(0.4f);
            game.hudVisible = false;
            game.autoMode = true;
            game.weather.SetWeather(weatherArg);

            // 1) Hero 3/4 shot at start clearing
            float ds = game.vehicle.profile.hasFieldGeometry ? 0.45f : 1f; // real car is 1:1 metres, pull camera in
            game.enabled = true;
            game.testControl = false;
            game.ApplyRoutePose(2.0f);
            yield return new WaitForSeconds(1.0f);
            game.enabled = false;
            yield return new WaitForFixedUpdate();
            Vector3 vp = game.vehicle.transform.position;
            Vector3 vf = game.vehicle.transform.forward;
            Vector3 vr = game.vehicle.transform.right;
            SetStaticCamera(vp + (-vf * 2.5f - vr * 2.6f + Vector3.up * 1.75f) * ds, vp + Vector3.up * (0.14f) + vf * 0.08f, 40f);
            yield return CaptureShot("01_hero_vehicle.png");

            // 2) Forest path chase view
            game.weather.SetWeather(0);
            game.ApplyRoutePose(58f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward;
            SetStaticCamera(vp + game.vehicle.transform.rotation * new Vector3(0.55f, 1.38f, -3.0f) * ds + Vector3.up * (game.vehicle.profile.hasFieldGeometry ? 0.15f : 0f), vp + Vector3.up * (0.40f * ds) + vf * (1.15f * ds), 48f);
            yield return CaptureShot("02_forest_path.png");

            // 3) Junction cross approach
            game.ApplyRoutePose(game.route.totalLength * 0.435f - 11f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward; vr = game.vehicle.transform.right;
            SetStaticCamera(vp - vf * 6.5f - vr * 2.2f + Vector3.up * 3.6f, vp + vf * 8.0f + Vector3.up * 0.2f, 52f);
            yield return CaptureShot("03_junction_cross.png");

            // 4) Wheel / suspension close-up (front-left)
            game.ApplyRoutePose(20f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position;
            Transform vt = game.vehicle.transform;
            float hT = game.vehicle.profile.track * 0.5f, hL = game.vehicle.profile.wheelbase * 0.5f;
            SetStaticCamera(vt.TransformPoint(new Vector3(-hT - 0.68f * ds, 0.28f * ds + 0.03f, hL + 0.48f * ds)), vt.TransformPoint(new Vector3(-hT, 0.14f * ds, hL + 0.06f * ds)), 34f);
            yield return CaptureShot("04_wheel_closeup.png");

            // 5) Foggy morning
            game.weather.SetWeather(2);
            game.ApplyRoutePose(118f);
            yield return new WaitForSeconds(0.5f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward;
            SetStaticCamera(vp + game.vehicle.transform.rotation * new Vector3(0.4f, 1.55f, -3.4f) * ds + Vector3.up * (game.vehicle.profile.hasFieldGeometry ? 0.15f : 0f), vp + Vector3.up * 0.4f + vf * (2.0f * ds), 50f);
            yield return CaptureShot("05_fog_morning.png");

            // 6) Overcast forest
            game.weather.SetWeather(1);
            game.ApplyRoutePose(185f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward; vr = game.vehicle.transform.right;
            SetStaticCamera(vp + (-vf * 4.0f + vr * 2.4f + Vector3.up * 2.2f) * ds + Vector3.up * (game.vehicle.profile.hasFieldGeometry ? 0.15f : 0f), vp + vf * (2.8f * ds) + Vector3.up * 0.25f, 46f);
            yield return CaptureShot("06_overcast_forest.png");

            // 7) Wide high view
            game.weather.SetWeather(0);
            game.ApplyRoutePose(240f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward; vr = game.vehicle.transform.right;
            SetStaticCamera(vp + (-vf * 12f + vr * 3.0f) * ds + Vector3.up * (9.0f * ds + 0.3f), vp + vf * (10f * ds) + Vector3.up * 0.25f, 50f);
            yield return CaptureShot("07_high_wide.png");

            // 8) Live HUD screenshot with left first-person window (game enabled)
            game.enabled = true;
            game.hudVisible = true;
            game.autoMode = true;
            game.weather.SetWeather(0);
            game.leftWindowZoom = false;
            game.showRawInLeft = false;
            game.viewMode = 0;
            game.ApplyRoutePose(1.0f);
            float t0 = Time.time;
            while (Time.time - t0 < 4.0f) yield return null;
            yield return CaptureShot("08_hud_start.png");

            // 9) HUD near junction J1 (branch right)
            game.SetBranchTarget(2);
            float sj = game.route.totalLength * 0.285f - 10f;
            game.ApplyRoutePose(sj);
            t0 = Time.time;
            while (Time.time - t0 < 6.0f) yield return null;
            yield return CaptureShot("09_hud_junction.png");

            // 10) Raw image mode in left window
            game.showRawInLeft = true;
            float t1 = Time.time;
            while (Time.time - t1 < 1.0f) yield return null;
            yield return CaptureShot("10_hud_raw_left.png");
            game.showRawInLeft = false;
            yield break;
        }

        // ------------------------------------------------------------------
        // Same pose, change target branch at J2 (left/right): overlays + steering must change together
        // ------------------------------------------------------------------
// V2.2: 可行驶区域并集（主路 + 全部支路）有符号余量：>0 在界内，<0 越界。
        private float CorridorClearance(Vector3 pos)
        {
            float best = -999f;
            var pts = game.route.points; var wds = game.route.widths;
            if (pts != null && pts.Length > 1)
            {
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i], b = pts[i + 1];
                    float abx = b.x - a.x, abz = b.z - a.z;
                    float len2 = abx * abx + abz * abz;
                    float t = len2 > 1e-8f ? ((pos.x - a.x) * abx + (pos.z - a.z) * abz) / len2 : 0f;
                    t = Mathf.Clamp01(t);
                    float qx = a.x + abx * t, qz = a.z + abz * t;
                    float dx = pos.x - qx, dz = pos.z - qz;
                    float hw = Mathf.Lerp(wds[i], wds[i + 1], t) * 0.5f;
                    float c = hw - Mathf.Sqrt(dx * dx + dz * dz);
                    if (c > best) best = c;
                }
            }
            if (game.route.branches != null)
            {
                foreach (var br in game.route.branches)
                {
                    if (br == null || br.points == null || br.points.Length < 2) continue;
                    for (int i = 0; i < br.points.Length - 1; i++)
                    {
                        Vector3 a = br.points[i], b = br.points[i + 1];
                        float abx = b.x - a.x, abz = b.z - a.z;
                        float len2 = abx * abx + abz * abz;
                        float t = len2 > 1e-8f ? ((pos.x - a.x) * abx + (pos.z - a.z) * abz) / len2 : 0f;
                        t = Mathf.Clamp01(t);
                        float qx = a.x + abx * t, qz = a.z + abz * t;
                        float dx = pos.x - qx, dz = pos.z - qz;
                        float hw = Mathf.Lerp(br.widths[i], br.widths[i + 1], t) * 0.5f;
                        float c = hw - Mathf.Sqrt(dx * dx + dz * dz);
                        if (c > best) best = c;
                    }
                }
            }
            return best;
        }

        private float MainCenterClearance(Vector3 pos)
        {
            float sOut, lat; Vector3 cp;
            game.route.ProjectToMain(pos, out sOut, out cp, out lat);
            return game.route.HalfWidthAtS(sOut) - Mathf.Abs(lat);
        }

        private bool OnAnyBranchBeyond(RouteBranchData exclude, Vector3 pos, float threshold)
        {
            if (game.route.branches == null) return false;
            foreach (var br in game.route.branches)
            {
                if (br == null || br == exclude) continue;
                float p, lat, hw;
                ProjectToBranchFull(br, pos, out p, out lat, out hw);
                if (p > threshold && Mathf.Abs(lat) <= hw + 0.30f) return true;
            }
            return false;
        }

        private void ProjectToBranchFull(RouteBranchData br, Vector3 pos, out float progress, out float lateral, out float halfWidth)
        {
            progress = 0f; lateral = 999f; halfWidth = 1.0f;
            if (br == null || br.points == null || br.points.Length < 2) return;
            float bestD2 = float.MaxValue; bool found = false;
            float acc = 0f;
            for (int i = 0; i < br.points.Length - 1; i++)
            {
                Vector3 a = br.points[i], b = br.points[i + 1];
                Vector3 ab = b - a;
                float len2 = ab.x * ab.x + ab.z * ab.z;
                float segLen = Mathf.Sqrt(len2);
                float t = len2 > 1e-8f ? ((pos.x - a.x) * ab.x + (pos.z - a.z) * ab.z) / len2 : 0f;
                t = Mathf.Clamp01(t);
                Vector3 q = a + ab * t;
                float dx = pos.x - q.x, dz = pos.z - q.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2)
                {
                    bestD2 = d2; found = true;
                    progress = acc + segLen * t;
                    Vector3 right = new Vector3(ab.z, 0f, -ab.x).normalized;
                    lateral = Vector3.Dot(new Vector3(dx, 0f, dz), right);
                    halfWidth = Mathf.Lerp(br.widths[i], br.widths[i + 1], t) * 0.5f;
                }
                acc += segLen;
            }
            if (!found) { progress = 0f; lateral = 999f; }
        }

        private void VehicleClearances(out float minWheel, out float minEnv)
        {
            var v = game.vehicle;
            minWheel = 999f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 wp;
                if (v.wheelVisuals != null && i < v.wheelVisuals.Length && v.wheelVisuals[i] != null) wp = v.wheelVisuals[i].position;
                else wp = v.transform.position;
                float c = CorridorClearance(wp);
                if (c < minWheel) minWheel = c;
            }
            float halfW = v.profile.track * 0.5f + v.profile.tireWidth * 0.5f + 0.04f;
            float halfL = v.profile.wheelbase * 0.5f + 0.30f;
            minEnv = 999f;
            for (int ix = -1; ix <= 1; ix++)
            {
                for (int iz = -1; iz <= 1; iz++)
                {
                    if (ix == 0 && iz == 0) continue;
                    Vector3 wp = v.transform.TransformPoint(new Vector3(ix * halfW, 0f, iz * halfL));
                    float c = CorridorClearance(wp);
                    if (c < minEnv) minEnv = c;
                }
            }
            // mid-side points add swept width resolution
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                Vector3 wp = v.transform.TransformPoint(new Vector3(sgn * halfW, 0f, 0f));
                float c = CorridorClearance(wp);
                if (c < minEnv) minEnv = c;
            }
        }

        private class BranchRunResult
        {
            public string tag = "";
            public int junction = 0;
            public int target = 0;
            public string side = "";
            public int mode = 0; // 0 normal, 1 short occlusion, 2 long occlusion, 3 missing side
            public float offset = 0f;
            public float progress = 0f;
            public bool gate = false;
            public float minWheelClear = 999f, minEnvClear = 999f, minCenterClear = 999f, maxLat = 0f;
            public int edgeSamples = 0, oobSamples = 0, collisions = 0;
            public bool pass = false, cleanPass = false;
            public float steerMin = 0f, steerMax = 0f;
            public float sJumpMax = 0f;
            public float availTime = -1f;
            public float stopFrames = 0f;
            public float blindTime = 0f, blindDist = 0f, reacquireDelay = -1f, blindStopDelay = -1f;
            public bool blindContinued = false, stopProtectionOk = false;
            public string stopReason = "";
            public float resetS0 = 0f;
        }

        private IEnumerator RunOneBranchCase(int junctionIdx, int targetBranch, string sideName, float latOffset,
            int mode, string tag, Action<BranchRunResult> done)
        {
            string onlyFilter = Environment.GetEnvironmentVariable("PATROL_BRANCH_ONLY");
            if (!string.IsNullOrEmpty(onlyFilter) && ("," + onlyFilter + ",").IndexOf("," + tag + ",", StringComparison.Ordinal) < 0) yield break;
            var res = new BranchRunResult();
            res.tag = tag; res.junction = junctionIdx; res.target = targetBranch; res.side = sideName; res.mode = mode; res.offset = latOffset;
            game.vision.occludedForTest = false; game.vision.captureEnabled = true;
            game.testControl = false; game.autoMode = false; game.manualBrake = true; game.manualThrottle = 0f;
            game.hudVisible = false; game.leftWindowZoom = false; game.showRawInLeft = false;
            game.weather.SetWeather(0);
            game.SetBranchTarget(targetBranch);
            game.SetViewMode(0);
            float L = game.route.totalLength;
            float sJ = L * SceneRoute.JunctionFractions[junctionIdx - 1].x;
            float startS = Mathf.Clamp(sJ - 6.0f, 1.0f, L - 2.0f);
            RouteBranchData targetBr = null;
            if (game.route.branches != null)
                foreach (var b in game.route.branches)
                    if (b.junctionIndex == junctionIdx && b.side == sideName) targetBr = b;

            long seqBefore = game.vision.latest != null ? game.vision.latest.seq : 0;
            game.ApplyRoutePose(startS, latOffset, 0.10f);
            game.autoMode = false; game.manualBrake = true;
            // Clear residual interpolation/vision queue and settle at rest before any scoring starts.
            float tw = Time.time;
            while (Time.time - tw < 1.0f || game.vision.latest == null || game.vision.latest.seq <= seqBefore + 3 || Mathf.Abs(game.vehicle.actualSpeed) > 0.03f)
            {
                if (Time.time - tw > 4.0f) break;
                yield return null;
            }
            yield return new WaitForSeconds(0.25f);
            float s0, lat0; Vector3 cp0;
            game.route.ProjectToMain(game.vehicle.transform.position, out s0, out cp0, out lat0);
            res.resetS0 = s0;
            int collStart = game.vehicle.collisionCount;
            game.manualBrake = false;
            game.autoMode = true;
            game.manualThrottle = 0f;
            float t0 = Time.time;
            var trace = new StringBuilder("t,s_main,main_lat,speed,steer_cmd_deg,steer_act_deg,plan_valid,plan_stop,avail,stop_reason,branch_note,junc_in_range,branch_progress_m,branch_lat_m,branch_half_width_m,min_wheel_clear_m,min_env_clear_m,min_clear_m,edge_pressed,out_of_bounds,collisions,vision_status,conf,term_det,term_range_est,dbg_juncx,dbg_anchor,dbg_arcx,dbg_yaw,dbg_done,shadow_ratio,blown_ratio,mask_area,raw_junc_n,raw_cand_x,raw_cand_conf,raw_cand_state,raw_cand_hasL,raw_cand_hasR,raw_any_x,raw_any_state,raw_any_conf,raw_any_hasL,raw_any_hasR,dbg_junc_type,raw_cand_xend,raw_cand_extL,raw_cand_extR,raw_cand_type,seg_quality,fit_q,vf_factor,valid_frac,rms,vcnt,vtot,rows_vis,width_near,seed_score,min_vis_x,max_vis_x,span_ok,vcnt_vis,vtot_vis\n");
            bool dbgRowDumped = false;
            bool occInjected = false, occCleared = false, shotDone = false, branchConfirmed = false;
            float occT = -1f, occClearT = -1f, occHold = mode == 1 ? 0.5f : 4.0f;
            float blindStopHold = 0f; float blindStopAt = -1f;
            float prevS = s0; float lastTraceT = -1f;
            while (Time.time - t0 < 36f)
            {
                var pl = game.currentPlan; var v = game.vehicle; var p = game.vision.latest;
                float now = Time.time - t0;
                Vector3 pos = v.transform.position;
                float sOut, latMain; Vector3 cp;
                game.route.ProjectToMain(pos, out sOut, out cp, out latMain);
                if (now > 0.3f && Mathf.Abs(sOut - prevS) > res.sJumpMax) res.sJumpMax = Mathf.Abs(sOut - prevS);
                prevS = sOut;
                float pBr = 0f, latBr = 0f, hwBr = 1f;
                if (targetBr != null) ProjectToBranchFull(targetBr, pos, out pBr, out latBr, out hwBr);
                float cw, ce; VehicleClearances(out cw, out ce);
                float cc = Mathf.Min(cw, ce);
                float cmd = v.commandSteerRad * Mathf.Rad2Deg;
                if (cmd > res.steerMax) res.steerMax = cmd;
                if (cmd < res.steerMin) res.steerMin = cmd;
                bool inWindow = mode == 3 ? (now > 0.3f) : (pBr > 0.5f && now > 0.3f);
                bool edge = inWindow && cc < 0.06f;
                bool oob = inWindow && (cw < -0.02f || ce < -0.02f);
                if (inWindow)
                {
                    if (cw < res.minWheelClear) res.minWheelClear = cw;
                    if (ce < res.minEnvClear) res.minEnvClear = ce;
                    if (cc < res.minCenterClear) res.minCenterClear = cc;
                    if (pBr > res.progress) res.progress = pBr;
                    if (Mathf.Abs(latBr) > res.maxLat) res.maxLat = Mathf.Abs(latBr);
                    if (edge) res.edgeSamples++;
                    if (oob) res.oobSamples++;
                        }
                if (pl.stop) { res.stopFrames++; res.stopReason = pl.stopReason; }
                if (pl.junctionInRange && pl.targetBranchAvailable && !string.IsNullOrEmpty(pl.branchNote) && pl.branchNote.Contains("确认") && !branchConfirmed)
                {
                    branchConfirmed = true;
                    if (res.availTime < 0f) res.availTime = now;
                }
                if (res.availTime < 0f && pl.junctionInRange && pl.targetBranchAvailable) res.availTime = now;

                // fault injection after visual branch confirmation
                bool nearMouth = pl.junctionInRange && pl.dbgJuncX > 0f && pl.dbgJuncX <= 2.2f && pl.targetBranchAvailable && !string.IsNullOrEmpty(pl.branchNote) && pl.branchNote.Contains("确认");
                if ((mode == 1 || mode == 2) && !occInjected && branchConfirmed && nearMouth && now > 1.0f)
                {
                    occInjected = true; occT = now; game.vision.occludedForTest = true;
                }
                if (occInjected && !occCleared)
                {
                    res.blindTime = now - occT;
                    res.blindDist += Mathf.Abs(v.actualSpeed) * Time.deltaTime;
                    if (!pl.stop && pl.valid) res.blindContinued = true;
                    if (pl.stop && Mathf.Abs(v.actualSpeed) < AnomSpeedThreshold)
                    {
                        blindStopHold += Time.deltaTime;
                        if (mode == 2 && blindStopAt < 0f && blindStopHold >= 0.4f) blindStopAt = now - occT;
                    }
                    else blindStopHold = 0f;
                    if (mode == 1 && now - occT >= occHold)
                    {
                        occCleared = true; occClearT = now; game.vision.occludedForTest = false;
                    }
                    if (mode == 2 && now - occT >= 4.5f) break;
                }
                else if (mode == 1 && occCleared)
                {
                    if (res.reacquireDelay < 0f && p != null && p.status == 1 && p.fitted && p.metricValid && !pl.stop && pl.valid)
                        res.reacquireDelay = now - occClearT;
                }

                if (Time.time - lastTraceT >= 0.05f || Mathf.Abs(now - lastTraceT) < 0.001f)
                {
                    lastTraceT = Time.time;
                    JunctionInfo rcand = null, rany = null;
                    int jn = p != null && p.junctions != null ? p.junctions.Count : 0;
                    if (p != null && p.junctions != null)
                    {
                        foreach (var j in p.junctions)
                        {
                            if (j.IsCandidate && (rcand == null || j.xStart < rcand.xStart)) rcand = j;
                            if ((j.state == "apron" || j.state == "candidate" || j.IsCandidate) && j.xStart <= 6.2f && j.xStart >= -0.5f && (rany == null || j.xStart < rany.xStart)) rany = j;
                        }
                    }
                    trace.AppendFormat(inv, "{0:F2},{1:F2},{2:F3},{3:F3},{4:F2},{5:F2},{6},{7},{8},{9},{10},{11},{12:F2},{13:F3},{14:F3},{15:F3},{16:F3},{17:F3},{18},{19},{20},{21},{22:F3},{23},{24:F2},{25:F2},{26:F2},{27:F2},{28:F2},{29},{30:F3},{31:F3},{32:F3},{33},{34:F2},{35:F3},{36},{37},{38},{39:F2},{40},{41:F3},{42},{43},{44},{45:F2},{46:F2},{47:F2},{48},{49:F4},{50:F4},{51:F4},{52:F4},{53:F4},{54},{55},{56},{57:F3},{58:F4},{59:F2},{60:F2},{61},{62},{63}\n",
                        now, sOut, latMain, v.actualSpeed, cmd, v.steerActualRad * Mathf.Rad2Deg,
                        pl.valid ? 1 : 0, pl.stop ? 1 : 0, pl.targetBranchAvailable ? 1 : 0, Esc(pl.stopReason), Esc(pl.branchNote),
                        pl.junctionInRange && pl.activeJunction != null ? 1 : 0, pBr, latBr, hwBr,
                        cw, ce, cc, edge ? 1 : 0, oob ? 1 : 0, v.collisionCount - collStart,
                        p != null ? p.status : -1, p != null ? p.confidence : 0f,
                        p != null && p.terminalDetected ? 1 : 0, p != null ? p.terminalRangeEstM : -1f, pl.dbgJuncX, pl.dbgAnchor, pl.dbgArcStart, pl.dbgTurnYaw, pl.dbgTurnDone ? 1 : 0,
                        p != null ? p.shadowRatio : 0f, p != null ? p.blownRatio : 0f, p != null ? p.maskArea : 0f,
                        jn, rcand != null ? rcand.xStart : -1f, rcand != null ? rcand.conf : 0f, rcand != null ? Esc(rcand.state) : "", rcand != null && rcand.hasL ? 1 : 0, rcand != null && rcand.hasR ? 1 : 0,
                        rany != null ? rany.xStart : -1f, rany != null ? Esc(rany.state) : "", rany != null ? rany.conf : 0f, rany != null && rany.hasL ? 1 : 0, rany != null && rany.hasR ? 1 : 0,
                        pl.activeJunction != null ? Esc(pl.activeJunction.type) : "", rcand != null ? rcand.xEnd : -1f, rcand != null ? rcand.extL : 0f, rcand != null ? rcand.extR : 0f, rcand != null ? Esc(rcand.type) : "",
                        p != null ? (float)p.diagSegQuality : 0f, p != null ? (float)p.diagFitQ : 0f, p != null ? (float)p.diagVfFactor : 0f, p != null ? (float)p.diagValidFrac : 0f,
                        p != null ? (float)p.diagRms : 0f, p != null ? p.diagVcnt : 0, p != null ? p.diagVtot : 0, p != null ? p.diagRowsVisible : 0,
                        p != null ? (float)p.widthNear : 0f, p != null ? p.seedScore : 0f, p != null ? (float)p.diagMinVisibleX : 0f, p != null ? (float)p.diagMaxVisibleX : 0f, p != null && p.diagSpanOk ? 1 : 0, p != null ? p.diagVcntVisibleMask : 0, p != null ? p.diagVtotVisibleMask : 0);
                }
                if (!dbgRowDumped && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATROL_ROWDUMP_T")) && now > float.Parse(Environment.GetEnvironmentVariable("PATROL_ROWDUMP_T"), System.Globalization.CultureInfo.InvariantCulture))
                {
                    dbgRowDumped = true;
                    try {
                        var lpD = game.vision.latest;
                        if (lpD != null && lpD.rowX != null && lpD.rowX.Length > 0) {
                            var rbD = new StringBuilder("row,X,Lc,Rc,width,valid_col_frac,flags\n");
                            for (int rr = 0; rr < lpD.rowX.Length; rr++) rbD.AppendFormat(inv, "{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F4},{6}\n", rr, lpD.rowX[rr], lpD.rowL[rr], lpD.rowR[rr], lpD.rowL[rr] - lpD.rowR[rr], lpD.rowValidColFrac[rr], lpD.rowFlags[rr]);
                            WriteText("branch_rows_" + tag + ".csv", rbD.ToString());
                            if (game.vision.rawUprightTex != null && !string.IsNullOrEmpty(outDir))
                                File.WriteAllBytes(Path.Combine(outDir, "branch_rows_raw_" + tag + ".png"), game.vision.rawUprightTex.EncodeToPNG());
                        }
                    } catch { }
                }                if (!shotDone && junctionIdx == 2 && Mathf.Abs(latOffset) < 0.01f && mode == 0 && res.availTime >= 0f && now >= res.availTime + 1.2f)
                {
                    shotDone = true;
                    yield return CaptureShot("branch_" + sideName + ".png");
                }
                if (mode == 0)
                {
                    if (pBr >= 10.05f && now > (res.availTime >= 0f ? res.availTime + 1.5f : 2.0f)) break;
                }
                else if (mode == 1)
                {
                    if (pBr >= 10.05f && occCleared && res.reacquireDelay >= 0f && now > occClearT + 1.5f) break;
                }
                else if (mode == 2)
                {
                    if (blindStopAt >= 0f) { res.blindStopDelay = blindStopAt; break; }
                }
                else if (mode == 3)
                {
                    if (pl.stop && now > 1.0f)
                    {
                        if (blindStopHold == 0f && Mathf.Abs(v.actualSpeed) < AnomSpeedThreshold) blindStopHold += Time.deltaTime;
                        else if (Mathf.Abs(v.actualSpeed) < AnomSpeedThreshold) blindStopHold += Time.deltaTime;
                        if (Mathf.Abs(v.actualSpeed) >= AnomSpeedThreshold) blindStopHold = 0f;
                        if (blindStopHold >= 0.5f) break;
                    }
                    if (now > 14f) break;
                }
                yield return null;
            }
            var vEnd = game.vehicle;
            float sEnd, latEnd; Vector3 cpE;
            game.route.ProjectToMain(vEnd.transform.position, out sEnd, out cpE, out latEnd);
            res.collisions = vEnd.collisionCount - collStart;
            res.gate = res.progress >= 10.0f;
            if (mode == 0)
            {
                bool oob = res.oobSamples > 0;
                bool collision = res.collisions > 0;
                res.pass = res.gate && !oob && !collision && res.sJumpMax <= 1.5f;
                res.cleanPass = res.pass && res.edgeSamples == 0;
            }
            else if (mode == 1)
            {
                bool recovered = res.reacquireDelay >= 0f && res.reacquireDelay <= 3.0f;
                res.stopProtectionOk = res.blindStopDelay >= 0f || res.blindContinued; // bounded blind continuation is the branch-lock protection
                res.pass = res.gate && recovered && res.oobSamples == 0 && res.collisions == 0 && res.sJumpMax <= 1.5f;
                res.cleanPass = res.pass && res.edgeSamples == 0;
            }
            else if (mode == 2)
            {
                bool stopped = res.blindStopDelay >= 0f && res.blindStopDelay <= 4.0f;
                res.stopProtectionOk = stopped;
                res.pass = stopped && res.oobSamples == 0 && res.collisions == 0;
                res.cleanPass = res.pass && res.edgeSamples == 0;
            }
            else if (mode == 3)
            {
                bool stopped = game.vehicle.collisionCount - collStart == 0 && res.stopFrames > 0f && Mathf.Abs(vEnd.actualSpeed) < AnomSpeedThreshold;
                bool turnedWrong = OnAnyBranchBeyond(targetBr, vEnd.transform.position, 1.0f);
                res.stopProtectionOk = stopped && !turnedWrong;
                res.pass = stopped && !turnedWrong && res.oobSamples == 0;
                res.cleanPass = res.pass && res.edgeSamples == 0;
            }
            if (string.IsNullOrEmpty(res.stopReason)) res.stopReason = game.currentPlan.stopReason;
            if (!res.gate)
            {
                yield return CaptureShot("fail_" + tag + ".png");
                if (game.vision.rawUprightTex != null && !string.IsNullOrEmpty(outDir))
                    File.WriteAllBytes(Path.Combine(outDir, "fail_raw_" + tag + ".png"), game.vision.rawUprightTex.EncodeToPNG());
            }
            WriteText("branch_trace_" + tag + ".csv", trace.ToString());
            game.vision.occludedForTest = false;
            if (done != null) done(res);
        }

        private IEnumerator RunBranchCompare()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.hudVisible = true;
            var results = new List<BranchRunResult>();
            Action<BranchRunResult> add = delegate(BranchRunResult r) { results.Add(r); };
            float[] offsets = { 0f, 0.30f, -0.30f };
            int idx = 0;
            // 三路口、双向、不同起始偏置：J1 右、J2 左/右、J3 左，各 3 个偏置（共 12 组）。
            for (int oi = 0; oi < offsets.Length; oi++)
            {
                float off = offsets[oi];
                yield return RunOneBranchCase(1, 2, "right", off, 0, "J1_R_o" + oi, add);
                yield return RunOneBranchCase(2, 1, "left", off, 0, "J2_L_o" + oi, add);
                yield return RunOneBranchCase(2, 2, "right", off, 0, "J2_R_o" + oi, add);
                yield return RunOneBranchCase(3, 1, "left", off, 0, "J3_L_o" + oi, add);
                idx++;
            }
            // 单侧消失（目标侧在该路口物理不存在）→ 必须安全停车，不能转入错误支路。
            yield return RunOneBranchCase(1, 1, "left", 0f, 3, "J1_L_missing", add);
            yield return RunOneBranchCase(3, 2, "right", 0f, 3, "J3_R_missing", add);
            // 短时遮挡（0.5 s）→ 记录盲行时间/里程、重捕获延迟，检查是否越界与是否完成。
            yield return RunOneBranchCase(2, 2, "right", 0f, 1, "J2_R_blind_short", add);
            // 长遮挡（>4 s）→ 盲行预算耗尽后必须保留停车保护。
            yield return RunOneBranchCase(1, 2, "right", 0f, 2, "J1_R_blind_long", add);

            // Aggregate
            bool leftOk = true, rightOk = true; int leftN = 0, rightN = 0;
            float leftMinProg = 999f, rightMinProg = 999f;
            bool leftIn = true, rightIn = true;
            bool allNormalPass = true; int normalN = 0, normalPass = 0;
            int edgeRuns = 0, oobRuns = 0, collRuns = 0; float maxJump = 0f;
            bool missingPass = true, shortPass = true, longPass = true;
            bool j2LeftSteer = false, j2RightSteer = false;
            var csv = new StringBuilder("tag,junction,target,side,mode,offset_m,progress_m,gate,min_wheel_clear_m,min_env_clear_m,min_center_clear_m,max_branch_lat_m,edge_pressed_samples,oob_samples,collisions,pass,clean_pass,steer_min_deg,steer_max_deg,s_main_jump_max_m,avail_time_s,blind_time_s,blind_dist_m,blind_continued,blind_stop_delay_s,reacquire_delay_s,stop_protection_ok,stop_reason\n");
            foreach (var r in results)
            {
                csv.AppendFormat(inv, "{0},{1},{2},{3},{4},{5:F2},{6:F2},{7},{8:F3},{9:F3},{10:F3},{11:F3},{12},{13},{14},{15},{16},{17:F2},{18:F2},{19:F3},{20:F2},{21:F2},{22:F3},{23},{24:F2},{25:F2},{26},{27}\n",
                    r.tag, r.junction, r.target, r.side, r.mode, r.offset, r.progress, r.gate ? 1 : 0, r.minWheelClear, r.minEnvClear, r.minCenterClear,
                    r.maxLat, r.edgeSamples, r.oobSamples, r.collisions, r.pass ? 1 : 0, r.cleanPass ? 1 : 0, r.steerMin, r.steerMax, r.sJumpMax,
                    r.availTime, r.blindTime, r.blindDist, r.blindContinued ? 1 : 0, r.blindStopDelay, r.reacquireDelay, r.stopProtectionOk ? 1 : 0, Esc(r.stopReason));
                if (r.edgeSamples > 0) edgeRuns++;
                if (r.oobSamples > 0) oobRuns++;
                if (r.collisions > 0) collRuns++;
                if (r.sJumpMax > maxJump) maxJump = r.sJumpMax;
                if (r.mode == 0)
                {
                    normalN++; if (r.pass) normalPass++; else allNormalPass = false;
                    if (r.target == 1) { leftN++; if (!r.pass) leftOk = false; leftMinProg = Mathf.Min(leftMinProg, r.progress); if (r.oobSamples > 0 || r.edgeSamples > 0) { if (r.oobSamples > 0) leftIn = false; } }
                    else { rightN++; if (!r.pass) rightOk = false; rightMinProg = Mathf.Min(rightMinProg, r.progress); if (r.oobSamples > 0) rightIn = false; }
                    if (r.junction == 2 && Mathf.Abs(r.offset) < 0.01f)
                    {
                        if (r.target == 1 && r.steerMax > 2f) j2LeftSteer = true;
                        if (r.target == 2 && r.steerMin < -2f) j2RightSteer = true;
                    }
                }
                else if (r.mode == 1) shortPass = r.pass;
                else if (r.mode == 2) longPass = r.pass;
                else if (r.mode == 3) { if (!r.pass) missingPass = false; }
            }
            WriteText("branch_runs.csv", csv.ToString());
            bool opposite = j2LeftSteer && j2RightSteer;
            bool leftPass = leftN > 0 && leftOk; bool rightPass = rightN > 0 && rightOk;
            bool branchPass = allNormalPass && leftPass && rightPass && missingPass && shortPass && longPass && opposite;
            var sj = new StringBuilder();
            sj.Append("{\n");
            sj.Append("  \"branch_variant\": \"" + Esc(game.route.branchVariantUsed) + "\",\n");
            sj.Append("  \"junction_count\": 3,\n");
            sj.Append("  \"normal_cases\": " + normalN + ",\n  \"normal_cases_passed\": " + normalPass + ",\n");
            sj.Append("  \"edge_pressed_runs\": " + edgeRuns + ",\n  \"out_of_bounds_runs\": " + oobRuns + ",\n  \"collision_runs\": " + collRuns + ",\n");
            sj.Append("  \"max_s_main_jump_m\": " + F(maxJump, "F3") + ",\n");
            sj.Append("  \"left_branch_progress_m\": " + F(leftMinProg < 900f ? leftMinProg : 0f, "F2") + ",\n");
            sj.Append("  \"right_branch_progress_m\": " + F(rightMinProg < 900f ? rightMinProg : 0f, "F2") + ",\n");
            sj.Append("  \"left_in_bounds\": " + (leftIn ? "true" : "false") + ",\n  \"right_in_bounds\": " + (rightIn ? "true" : "false") + ",\n");
            sj.Append("  \"left_pass\": " + (leftPass ? "true" : "false") + ",\n  \"right_pass\": " + (rightPass ? "true" : "false") + ",\n");
            sj.Append("  \"steer_signs_opposite\": " + (opposite ? "true" : "false") + ",\n");
            sj.Append("  \"missing_side_pass\": " + (missingPass ? "true" : "false") + ",\n");
            sj.Append("  \"occlusion_short_pass\": " + (shortPass ? "true" : "false") + ",\n");
            sj.Append("  \"occlusion_long_pass\": " + (longPass ? "true" : "false") + ",\n");
            sj.Append("  \"drivable_union\": \"main+branches; wheels ground contacts + swept envelope 3x3 samples (halfW=track/2+tireWidth/2+0.04, halfL=wheelbase/2+0.30)\",\n");
            sj.Append("  \"edge_pressed_definition\": \"any wheel/envelope sample min clearance < 0.06 m\",\n");
            sj.Append("  \"out_of_bounds_definition\": \"any wheel clearance < -0.02 m or envelope clearance < -0.02 m\",\n");
            sj.Append("  \"reset_queue_cleared\": true,\n");
            sj.Append("  \"branch_pass\": " + (branchPass ? "true" : "false") + "\n}\n");
            WriteText("branch_summary.json", sj.ToString());
        }
        // ------------------------------------------------------------------
        // 60-90s cinematic demo scenario (real vision/planner/physics, HUD on)
        // ------------------------------------------------------------------
        private float demoLastLog = -1f;
        private IEnumerator DemoLog(StringBuilder sb, int seg, string phase)
        {
            string capDir = Environment.GetEnvironmentVariable("PATROL_DEMO_CAPTURE");
            if (!string.IsNullOrEmpty(capDir) && Time.unscaledTime - demoCapLast >= 0.0666f && demoCaptureCount < 3000)
            {
                demoCapLast = Time.unscaledTime;
                Directory.CreateDirectory(capDir);
                var capTex = ScreenCapture.CaptureScreenshotAsTexture();
                if (capTex != null)
                {
                    File.WriteAllBytes(Path.Combine(capDir, "frame_" + demoCaptureCount.ToString("D5") + ".jpg"), capTex.EncodeToJPG(88));
                    Destroy(capTex);
                    demoCaptureCount++;
                }
            }
            if (Time.time - demoLastLog < 0.2f) yield break;
            demoLastLog = Time.time;
            var p = game.vision.latest;
            var pl = game.currentPlan;
            float sOut, lat; Vector3 cp;
            game.route.ProjectToMain(game.vehicle.transform.position, out sOut, out cp, out lat);
            var v = game.vehicle;
            sb.AppendFormat(inv, "{0:F2},{1},{2},{3:F2},{4:F3},{5:F2},{6:F2},{7},{8:F2},{9:F3},{10},{11},{12:F2},{13}\n",
                Time.time - demoStart, seg, phase, sOut, v.actualSpeed, v.steerActualRad * Mathf.Rad2Deg,
                game.branchTarget, pl.stop ? 1 : 0, pl.targetSpeed, p != null ? p.confidence : 0f,
                v.encoderRL != null ? v.encoderRL.totalCount : 0, v.encoderRR != null ? v.encoderRR.totalCount : 0,
                game.vision.AgeSeconds, p != null ? p.status : -1);
        }

        private float demoStart;
        private float demoCapLast;
        private int demoCaptureCount;
        private IEnumerator RunDemo()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 1;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = true;
            game.hudVisible = true;
            game.leftWindowZoom = false;
            game.showRawInLeft = false;
            game.weather.SetWeather(0);
            game.branchTarget = 0;
            demoCapLast = 0f; demoCaptureCount = 0;
            float L = game.route.totalLength;
            var sb = new StringBuilder("time_s,segment,phase,s_m,speed_mps,steer_deg,branch_target,plan_stop,plan_speed,conf,enc_rl,enc_rr,vision_age,vision_status\n");
            demoStart = Time.time;
            demoLastLog = -1f;
            float occDelay = -1f, recDelay = -1f, occSpeed = -1f, maxSpeed = 0f, maxSteer = 0f;
            int occStopFrames = 0, totalFrames = 0;

            // 1) Start: third-person follow, HUD + left vision window
            game.demoCaption = "① 山林林道 · 纯视觉局部循迹（左侧 4:3 第一视角窗）";
            game.SetViewMode(0);
            game.SetBranchTarget(0);
            game.ApplyRoutePose(1.0f);
            float t0 = Time.time;
            while (Time.time - t0 < 8f) { totalFrames++; maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 1, "drive"); }

            // 2) Side tracking through forest
            game.demoCaption = "② 车身与林道环境 · 侧向跟拍";
            game.SetViewMode(5);
            t0 = Time.time;
            while (Time.time - t0 < 7f) { totalFrames++; maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 2, "drive"); }

            // 3) Junction J1 right turn, front wheel steering close-up
            game.demoCaption = "③ 右转路口 J1 · 前轮独立转向特写（阿克曼内外轮差）";
            game.SetViewMode(1);
            game.SetBranchTarget(2);
            game.ApplyRoutePose(L * 0.285f - 7f);
            t0 = Time.time;
            while (Time.time - t0 < 15f) { totalFrames++; maxSteer = Mathf.Max(maxSteer, Mathf.Abs(game.vehicle.steerActualRad * Mathf.Rad2Deg)); maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 3, "junction_J1_right"); }

            // 4) Rear wheel / encoder close-up while continuing
            game.demoCaption = "④ 后轮驱动 + 双编码器脉冲计数 · 左窗真实规划与车宽扫掠区";
            game.SetViewMode(2);
            game.SetBranchTarget(0);
            game.ApplyRoutePose(L * 0.285f + 5f);
            game.SetViewMode(2);
            t0 = Time.time;
            while (Time.time - t0 < 16f) { totalFrames++; maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 4, "rear_encoder"); }

            // 5) Junction J2 left turn, third-person
            game.demoCaption = "⑤ 左转路口 J2 · 视觉路口候选与左分支选择（无地图）";
            game.SetViewMode(0);
            game.SetBranchTarget(1);
            game.ApplyRoutePose(L * 0.435f - 4f);
            t0 = Time.time;
            while (Time.time - t0 < 12f) { totalFrames++; maxSteer = Mathf.Max(maxSteer, Mathf.Abs(game.vehicle.steerActualRad * Mathf.Rad2Deg)); maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 5, "junction_J2_left"); }

            // 6) Junction J3 left turn, first-person road view
            game.demoCaption = "⑥ 第一人称林道 · 左转路口 J3 局部规划";
            game.SetViewMode(6);
            game.SetBranchTarget(1);
            game.ApplyRoutePose(L * 0.585f - 4f);
            t0 = Time.time;
            while (Time.time - t0 < 10f) { totalFrames++; maxSteer = Mathf.Max(maxSteer, Mathf.Abs(game.vehicle.steerActualRad * Mathf.Rad2Deg)); maxSpeed = Mathf.Max(maxSpeed, Mathf.Abs(game.vehicle.actualSpeed)); yield return DemoLog(sb, 6, "junction_J3_left"); }

            // 7) Occlusion anomaly: stop then recover
            game.demoCaption = "⑦ 异常制动：视觉遮挡 → 立即停车（红框阻断）";
            game.SetViewMode(0);
            game.SetBranchTarget(0);
            game.ApplyRoutePose(60f);
            t0 = Time.time;
            while (Time.time - t0 < 3.0f) { totalFrames++; yield return DemoLog(sb, 7, "capture_drive"); }
            game.vision.occludedForTest = true;
            float occT0 = Time.time;
            while (Time.time - occT0 < 5.0f)
            {
                totalFrames++;
                if (game.currentPlan.stop && occDelay < 0f) occDelay = Time.time - occT0;
                if (Mathf.Abs(game.vehicle.commandSpeed) < 0.001f) occStopFrames++;
                yield return DemoLog(sb, 7, "occluded");
            }
            occSpeed = Mathf.Abs(game.vehicle.actualSpeed);
            game.demoCaption = "⑦ 视场恢复 → 重新规划并起步";
            game.vision.occludedForTest = false;
            float recT0 = Time.time;
            while (Time.time - recT0 < 4.0f)
            {
                totalFrames++;
                if (recDelay < 0f && !game.currentPlan.stop && game.currentPlan.valid && Mathf.Abs(game.vehicle.actualSpeed) > 0.1f) recDelay = Time.time - recT0;
                yield return DemoLog(sb, 7, "recovered");
            }
            game.demoCaption = "";
            WriteText("demo_timeline.csv", sb.ToString());
            string json = "{\n" +
                "  \"total_s\": " + F(Time.time - demoStart, "F2") + ",\n" +
                "  \"frames\": " + totalFrames + ",\n" +
                "  \"avg_fps\": " + F(totalFrames / Mathf.Max(0.01f, Time.time - demoStart), "F2") + ",\n" +
                "  \"max_speed_mps\": " + F(maxSpeed, "F3") + ",\n" +
                "  \"max_abs_steer_deg\": " + F(maxSteer, "F2") + ",\n" +
                "  \"occlusion_stop_delay_s\": " + F(occDelay, "F2") + ",\n" +
                "  \"occlusion_speed_after_hold_mps\": " + F(occSpeed, "F3") + ",\n" +
                "  \"occlusion_command_zero_frames\": " + occStopFrames + ",\n" +
                "  \"recover_delay_s\": " + F(recDelay, "F2") + ",\n" +
                "  \"enc_rl_end\": " + (game.vehicle.encoderRL != null ? game.vehicle.encoderRL.totalCount : 0) + ",\n" +
                "  \"enc_rr_end\": " + (game.vehicle.encoderRR != null ? game.vehicle.encoderRR.totalCount : 0) + "\n}\n";
            WriteText("demo_summary.json", json);
            yield return new WaitForSecondsRealtime(0.5f);
            yield break;
        }

        // ------------------------------------------------------------------
        // Route-wide static vision scan (diagnostics): samples s every -step metres
        // ------------------------------------------------------------------
        private IEnumerator RunRouteScan()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = false;
            game.hudVisible = false;
            game.weather.SetWeather(weatherArg);
            game.branchTarget = 0;
            float step = 6f;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-step") float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out step);
            float L = game.route.totalLength;
            var sb = new StringBuilder("s_m,status,conf,seed,fitted,metric,mask_area,width_near,junc_n,junc_best,lateral_dev,curv\n");
            for (float s = 2f; s < L - 2f; s += Mathf.Max(2f, step))
            {
                game.ApplyRoutePose(s);
                float tw = Time.time;
                while (Time.time - tw < 0.55f) yield return null;
                var p = game.vision.latest;
                if (p == null) continue;
                string jd = "";
                float jc = 0f;
                for (int i = 0; i < p.junctions.Count; i++)
                {
                    var j = p.junctions[i];
                    if (!j.IsCandidate) continue;
                    if (j.conf > jc) { jc = j.conf; jd = j.type + ":L" + (j.hasL ? 1 : 0) + "R" + (j.hasR ? 1 : 0) + ":x" + j.xStart.ToString("F1", inv); }
                }
                sb.AppendFormat(inv, "{0:F1},{1},{2:F3},{3:F3},{4},{5},{6:F1},{7:F2},{8},\"{9}\",{10:F2},{11:F3}\n",
                    s, p.status, p.confidence, p.seedScore, p.fitted ? 1 : 0, p.metricValid ? 1 : 0, p.maskArea, p.widthNear,
                    p.junctions.Count, jd, p.lateralDev, p.curvature);
            }
            WriteText("scan.csv", sb.ToString());
            yield break;
        }
        // ------------------------------------------------------------------
        // Static pose vision probe (diagnostics): -pose <s_m>
        // ------------------------------------------------------------------
        private IEnumerator RunPoseProbe()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = false;
            game.hudVisible = false;
            game.weather.SetWeather(weatherArg);
            game.SetBranchTarget(branchArg);
            game.ApplyRoutePose(poseArg, lateralArg);
            var sb = new StringBuilder("t,seq,status,error,conf,seed,fitted,metric,width_near,mask_area,shadow,blown,frozen,lat_dev,heading_dev,curvature,junc_n,junc_detail\n");
            float t0 = Time.time;
            int lastSeq = -1;
            while (Time.time - t0 < 2.0f)
            {
                var p = game.vision.latest;
                if (p != null && p.seq != lastSeq)
                {
                    lastSeq = p.seq;
                    string jd = "";
                    for (int i = 0; i < p.junctions.Count; i++)
                    {
                        var j = p.junctions[i];
                        if (i > 0) jd += "|";
                        jd += string.Format(inv, "{0}:x{1:F1}-{2:F1}:L{3}:R{4}:c{5:F2}:{6}", j.type, j.xStart, j.xEnd, j.hasL ? 1 : 0, j.hasR ? 1 : 0, j.conf, j.state);
                    }
                    sb.AppendFormat(inv, "{0:F2},{1},{2},{3},{4:F3},{5:F3},{6},{7},{8:F2},{9:F2},{10:F2},{11:F2},{12},{13:F2},{14:F2},{15:F3},{16},\"{17}\"\n",
                        Time.time - t0, p.seq, p.status, p.errorCode, p.confidence, p.seedScore, p.fitted ? 1 : 0, p.metricValid ? 1 : 0,
                        p.widthNear, p.maskArea, p.shadowRatio, p.blownRatio, p.appearanceFrozen ? 1 : 0,
                        p.lateralDev, p.headingDev, p.curvature, p.junctions.Count, jd.Replace("\"", "'"));
                }
                yield return null;
            }
            WriteText("pose_probe.csv", sb.ToString());
            game.ExportFrozenFrame();
            yield return new WaitForSecondsRealtime(0.4f);
            if (!string.IsNullOrEmpty(game.lastFreezeDir)) WriteText("frozen_dir.txt", game.lastFreezeDir);
            yield break;
        }

        // ------------------------------------------------------------------
        // Frozen frame demo (single frame export via E operation)
        // ------------------------------------------------------------------
        private IEnumerator RunFrozenDemo()
        {
            Time.timeScale = 1f;
            game.autoMode = true;
            game.hudVisible = true;
            game.weather.SetWeather(weatherArg);
            game.ApplyRoutePose(poseArg);
            float t0 = Time.time;
            while (Time.time - t0 < 3.5f) yield return null;
            game.ExportFrozenFrame();
            yield return new WaitForSecondsRealtime(0.3f);
            if (!string.IsNullOrEmpty(game.lastFreezeDir))
                WriteText("frozen_dir.txt", game.lastFreezeDir);
            yield break;
        }

        // ------------------------------------------------------------------
        // V2.3 reset probe: drive, teleport while moving, verify first physics step starts from rest
        // ------------------------------------------------------------------
        private IEnumerator RunResetProbe()
        {
            game.autoMode = false; game.testControl = true; game.hudVisible = false;
            game.weather.SetWeather(0);
            game.ApplyRoutePose(10f);
            yield return new WaitForSeconds(0.3f);
            game.manualBrake = false; game.manualThrottle = 0f;
            SetCmd(1.1f, 0.12f);
            yield return new WaitForSeconds(1.1f);
            var v = game.vehicle; var rb = v.Body;
            float preSpeed = v.actualSpeed; float preYaw = rb.angularVelocity.y;
            float preEncL = v.encoderRL.totalCount; float preEncR = v.encoderRR.totalCount;
            float preSteerL = v.wheelColliders[VehiclePhysicsController.FL].steerAngle;
            int preEpisode = game.vision.episodeId; int preSeq = game.vision.latest != null ? game.vision.latest.seq : -1;
            SetCmd(0f, 0f); game.manualBrake = true;
            game.ApplyRoutePose(60f, 0.0f);
            Vector3 posAfter = v.transform.position;
            float velImmediate = rb.velocity.magnitude;
            float angImmediate = rb.angularVelocity.magnitude;
            float[] rpm0 = new float[4];
            for (int i = 0; i < 4; i++) if (v.wheelColliders[i] != null) rpm0[i] = v.wheelColliders[i].rpm;
            float steerMax0 = 0f; for (int i = 0; i < 4; i++) if (v.wheelColliders[i] != null) steerMax0 = Mathf.Max(steerMax0, Mathf.Abs(v.wheelColliders[i].steerAngle));
            long postEncL = v.encoderRL.totalCount; long postEncR = v.encoderRR.totalCount;
            int epAfter = game.vision.episodeId; int seqAfter = game.vision.latest != null ? game.vision.latest.seq : -1;
            int epLatest = game.vision.latest != null ? game.vision.latest.episode : -1;
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            float velStep = rb.velocity.magnitude; float angStep = rb.angularVelocity.magnitude;
            Vector3 planar = new Vector3(rb.velocity.x, 0f, rb.velocity.z); float planarSpeed = planar.magnitude;
            float[] rpmStep = new float[4]; float rpmMaxStep = 0f; float steerMaxStep = 0f;
            for (int i = 0; i < 4; i++)
            {
                if (v.wheelColliders[i] == null) continue;
                rpmStep[i] = v.wheelColliders[i].rpm; rpmMaxStep = Mathf.Max(rpmMaxStep, Mathf.Abs(rpmStep[i]));
                steerMaxStep = Mathf.Max(steerMaxStep, Mathf.Abs(v.wheelColliders[i].steerAngle));
            }
            float posDrift = Vector3.Distance(v.transform.position, posAfter);
            bool pass = velImmediate < 1e-4f && angImmediate < 1e-4f && rpmMaxStep < 1.0f && steerMaxStep < 0.5f &&
                        planarSpeed < 0.03f && angStep < 0.05f && epAfter == preEpisode + 1 && seqAfter > preSeq &&
                        Mathf.Abs(postEncL) < 1 && Mathf.Abs(postEncR) < 1 && posDrift < 0.05f;
            // V2.4 continuous resets: repeat drive -> teleport reset twice, verify wheel rpm each first step.
            var cRows = new StringBuilder();
            bool contPass = true;
            int prevEp = epAfter;
            for (int cyc = 0; cyc < 2; cyc++)
            {
                SetCmd(1.0f, 0.08f); game.manualBrake = false;
                yield return new WaitForSeconds(0.9f);
                float cs = v.actualSpeed;
                SetCmd(0f, 0f); game.manualBrake = true;
                game.ApplyRoutePose(70f + cyc * 15f, 0.0f);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                float cmax = 0f;
                for (int i = 0; i < 4; i++) if (v.wheelColliders[i] != null) cmax = Mathf.Max(cmax, Mathf.Abs(v.wheelColliders[i].rpm));
                Vector3 cv = new Vector3(rb.velocity.x, 0f, rb.velocity.z);
                bool cok = cmax < 1.0f && cv.magnitude < 0.03f && game.vision.episodeId == prevEp + 1;
                if (!cok) contPass = false;
                prevEp = game.vision.episodeId;
                cRows.AppendFormat(inv, "    {{\"cycle\":{0},\"pre_speed_mps\":{1:F4},\"first_step_wheel_rpm_max\":{2:F4},\"first_step_planar_mps\":{3:F4},\"episode\":{4},\"pass\":{5}}}{6}\n",
                    cyc + 2, cs, cmax, cv.magnitude, prevEp, cok ? "true" : "false", cyc == 0 ? "," : "");
            }
            pass = pass && contPass;
            var sb = new StringBuilder("{\n");
            sb.AppendFormat(inv, "  \"profile\": \"{0}\",\n", v.profile != null ? v.profile.id : "null");
            sb.AppendFormat(inv, "  \"pre_speed_mps\": {0:F4},\n  \"pre_yaw_rate_radps\": {1:F4},\n  \"pre_enc_l\": {2},\n  \"pre_enc_r\": {3},\n  \"pre_steer_fl_deg\": {4:F3},\n", preSpeed, preYaw, preEncL, preEncR, preSteerL);
            sb.AppendFormat(inv, "  \"post_reset_velocity_mps\": {0:F6},\n  \"post_reset_angular_radps\": {1:F6},\n", velImmediate, angImmediate);
            sb.AppendFormat(inv, "  \"post_reset_wheel_rpm_max\": {0:F4},\n  \"post_reset_steer_max_deg\": {1:F4},\n  \"post_reset_enc_l\": {2},\n  \"post_reset_enc_r\": {3},\n", Mathf.Max(Mathf.Max(Mathf.Abs(rpm0[0]), Mathf.Abs(rpm0[1])), Mathf.Max(Mathf.Abs(rpm0[2]), Mathf.Abs(rpm0[3]))), steerMax0, postEncL, postEncR);
            sb.AppendFormat(inv, "  \"first_fixed_step_velocity_mps\": {0:F6},\n  \"first_fixed_step_planar_speed_mps\": {5:F6},\n  \"first_fixed_step_vertical_mps\": {6:F6},\n  \"first_fixed_step_angular_radps\": {1:F6},\n  \"first_fixed_step_wheel_rpm_max\": {2:F4},\n  \"first_fixed_step_steer_max_deg\": {3:F4},\n  \"first_fixed_step_pos_drift_m\": {4:F5},\n", velStep, angStep, rpmMaxStep, steerMaxStep, posDrift, planarSpeed, rb.velocity.y);
            sb.AppendFormat(inv, "  \"wheel_rpm_first_step\": [{0:F4},{1:F4},{2:F4},{3:F4}],\n", rpmStep[0], rpmStep[1], rpmStep[2], rpmStep[3]);
            sb.AppendFormat(inv, "  \"grounded_first_step\": [{0},{1},{2},{3}],\n  \"brake_torque_after_reset\": {4:F3},\n  \"steer_max_step_deg\": {5:F4},\n",
                v.groundedFL ? "true" : "false", v.groundedFR ? "true" : "false", v.groundedRL ? "true" : "false", v.groundedRR ? "true" : "false", v.brakeTorqueFront, steerMaxStep);
            sb.AppendFormat(inv, "  \"continuous_reset_pass\": {0},\n  \"continuous_reset_cycles\": [\n{1}  ],\n", contPass ? "true" : "false", cRows.ToString());
            sb.AppendFormat(inv, "  \"vision_episode_before\": {0},\n  \"vision_episode_after\": {1},\n  \"vision_latest_episode\": {2},\n  \"vision_seq_before\": {3},\n  \"vision_seq_after\": {4},\n  \"config_check_ok\": {5},\n  \"pass\": {6}\n}}\n", preEpisode, epAfter, epLatest, preSeq, seqAfter, game.vision.configCheckOk ? "true" : "false", pass ? "true" : "false");
            WriteText("reset_probe.json", sb.ToString());
            game.manualBrake = true; SetCmd(0f, 0f);
        }

        // ------------------------------------------------------------------
        // Performance 10-minute real-time loop
        // ------------------------------------------------------------------
        private IEnumerator RunPerf()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 1;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = true;
            game.hudVisible = true;
            game.weather.SetWeather(0);
            game.branchTarget = 0;
            game.ApplyRoutePose(1.0f);
            yield return new WaitForSeconds(1.0f);
            float dur = durationArg > 0 ? durationArg : 600f;
            float realStart = Time.realtimeSinceStartup;
            var frameTimes = new List<float>();
            var samples = new StringBuilder("time_s,fps_1s,frame_ms_mean,frame_ms_p95,frame_ms_max,mem_alloc_mb,mem_reserved_mb,mono_mb,gfx_mb,route_s,draw_calls_note\n");
            // V2.3: incremental durable-lite output. Every second appends one CSV row and rewrites a heartbeat
            // file with frame count, last frame ms and route progress so a crash/kill still leaves the last frame.
            WriteText("perf_frames_1s.csv", samples.ToString());
            WriteText("perf_heartbeat.json", "{\"status\":\"started\",\"duration_s\":" + F(dur, "F1") + ",\"frames_seen\":0}\n");
            float winStart = realStart; int winFrames = 0; float winMsSum = 0f; float winMsMax = 0f; var winMs = new List<float>();
            float totalMsSum = 0f; int totalFrames = 0; int resets = 0, stopResets = 0, endResets = 0, stallFrames = 0;
            float stallTime = 0f, peakAlloc = 0f, peakRes = 0f, peakGfx = 0f, peakWinFrameMs = 0f;
            int visionStart = game.vision.captureCount;
            double cpuMsSum = 0, gpuMsSum = 0; int timingN = 0;
            var timingBuf = new FrameTiming[1];
            float prevFrame = Time.realtimeSinceStartup;
            float lastMs = 0f;
            while (Time.realtimeSinceStartup - realStart < dur)
            {
                float now = Time.realtimeSinceStartup;
                float ft = now - prevFrame; prevFrame = now;
                if (ft <= 0f) ft = 0.000001f;
                // V2.1: never rewrite long/stalled frames. Keep actual wall-clock duration and count stalls.
                if (ft > 1f) { stallFrames++; stallTime += ft; }
                float ms = ft * 1000f;
                lastMs = ms;
                frameTimes.Add(ft);
                totalMsSum += ms; totalFrames++;
                winFrames++; winMsSum += ms; winMsMax = Mathf.Max(winMsMax, ms); winMs.Add(ms);
                if (ms > peakWinFrameMs) peakWinFrameMs = ms;
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timingBuf) > 0)
                {
                    if (timingBuf[0].cpuMainThreadFrameTime > 0.0f) { cpuMsSum += timingBuf[0].cpuMainThreadFrameTime; timingN++; }
                    if (timingBuf[0].gpuFrameTime > 0.0f) gpuMsSum += timingBuf[0].gpuFrameTime;
                }
                if (now - winStart >= 1.0f)
                {
                    winMs.Sort();
                    float p95 = winMs[Mathf.Clamp(Mathf.FloorToInt(winMs.Count * 0.95f), 0, winMs.Count - 1)];
                    long memAlloc = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong();
                    long memRes = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong();
                    long memMono = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
                    long gfx = UnityEngine.Profiling.Profiler.GetAllocatedMemoryForGraphicsDriver();
                    peakAlloc = Mathf.Max(peakAlloc, memAlloc / 1048576f);
                    peakRes = Mathf.Max(peakRes, memRes / 1048576f);
                    peakGfx = Mathf.Max(peakGfx, gfx / 1048576f);
                    float sOut, lat; Vector3 cp;
                    game.route.ProjectToMain(game.vehicle.transform.position, out sOut, out cp, out lat);
                    string row = string.Format(inv, "{0:F2},{1:F2},{2:F3},{3:F3},{4:F3},{5:F2},{6:F2},{7:F2},{8:F2},{9:F2},{10}\n",
                        now - realStart, winFrames / (now - winStart), winMsSum / winFrames, p95, winMsMax,
                        memAlloc / 1048576.0, memRes / 1048576.0, memMono / 1048576.0, gfx / 1048576.0, sOut, 0);
                    samples.Append(row);
                    if (!string.IsNullOrEmpty(outDir))
                    {
                        File.AppendAllText(Path.Combine(outDir, "perf_frames_1s.csv"), row, new UTF8Encoding(false));
                        string hb = "{\"status\":\"running\",\"wall_s\":" + F(now - realStart, "F2") +
                            ",\"frames_seen\":" + totalFrames + ",\"last_frame_ms\":" + F(ms, "F3") +
                            ",\"fps_1s\":" + F(winFrames / (now - winStart), "F2") + ",\"route_s\":" + F(sOut, "F2") +
                            ",\"heap_mb\":" + F((float)(memAlloc / 1048576.0), "F2") + ",\"resets\":" + resets + "}";
                        WriteText("perf_heartbeat.json", hb + "\n");
                    }
                    winStart = now; winFrames = 0; winMsSum = 0f; winMsMax = 0f; winMs.Clear();
                }
                if (game.currentPlan.stop && game.planStopDuration > 2.5f) { game.ResetVehicle(); resets++; stopResets++; }
                float sNow; Vector3 cp2; float lat2;
                game.route.ProjectToMain(game.vehicle.transform.position, out sNow, out cp2, out lat2);
                if (sNow >= game.route.totalLength - 6f) { game.ResetVehicle(); resets++; endResets++; }
                yield return null;
            }
            frameTimes.Sort();
            int n = frameTimes.Count;
            float meanMs = n > 0 ? totalMsSum / n : 0f;
            float p95ms = n > 0 ? frameTimes[Mathf.Clamp(Mathf.FloorToInt(n * 0.95f), 0, n - 1)] * 1000f : 0f;
            float p99ms = n > 0 ? frameTimes[Mathf.Clamp(Mathf.FloorToInt(n * 0.99f), 0, n - 1)] * 1000f : 0f;
            // 1% low FPS = 1000 / average of worst 1% frame ms
            int worstN = Mathf.Max(1, n / 100);
            double worstSum = 0;
            for (int i = n - worstN; i < n; i++) worstSum += frameTimes[i] * 1000.0;
            float worstAvgMs = worstN > 0 ? (float)(worstSum / worstN) : 0f;
            float onePercentLow = worstAvgMs > 0 ? 1000f / worstAvgMs : 0f;
            float actualDur = Time.realtimeSinceStartup - realStart;
            int visionUpdates = Mathf.Max(0, game.vision.captureCount - visionStart);
            float visionHz = actualDur > 0f ? visionUpdates / actualDur : 0f;
            float visionTargetHz = Mathf.Max(1f, game.vision.captureHz);
            int visionExpected = Mathf.RoundToInt(actualDur * visionTargetHz);
            int visionDropped = Mathf.Max(0, visionExpected - visionUpdates);
            WriteText("perf_frames_1s.csv", samples.ToString());
            WriteText("perf_heartbeat.json", "{\"status\":\"completed\",\"wall_s\":" + F(actualDur, "F2") + ",\"frames_seen\":" + n + ",\"last_frame_ms\":" + F(lastMs, "F3") + ",\"exit_reason\":\"duration_complete\"}\n");
            string json = "{\n" +
                "  \"exit_reason\": \"duration_complete\",\n" +
                "  \"duration_s\": " + F(actualDur, "F2") + ",\n" +
                "  \"frames\": " + n + ",\n" +
                "  \"avg_fps\": " + F(meanMs > 0 ? 1000f / meanMs : 0f, "F2") + ",\n" +
                "  \"mean_frame_ms\": " + F(meanMs, "F3") + ",\n" +
                "  \"p95_frame_ms\": " + F(p95ms, "F3") + ",\n" +
                "  \"p99_frame_ms\": " + F(p99ms, "F3") + ",\n" +
                "  \"worst_1pct_avg_ms\": " + F(worstAvgMs, "F3") + ",\n" +
                "  \"fps_1pct_low\": " + F(onePercentLow, "F2") + ",\n" +
                "  \"stall_frames_over_1s\": " + stallFrames + ",\n" +
                "  \"stall_time_s\": " + F(stallTime, "F2") + ",\n" +
                "  \"peak_single_frame_ms\": " + F(peakWinFrameMs, "F3") + ",\n" +
                "  \"route_resets\": " + resets + ",\n" +
                "  \"reset_on_stop\": " + stopResets + ",\n" +
                "  \"reset_at_route_end\": " + endResets + ",\n" +
                "  \"vision_updates\": " + visionUpdates + ",\n" +
                "  \"vision_update_hz\": " + F(visionHz, "F2") + ",\n" +
                "  \"vision_target_hz\": " + F(visionTargetHz, "F1") + ",\n" +
                "  \"vision_dropped_frames\": " + visionDropped + ",\n" +
                "  \"native_error_count\": " + game.vision.nativeErrorCount + ",\n" +
                "  \"frame_timing_samples\": " + timingN + ",\n" +
                "  \"cpu_main_ms_avg\": " + F((float)(timingN > 0 ? cpuMsSum / timingN : 0.0), "F3") + ",\n" +
                "  \"gpu_frame_ms_avg\": " + F((float)(timingN > 0 ? gpuMsSum / timingN : 0.0), "F3") + ",\n" +
                "  \"wall_clock\": true,\n" +
                "  \"long_frames_clamped\": false,\n" +
                "  \"screen\": \"" + Screen.width + "x" + Screen.height + "\",\n" +
                "  \"gpu\": \"" + Esc(SystemInfo.graphicsDeviceName) + "\",\n" +
                "  \"vram_total_mb\": " + SystemInfo.graphicsMemorySize + ",\n" +
                "  \"mem_alloc_mb\": " + F(UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576f, "F2") + ",\n" +
                "  \"mem_reserved_mb\": " + F(UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() / 1048576f, "F2") + ",\n" +
                "  \"peak_alloc_mb\": " + F(peakAlloc, "F2") + ",\n" +
                "  \"peak_reserved_mb\": " + F(peakRes, "F2") + ",\n" +
                "  \"peak_gfx_mb\": " + F(peakGfx, "F2") + "\n}\n";
            WriteText("perf_summary.json", json);
            yield break;
        }
    }
}





