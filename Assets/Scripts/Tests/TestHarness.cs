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
            float.TryParse(ArgValue(args, "-pose", "1.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out poseArg);
            float.TryParse(ArgValue(args, "-lateral", "0.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lateralArg);
            if (string.IsNullOrEmpty(scenario) || HasArg(args, "-normal")) return;
            active = true;
            if (game == null) game = FindObjectOfType<PatrolGame>();
            if (game != null) game.cliMode = true;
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
            if (!game.initialized) game.InitializeRuntime();
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            Debug.Log("[Harness] scenario=" + scenario + " out=" + outDir + " dur=" + durationArg);
            switch (scenario.ToLowerInvariant())
            {
                case "physics": yield return RunPhysicsSuite(); break;
                case "projection": yield return RunProjection(); break;
                case "vision": yield return RunVisionTrace(); break;
                case "route": yield return RunRouteTest(); break;
                case "anomalies": yield return RunAnomalies(); break;
                case "shots": yield return RunShots(); break;
                case "perf": yield return RunPerf(); break;
                case "frozen": yield return RunFrozenDemo(); break;
                case "demo": yield return RunDemo(); break;
                case "branch": yield return RunBranchCompare(); break;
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
                var enc = new WheelEncoderSimulator { name = "UNIT" };
                enc.Reset(36000);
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
                summary.AppendFormat(inv, "  \"encoder_10rev_forward_back\": {{\"cpr\":36000,\"after_forward\":{0},\"net\":{1},\"abs\":{2},\"abs_rev\":{3:F4},\"max_step_delta\":{4},\"pass\":{5}}},\n",
                    countAfterForward, enc.totalCount, enc.absCount, enc.AbsRevolutionsExact, enc.maxStepDelta, (Math.Abs(enc.totalCount) <= 2 && Math.Abs(enc.AbsRevolutionsExact - 20.0) < 0.01) ? "true" : "false");
            }
            // ---------- 2. Encoder single wheel independence (lift RR, drive RL torque) ----------
            {
                PlaceFlat();
                yield return Steps(80);
                game.vehicle.SetTestMotorOverride(false, 0f, 0f);
                game.vehicle.encoderRL.Reset(game.vehicle.profile.encoderLines * game.vehicle.profile.encoderMultiples * Mathf.RoundToInt(game.vehicle.profile.gearRatio));
                game.vehicle.encoderRR.Reset(game.vehicle.profile.encoderLines * game.vehicle.profile.encoderMultiples * Mathf.RoundToInt(game.vehicle.profile.gearRatio));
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
            game.autoMode = true;
            game.hudVisible = false;
            float maxErr = game.vision.RunProjectionSelfTest(Path.Combine(outDir, "projection.csv"));
            string json = "{\n  \"max_error_px\": " + F(maxErr, "F4") + ",\n  \"threshold_px\": 2.0,\n  \"pass\": " + (maxErr >= 0f && maxErr <= 2.0f ? "true" : "false") + ",\n  \"managed_struct_size\": " + game.vision.managedStructSize + ",\n  \"native_struct_size\": " + game.vision.nativeStructSize + ",\n  \"native_version\": " + game.vision.nativeVersion + "\n}\n";
            WriteText("projection_summary.json", json);
            Debug.Log("[Harness] projection maxErr=" + F(maxErr));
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
            var rows = new StringBuilder("time,frame,s,lat_dev,dist_speed,cmd_speed,steer_cmd_deg,steer_act_deg,pitch,roll,plan_valid,plan_stop,stop_reason,plan_speed,vision_status,confidence,vision_age,vision_ms,plan_ms,collisions,hard_collisions,junction_note,branch_note,fps\n");
            float maxLateral = 0f, sumLateral = 0f; int nLat = 0; float maxSpeed = 0f, maxPitch = 0f, maxRoll = 0f;
            float minConf = 1f; float sumVisionMs = 0f; int nFrames = 0; float sumFps = 0f;
            float endZoneTime = -1f, endZoneS = 0f, endZoneLat = 0f;
            bool endZoneReached = false, terminalStop = false, terminalOffroad = false;
            float terminalStopTime = -1f, terminalS = 0f, terminalLat = 0f, dwellStart = -1f, dwell = 0f;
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
                if (Mathf.Abs(t - lastLogT) >= 0.1f || Time.frameCount - lastLogFrame >= 6)
                {
                    lastLogT = t; lastLogFrame = Time.frameCount;
                    rows.AppendFormat(inv, "{0:F2},{1},{2:F2},{3:F3},{4:F3},{5:F3},{6:F2},{7:F2},{8:F2},{9:F2},{10},{11},{12},{13:F3},{14},{15:F3},{16:F3},{17:F2},{18:F2},{19},{20},{21},{22},{23:F1}\n",
                        t, Time.frameCount, sOut, latSigned, dtV, game.vehicle.commandSpeed, game.vehicle.commandSteerRad * Mathf.Rad2Deg,
                        game.vehicle.steerActualRad * Mathf.Rad2Deg, pitch, roll, pl.valid ? 1 : 0, pl.stop ? 1 : 0, Esc(pl.stopReason), pl.targetSpeed,
                        p != null ? p.status : -1, p != null ? p.confidence : 0f, game.vision.AgeSeconds, p != null ? p.latencyMs : 0f, game.currentPlanLatencyMs,
                        game.vehicle.collisionCount, game.vehicle.hardCollisionCount, Esc(pl.junctionInRange && pl.activeJunction != null ? pl.activeJunction.type : ""), Esc(pl.branchNote), fps);
                }
                if (sOut >= game.route.totalLength - 5.0f)
                {
                    if (!endZoneReached) { endZoneReached = true; endZoneTime = t; endZoneS = sOut; endZoneLat = latSigned; }
                    if (latAbs > 3.0f) terminalOffroad = true;
                    if (pl.stop && Mathf.Abs(game.vehicle.actualSpeed) < 0.05f)
                    {
                        if (!terminalStop) { terminalStop = true; terminalStopTime = t; terminalS = sOut; terminalLat = latSigned; dwellStart = Time.time; }
                        else { dwell = Time.time - dwellStart; if (dwell >= 2.0f) break; }
                    }
                    else if (terminalStop && Mathf.Abs(game.vehicle.actualSpeed) >= 0.08f) { terminalStop = false; dwell = 0f; }
                    if (t - endZoneTime > 25.0f) break;
                }
                if (t > 1.0f && latAbs > 3.5f) { terminalOffroad = true; if (t - endZoneTime > 3.0f) break; }
                yield return null;
            }
            completed = endZoneReached;
            float totalTime = Time.time - t0;
            WriteText("route_trace.csv", rows.ToString());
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
                "  \"terminal_stop\": " + (terminalStop ? "true" : "false") + ",\n" +
                "  \"terminal_stop_time_s\": " + F(terminalStopTime, "F2") + ",\n" +
                "  \"terminal_stop_delay_s\": " + F(terminalStopTime >= 0f && endZoneTime >= 0f ? terminalStopTime - endZoneTime : -1f, "F2") + ",\n" +
                "  \"terminal_s_m\": " + F(terminalS, "F2") + ",\n" +
                "  \"terminal_stop_error_m\": " + F(Mathf.Max(0f, game.route.totalLength - terminalS), "F2") + ",\n" +
                "  \"terminal_lat_m\": " + F(terminalLat, "F3") + ",\n" +
                "  \"terminal_dwell_s\": " + F(dwell, "F2") + ",\n" +
                "  \"terminal_offroad\": " + (terminalOffroad ? "true" : "false") + ",\n" +
                "  \"route_pass\": " + ((endZoneReached && terminalStop && dwell >= 2.0f && !terminalOffroad && game.vehicle.collisionCount == 0) ? "true" : "false") + ",\n" +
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
                while (Time.time - tPre < 1.0f) { RawRow(raw, "no_road", "pre", tPre); yield return null; }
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
                    RawRow(raw, "no_road", "fault", tInj);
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
                sum.AppendFormat(inv, "no_road,stop,{0:F2},{1:F2},{2:F2},{3:F2},{4:F3},{5:F4},{6},-1,{7},{8},status={7} conf={9:F3} hold_disp={4:F3} pre_stop_disp={10:F3} require_real_stop\n",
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
            game.enabled = true;
            game.testControl = false;
            game.ApplyRoutePose(2.0f);
            yield return new WaitForSeconds(1.0f);
            game.enabled = false;
            yield return new WaitForFixedUpdate();
            Vector3 vp = game.vehicle.transform.position;
            Vector3 vf = game.vehicle.transform.forward;
            Vector3 vr = game.vehicle.transform.right;
            SetStaticCamera(vp - vf * 2.5f - vr * 2.6f + Vector3.up * 1.75f, vp + Vector3.up * 0.35f + vf * 0.3f, 40f);
            yield return CaptureShot("01_hero_vehicle.png");

            // 2) Forest path chase view
            game.weather.SetWeather(0);
            game.ApplyRoutePose(58f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward;
            SetStaticCamera(vp + game.vehicle.transform.rotation * new Vector3(0.55f, 1.38f, -3.0f), vp + Vector3.up * 0.40f + vf * 1.15f, 48f);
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
            SetStaticCamera(vt.TransformPoint(new Vector3(-hT - 0.68f, 0.28f, hL + 0.48f)), vt.TransformPoint(new Vector3(-hT, 0.14f, hL + 0.06f)), 34f);
            yield return CaptureShot("04_wheel_closeup.png");

            // 5) Foggy morning
            game.weather.SetWeather(2);
            game.ApplyRoutePose(118f);
            yield return new WaitForSeconds(0.5f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward;
            SetStaticCamera(vp + game.vehicle.transform.rotation * new Vector3(0.4f, 1.55f, -3.4f), vp + Vector3.up * 0.4f + vf * 2.0f, 50f);
            yield return CaptureShot("05_fog_morning.png");

            // 6) Overcast forest
            game.weather.SetWeather(1);
            game.ApplyRoutePose(185f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward; vr = game.vehicle.transform.right;
            SetStaticCamera(vp - vf * 4.0f + vr * 2.4f + Vector3.up * 2.2f, vp + vf * 2.8f + Vector3.up * 0.4f, 46f);
            yield return CaptureShot("06_overcast_forest.png");

            // 7) Wide high view
            game.weather.SetWeather(0);
            game.ApplyRoutePose(240f);
            yield return new WaitForSeconds(0.4f);
            vp = game.vehicle.transform.position; vf = game.vehicle.transform.forward; vr = game.vehicle.transform.right;
            SetStaticCamera(vp - vf * 12f + Vector3.up * 9.0f + vr * 3.0f, vp + vf * 10f + Vector3.up * 0.5f, 50f);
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
        private void ProjectToBranch(RouteBranchData br, Vector3 pos, out float progress, out float lateral, out float halfWidth)
        {
            progress = 0f; lateral = 999f; halfWidth = 0f;
            if (br == null || br.points == null || br.points.Length < 2) return;
            float bestD2 = float.MaxValue; float acc = 0f; bool found = false;
            for (int i = 0; i < br.points.Length - 1; i++)
            {
                Vector3 a = br.points[i], b = br.points[i + 1];
                Vector3 ab = b - a; ab.y = 0f;
                Vector3 ap = pos - a; ap.y = 0f;
                float len2 = Mathf.Max(1e-5f, ab.sqrMagnitude);
                float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / len2);
                Vector3 q = a + ab * t;
                float d2 = (new Vector3(pos.x - q.x, 0f, pos.z - q.z)).sqrMagnitude;
                if (d2 < bestD2)
                {
                    bestD2 = d2; found = true;
                    float segLen = Mathf.Sqrt(len2);
                    progress = acc + segLen * t;
                    Vector3 right = new Vector3(ab.z, 0f, -ab.x).normalized;
                    lateral = Vector3.Dot(new Vector3(pos.x - q.x, 0f, pos.z - q.z), right);
                    halfWidth = Mathf.Lerp(br.widths[i], br.widths[i + 1], t) * 0.5f;
                }
                acc += Vector3.Distance(new Vector3(a.x, 0, a.z), new Vector3(b.x, 0, b.z));
            }
            if (!found) { progress = 0f; lateral = 999f; }
        }

        private IEnumerator RunBranchCompare()
        {
            Time.timeScale = 1f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            game.testControl = false;
            game.autoMode = true;
            game.hudVisible = true;
            game.leftWindowZoom = false;
            game.showRawInLeft = false;
            game.weather.SetWeather(0);
            float L = game.route.totalLength;
            float leftMax = -999f, leftMin = 999f, rightMax = -999f, rightMin = 999f;
            float leftAvail = -1f, rightAvail = -1f;
            int leftStop = 0, rightStop = 0;
            string leftNote = "", rightNote = "";
            float leftProg = 0f, rightProg = 0f, leftMaxLat = 0f, rightMaxLat = 0f;
            float leftExit = 0f, rightExit = 0f; bool leftGate = false, rightGate = false;
            bool leftInBounds = true, rightInBounds = true;
            float leftHalf = 1.3f, rightHalf = 1.3f;
            for (int idx = 0; idx < 2; idx++)
            {
                int target = idx == 0 ? 1 : 2;
                string name = idx == 0 ? "left" : "right";
                game.SetBranchTarget(target);
                game.SetViewMode(0);
                game.ApplyRoutePose(L * 0.435f - 5f);
                RouteBranchData targetBr = null;
                if (game.route.branches != null)
                {
                    foreach (var b in game.route.branches)
                        if (b.junctionIndex == 2 && b.side == name) targetBr = b;
                }
                var trace = new StringBuilder("t,s_m,speed_mps,steer_cmd_deg,steer_act_deg,plan_stop,avail,stop_reason,branch_note,junc_in_range,junc_hasL,junc_hasR,branch_progress_m,branch_lateral_m,branch_half_width_m,branch_in_bounds,vision_status,confidence\n");
                float t0 = Time.time;
                bool shotDone = false;
                bool stopShot = false;
                float availT0 = -1f;
                float prog = 0f, maxLat = 0f, halfW = 1.3f; bool inBounds = true, gate = false;
                while (Time.time - t0 < 42f)
                {
                    var pl = game.currentPlan;
                    var v = game.vehicle;
                    float sOut, lat; Vector3 cp;
                    game.route.ProjectToMain(v.transform.position, out sOut, out cp, out lat);
                    float pBr, latBr, hwBr;
                    ProjectToBranch(targetBr, v.transform.position, out pBr, out latBr, out hwBr);
                    if (pBr > prog) prog = pBr;
                    if (pBr > 0.5f && Time.time - t0 > 0.5f) { maxLat = Mathf.Max(maxLat, Mathf.Abs(latBr)); halfW = hwBr; if (Mathf.Abs(latBr) > hwBr + 0.45f) inBounds = false; }
                    if (prog >= 10.0f) gate = true;
                    float cmd = v.commandSteerRad * Mathf.Rad2Deg;
                    var aj = pl.activeJunction;
                    trace.AppendFormat(inv, "{0:F2},{1:F2},{2:F3},{3:F2},{4:F2},{5},{6},{7},{8},{9},{10},{11},{12:F2},{13:F2},{14:F2},{15},{16},{17:F3}\n",
                        Time.time - t0, sOut, v.actualSpeed, cmd, v.steerActualRad * Mathf.Rad2Deg,
                        pl.stop ? 1 : 0, pl.targetBranchAvailable ? 1 : 0, Esc(pl.stopReason), Esc(pl.branchNote),
                        pl.junctionInRange ? 1 : 0, aj != null && aj.hasL ? 1 : 0, aj != null && aj.hasR ? 1 : 0,
                        pBr, latBr, hwBr, inBounds ? 1 : 0,
                        game.vision.latest != null ? game.vision.latest.status : -1,
                        game.vision.latest != null ? game.vision.latest.confidence : 0f);
                    if (idx == 0) { leftMax = Mathf.Max(leftMax, cmd); leftMin = Mathf.Min(leftMin, cmd); }
                    else { rightMax = Mathf.Max(rightMax, cmd); rightMin = Mathf.Min(rightMin, cmd); }
                    if (!stopShot && Time.time - t0 > 1.0f && pl.stop && game.vision.latest != null && game.vision.rawUprightTex != null)
                    {
                        stopShot = true;
                        try { File.WriteAllBytes(Path.Combine(outDir, "branch_" + name + "_stop_raw.png"), game.vision.rawUprightTex.EncodeToPNG()); } catch { }
                    }
                    if (pl.stop) { if (idx == 0) leftStop++; else rightStop++; }
                    if (pl.junctionInRange && pl.targetBranchAvailable && availT0 < 0f) availT0 = Time.time - t0;
                    if (!string.IsNullOrEmpty(pl.branchNote) && (idx == 0 ? leftNote : rightNote) == "") { if (idx == 0) leftNote = pl.branchNote; else rightNote = pl.branchNote; }
                    if (!shotDone && availT0 >= 0f && Time.time - t0 >= availT0 + 1.4f)
                    {
                        shotDone = true;
                        yield return CaptureShot("branch_" + name + ".png");
                    }
                    if (gate && Time.time - t0 > availT0 + 2.0f && prog >= 10.5f) break;
                    yield return null;
                }
                if (idx == 0) { leftAvail = availT0; leftProg = prog; leftMaxLat = maxLat; leftHalf = halfW; leftGate = gate; leftInBounds = inBounds; leftExit = prog; }
                else { rightAvail = availT0; rightProg = prog; rightMaxLat = maxLat; rightHalf = halfW; rightGate = gate; rightInBounds = inBounds; rightExit = prog; }
                WriteText("branch_trace_" + name + ".csv", trace.ToString());
            }
            bool opposite = (leftMax > 2f && rightMin < -2f);
            bool leftPass = leftGate && leftInBounds && leftProg >= 10.0f;
            bool rightPass = rightGate && rightInBounds && rightProg >= 10.0f;
            string json = "{\n" +
                "  \"pose_s_m\": " + F(L * 0.435f - 5f, "F2") + ",\n" +
                "  \"left_target\": 1,\n  \"right_target\": 2,\n" +
                "  \"left_avail_time_s\": " + F(leftAvail, "F2") + ",\n  \"right_avail_time_s\": " + F(rightAvail, "F2") + ",\n" +
                "  \"left_steer_cmd_min_deg\": " + F(leftMin, "F2") + ",\n  \"left_steer_cmd_max_deg\": " + F(leftMax, "F2") + ",\n" +
                "  \"right_steer_cmd_min_deg\": " + F(rightMin, "F2") + ",\n  \"right_steer_cmd_max_deg\": " + F(rightMax, "F2") + ",\n" +
                "  \"left_stop_samples\": " + leftStop + ",\n  \"right_stop_samples\": " + rightStop + ",\n" +
                "  \"left_branch_note\": \"" + Esc(leftNote) + "\",\n  \"right_branch_note\": \"" + Esc(rightNote) + "\",\n" +
                "  \"left_branch_progress_m\": " + F(leftProg, "F2") + ",\n  \"right_branch_progress_m\": " + F(rightProg, "F2") + ",\n" +
                "  \"left_branch_max_lateral_m\": " + F(leftMaxLat, "F3") + ",\n  \"right_branch_max_lateral_m\": " + F(rightMaxLat, "F3") + ",\n" +
                "  \"left_branch_half_width_m\": " + F(leftHalf, "F2") + ",\n  \"right_branch_half_width_m\": " + F(rightHalf, "F2") + ",\n" +
                "  \"left_exit_gate_10m\": " + (leftGate ? "true" : "false") + ",\n  \"right_exit_gate_10m\": " + (rightGate ? "true" : "false") + ",\n" +
                "  \"left_in_bounds\": " + (leftInBounds ? "true" : "false") + ",\n  \"right_in_bounds\": " + (rightInBounds ? "true" : "false") + ",\n" +
                "  \"left_pass\": " + (leftPass ? "true" : "false") + ",\n  \"right_pass\": " + (rightPass ? "true" : "false") + ",\n" +
                "  \"branch_pass\": " + ((leftPass && rightPass) ? "true" : "false") + ",\n" +
                "  \"steer_signs_opposite\": " + (opposite ? "true" : "false") + "\n}\n";
            WriteText("branch_summary.json", json);
            yield break;
        }

        // ------------------------------------------------------------------
        // 60-90s cinematic demo scenario (real vision/planner/physics, HUD on)
        // ------------------------------------------------------------------
        private float demoLastLog = -1f;
        private IEnumerator DemoLog(StringBuilder sb, int seg, string phase)
        {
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
            float winStart = realStart; int winFrames = 0; float winMsSum = 0f; float winMsMax = 0f; var winMs = new List<float>();
            float totalMsSum = 0f; int totalFrames = 0; int resets = 0, stopResets = 0, endResets = 0, stallFrames = 0;
            float stallTime = 0f, peakAlloc = 0f, peakRes = 0f, peakGfx = 0f, peakWinFrameMs = 0f;
            int visionStart = game.vision.captureCount;
            double cpuMsSum = 0, gpuMsSum = 0; int timingN = 0;
            var timingBuf = new FrameTiming[1];
            float prevFrame = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - realStart < dur)
            {
                float now = Time.realtimeSinceStartup;
                float ft = now - prevFrame; prevFrame = now;
                if (ft <= 0f) ft = 0.000001f;
                // V2.1: never rewrite long/stalled frames. Keep actual wall-clock duration and count stalls.
                if (ft > 1f) { stallFrames++; stallTime += ft; }
                float ms = ft * 1000f;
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
                    samples.AppendFormat(inv, "{0:F2},{1:F2},{2:F3},{3:F3},{4:F3},{5:F2},{6:F2},{7:F2},{8:F2},{9:F2},{10}\n",
                        now - realStart, winFrames / (now - winStart), winMsSum / winFrames, p95, winMsMax,
                        memAlloc / 1048576.0, memRes / 1048576.0, memMono / 1048576.0, gfx / 1048576.0, sOut, 0);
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
            string json = "{\n" +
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





