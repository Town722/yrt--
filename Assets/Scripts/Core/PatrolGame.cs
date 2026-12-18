using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace PatrolV2
{
    [DefaultExecutionOrder(-20)]
    public class PatrolGame : MonoBehaviour
    {
        public static PatrolGame Instance;

        [Header("Scene references")]
        public SceneRoute route;
        public VehiclePhysicsController vehicle;
        public VisionPerception vision;
        public WeatherController weather;
        public Camera mainCamera;
        public Transform terminalMarker;
        public float terminalTriggerRangeM = 1.15f;

        [NonSerialized] public bool terminalStopLatched;
        [NonSerialized] public float terminalStopRangeEstM = -1f;
        [NonSerialized] public float terminalStopLatchedTime = -1f;
        [NonSerialized] public string terminalStopReason = "";

        [Header("Runtime")]
        public bool autoMode = true;
        public int branchTarget = 0; // 0 straight, 1 left, 2 right
        public bool paused = false;
        public float cruiseSpeed = 1.0f;
        public bool cliMode = false;
        public bool testControl = false;
        public bool hudVisible = true;
        public int viewMode = 0;
        public const int ViewCount = 7;
        public readonly string[] viewNames = { "第三人称跟拍", "前轮独立转向特写", "后轮/悬挂/编码器特写", "俯视道路", "车头第一视角", "侧向跟拍", "第一人称林道" };
        public bool leftWindowZoom = false;
        public bool showRawInLeft = false;
        [NonSerialized] public string demoCaption = "";

        // Telemetry exposed to HUD / harness / export.
        [NonSerialized] public PlannerResult currentPlan = new PlannerResult();
        [NonSerialized] public float currentPlanLatencyMs;
        [NonSerialized] public float pursuitLookahead = 0f;
        [NonSerialized] public Vector2 pursuitLookaheadPoint;
        [NonSerialized] public float resetCount = 0;
        [NonSerialized] public float distanceTravelled = 0f;
        [NonSerialized] public float maxSpeedSeen = 0f;
        [NonSerialized] public string lastFreezeDir = "";
        [NonSerialized] public float freezeToastUntil = -1f;
        [NonSerialized] public bool initialized;
        [NonSerialized] public float maxAbsPitchDeg, maxAbsRollDeg;
        [NonSerialized] public float elapsedRunTime = 0f;
        [NonSerialized] public float planStopDuration = 0f;

        [NonSerialized] public float manualThrottle;
        [NonSerialized] public float manualSteer;
        [NonSerialized] public bool manualBrake;

        private LocalPlanner planner = new LocalPlanner();
        private PurePursuitController pursuit = new PurePursuitController();
        private GcsMissionDriver gcsMission = new GcsMissionDriver();
        private Vector3 lastPos;
        private bool hasLastPos;
        private float stepResumeAtSim = -1f;
        private float pauseStepTarget = 0f;
        private Texture2D displayReadTex;
        private int slowIndex = 0;
        private readonly float[] slowValues = { 1f, 0.25f, 0.5f };
        private Vector3 camPosVel;
        private bool snapCamera = true;
        private string freezeCounter = "";

        public float CurrentTimeScale { get { return slowValues[slowIndex]; } }
        public PurePursuitController Pursuit { get { return pursuit; } }
        public LocalPlanner Planner { get { return planner; } }
        public GcsMissionDriver GcsMission { get { return gcsMission; } }
        public float VisualAge { get { return vision != null ? vision.AgeSeconds : 999f; } }

        private void Awake()
        {
            Instance = this;
            Time.fixedDeltaTime = 0.01f;
            Application.runInBackground = true;
        }

        private void Start()
        {
            InitializeRuntime();
            // CLI flag can enable cliMode early; harness handles full scenario.
            if (!cliMode && (Application.isEditor == false)) QualitySettings.vSyncCount = 1;
            if (!cliMode && (Application.isEditor == false)) Application.targetFrameRate = 60;
        }

        public void InitializeRuntime()
        {
            if (initialized) return;
            initialized = true;
            if (vehicle == null) vehicle = FindObjectOfType<VehiclePhysicsController>();
            if (vision == null) vision = FindObjectOfType<VisionPerception>();
            if (route == null) route = FindObjectOfType<SceneRoute>();
            if (weather == null) weather = FindObjectOfType<WeatherController>();
            if (mainCamera == null) mainCamera = Camera.main;
            if (vehicle == null || vision == null || route == null || mainCamera == null)
            {
                Debug.LogError("[PatrolGame] 场景引用缺失");
                return;
            }
            vehicle.EnsureInitialized();
            vision.vehicle = vehicle;
            vision.Initialize(Application.streamingAssetsPath);
            ResetVehicleInternal(true);
            if (weather != null) weather.Apply(weather.weatherIndex);
            SnapCamera();
        }

        public void ResetVehicleInternal(bool resetPlanner)
        {
            if (vehicle == null || route == null) return;
            if (route.points == null || route.points.Length < 3)
            {
                route.BuildMainRouteFromControls();
            }
            // Spawn 1 m inside the road so all four wheels rest on the road mesh
            // (the raw route endpoint sits at the cut edge of the strip).
            Vector3 p = route.SamplePosition(1.0f);
            Vector3 t3 = route.SampleTangent(1.0f);
            if (t3.sqrMagnitude < 1e-6f) t3 = Vector3.forward;
            // V2.2: align chassis attitude with longitudinal road grade (sloped road).
            Quaternion rot = Quaternion.LookRotation(t3.normalized, Vector3.up);
            p += Vector3.up * 0.10f;
            vehicle.ResetTo(p, rot);
            if (resetPlanner)
            {
                planner.Reset();
                pursuit.Reset();
                gcsMission.ResetProgress();
                currentPlan = new PlannerResult();
            }
            ResetTerminalLatch();
            manualThrottle = 0f;
            manualSteer = 0f;
            manualBrake = false;
            hasLastPos = false;
            snapCamera = true;
            resetCount += 1f;
            if (vision != null) vision.plannerReset();
        }

        public void ApplyRoutePose(float s, float lateral = 0f, float lift = 0.10f)
        {
            if (vehicle == null || route == null || route.points == null || route.points.Length < 3) return;
            Vector3 p = route.SamplePosition(s);
            Vector3 t3 = route.SampleTangent(s);
            if (t3.sqrMagnitude < 1e-6f) t3 = Vector3.forward;
            t3.Normalize();
            Vector3 th = new Vector3(t3.x, 0f, t3.z).normalized;
            Vector3 right = new Vector3(th.z, 0f, -th.x);
            Vector3 pos = p + right * lateral + Vector3.up * lift;
            // V2.2: align chassis with road grade so wheels/camera sit on the sloped surface.
            Quaternion rot = Quaternion.LookRotation(t3, Vector3.up);
            if (vehicle.Body != null)
            {
                vehicle.ResetTo(pos, rot);
            }
            planner.Reset();
            pursuit.Reset();
            gcsMission.ResetProgress();
            currentPlan = new PlannerResult();
            ResetTerminalLatch();
            if (vision != null) vision.plannerReset();
            hasLastPos = false;
            snapCamera = true;
        }

        public void ResetTerminalLatch()
        {
            terminalStopLatched = false;
            terminalStopRangeEstM = -1f;
            terminalStopLatchedTime = -1f;
            terminalStopReason = "";
        }

        /// <summary>任务/测试配置：把可感知终点标志布置到路线某里程（仅移动场景标志，算法不读取其真值坐标）。</summary>
        public void SetTerminalMarkerAtS(float s, float lift = 0f)
        {
            if (terminalMarker == null || route == null) return;
            Vector3 p = route.SamplePosition(s);
            Vector3 t = route.SampleTangent(s); t.y = 0f; t.Normalize();
            terminalMarker.position = p + Vector3.up * lift;
            terminalMarker.rotation = Quaternion.LookRotation(t, Vector3.up);
            ResetTerminalLatch();
        }

        public float TerminalMarkerTrueS()
        {
            if (terminalMarker == null || route == null) return route != null ? route.totalLength - 18.0f : 0f;
            float sOut, lat; Vector3 cp;
            route.ProjectToMain(terminalMarker.position, out sOut, out cp, out lat);
            return sOut;
        }

        public void ResetVehicle()
        {
            ResetVehicleInternal(true);
        }

        public void SetBranchTarget(int b)
        {
            branchTarget = Mathf.Clamp(b, 0, 2);
        }

        public void SetAutoMode(bool auto)
        {
            autoMode = auto;
            if (!auto) { manualThrottle = 0f; manualSteer = 0f; manualBrake = false; }
        }

        public void SetViewMode(int v)
        {
            viewMode = ((v % ViewCount) + ViewCount) % ViewCount;
            snapCamera = true;
        }

        public void CycleView() { SetViewMode(viewMode + 1); }

        public void SetPaused(bool p)
        {
            paused = p;
            if (paused)
            {
                stepResumeAtSim = -1f;
                Time.timeScale = 0f;
            }
            else
            {
                Time.timeScale = CurrentTimeScale;
            }
        }

        public void StepOnce()
        {
            if (!paused) return;
            pauseStepTarget = 0.012f; // one fixed step window
            Time.timeScale = 1f;
            stepResumeAtSim = Time.time + pauseStepTarget;
        }

        public void CycleSlowMotion()
        {
            slowIndex = (slowIndex + 1) % slowValues.Length;
            if (!paused) Time.timeScale = CurrentTimeScale;
        }

        public void ExportFrozenFrame()
        {
            if (vision == null || vehicle == null) return;
            try
            {
                string baseDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Frozen"));
                if (Directory.Exists(Path.Combine(Application.dataPath, "..", "Library"))) baseDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Frozen"));
                Directory.CreateDirectory(baseDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                string dir = Path.Combine(baseDir, "frame_" + stamp);
                Directory.CreateDirectory(dir);

                // 1) Raw 320x240 capture (algorithm input).
                byte[] rawPng = vision.rawUprightTex.EncodeToPNG();
                File.WriteAllBytes(Path.Combine(dir, "original_320x240.png"), rawPng);

                // 2) Render high-res 4:3 display camera (same transform/FOV as algorithm camera).
                var dispCam = vision.displayCamera;
                dispCam.enabled = true;
                if (vision.displayRT == null) vision.ForceCaptureNow();
                RenderTexture prev = RenderTexture.active;
                dispCam.Render();
                RenderTexture.active = vision.displayRT;
                if (displayReadTex == null) displayReadTex = new Texture2D(960, 720, TextureFormat.RGB24, false, false);
                displayReadTex.ReadPixels(new Rect(0, 0, 960, 720), 0, 0, false);
                displayReadTex.Apply(false, false);
                RenderTexture.active = prev;
                byte[] bottomUp = displayReadTex.GetRawTextureData();
                int w = 960, h = 720;
                byte[] upright = new byte[w * h * 3];
                for (int y = 0; y < h; y++) Buffer.BlockCopy(bottomUp, (h - 1 - y) * w * 3, upright, y * w * 3, w * 3);

                OverlayModel model = PatrolOverlayBuilder.Build(vision.latest, currentPlan, vehicle, vision,
                    pursuitLookaheadPoint, PatrolOverlayBuilder.BuildPredictedPath(vehicle), true);
                OverlayRasterizer.DrawModel(upright, w, h, model);
                // Texture2D raw data is bottom-up; flip the finished image so the exported PNG is upright.
                byte[] finalRows = new byte[w * h * 3];
                for (int y = 0; y < h; y++) Buffer.BlockCopy(upright, (h - 1 - y) * w * 3, finalRows, y * w * 3, w * 3);
                var outTex = new Texture2D(w, h, TextureFormat.RGB24, false, false);
                outTex.LoadRawTextureData(finalRows);
                outTex.Apply(false, false);
                File.WriteAllBytes(Path.Combine(dir, "overlay_960x720.png"), outTex.EncodeToPNG());
                Destroy(outTex);

                // 3) Structured same-frame data.
                File.WriteAllText(Path.Combine(dir, "frame.json"), BuildFrozenJson(), new UTF8Encoding(false));
                lastFreezeDir = dir;
                freezeToastUntil = Time.unscaledTime + 3.5f;
                Debug.Log("[Frozen] 导出单帧: " + dir);
            }
            catch (Exception e)
            {
                Debug.LogError("[Frozen] 导出失败: " + e.Message);
            }
        }

        private string BuildFrozenJson()
        {
            var p = vision.latest;
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"timestamp_ns\": {0},\n", p != null ? p.timestampNs : 0);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"frame_idx\": {0},\n", p != null ? p.nativeFrameIdx : -1);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"input_width\": 320, \"input_height\": 240,\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"camera_intrinsics\": {{\"fx\": 210.0, \"fy\": 210.0, \"cx\": 159.5, \"cy\": 119.5, \"height_m\": 0.55, \"pitch_deg\": 12.0}},\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"status\": {0}, \"confidence\": {1:F4}, \"latency_ms\": {2:F3}, \"metric_valid\": {3}, \"fitted\": {4}, \"error_code\": {5}, \"mask_area_m2\": {6:F2}, \"width_near_m\": {7:F2}, \"shadow_ratio\": {8:F2}, \"blown_ratio\": {9:F2},\n",
                p.status, p.confidence, p.latencyMs, p.metricValid ? "true" : "false", p.fitted ? "true" : "false", p.errorCode, p.maskArea, p.widthNear, p.shadowRatio, p.blownRatio);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"center_curve\": ");
            AppendVec2Array(sb, p.center);
            sb.Append(",\n  \"left_edge\": "); AppendVec2Array(sb, p.leftEdge);
            sb.Append(",\n  \"right_edge\": "); AppendVec2Array(sb, p.rightEdge);
            sb.Append(",\n  \"junctions\": ");
            sb.Append("[");
            for (int i = 0; i < p.junctions.Count; i++)
            {
                var j = p.junctions[i];
                if (i > 0) sb.Append(",");
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "{{\"type\":\"{0}\",\"state\":\"{1}\",\"x_start\":{2:F3},\"x_end\":{3:F3},\"ext_l\":{4:F3},\"ext_r\":{5:F3},\"depth\":{6:F3},\"conf\":{7:F3},\"has_l\":{8},\"has_r\":{9},\"forward\":{10},\"exit_mask\":{11}}}",
                    j.type, j.state, j.xStart, j.xEnd, j.extL, j.extR, j.depth, j.conf,
                    j.hasL ? "true" : "false", j.hasR ? "true" : "false", j.forward ? "true" : "false", j.exitMask);
            }
            sb.Append("],\n  \"plan\": {");
            sb.AppendFormat(CultureInfo.InvariantCulture, "\"valid\":{0},\"stop\":{1},\"stop_reason\":\"{2}\",\"target_speed\":{3:F3},\"branch_target\":{4},\"branch_note\":\"{5}\",\"lookahead\":[{6:F3},{7:F3}],\"path\":",
                currentPlan.valid ? "true" : "false", currentPlan.stop ? "true" : "false",
                EscapeJson(currentPlan.stopReason), currentPlan.targetSpeed, currentPlan.branchTarget, EscapeJson(currentPlan.branchNote),
                pursuitLookaheadPoint.x, pursuitLookaheadPoint.y);
            AppendVec2Array(sb, currentPlan.path);
            sb.Append("},\n  \"swept_half_width_m\": ");
            float halfW = vehicle.profile.track * 0.5f + vehicle.profile.tireWidth * 0.5f + 0.02f;
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0:F4},\n", halfW);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"predicted_actual_path\": ");
            AppendVec2Array(sb, PatrolOverlayBuilder.BuildPredictedPath(vehicle));
            sb.Append(",\n  \"vehicle\": {");
            sb.AppendFormat(CultureInfo.InvariantCulture, "\"speed\":{0:F3},\"steer_command_deg\":{1:F3},\"steer_actual_deg\":{2:F3},\"front_left_deg\":{3:F3},\"front_right_deg\":{4:F3},\"profile\":\"{5}\",\"profile_badge\":\"{6}\"",
                vehicle.actualSpeed, vehicle.commandSteerRad * Mathf.Rad2Deg, vehicle.steerActualRad * Mathf.Rad2Deg,
                vehicle.steerLeftRad * Mathf.Rad2Deg, vehicle.steerRightRad * Mathf.Rad2Deg,
                vehicle.profile.id, VehicleProfiles.Badge);
            sb.Append("}\n}\n");
            return sb.ToString();
        }

        private static void AppendVec2Array(StringBuilder sb, List<Vector2> pts)
        {
            sb.Append("[");
            if (pts != null)
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.AppendFormat(CultureInfo.InvariantCulture, "[{0:F4},{1:F4}]", pts[i].x, pts[i].y);
                }
            }
            sb.Append("]");
        }

        private static string EscapeJson(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private void Update()
        {
            if (!initialized) return;
            gcsMission.Poll(Time.unscaledDeltaTime);
            if (paused && stepResumeAtSim > 0f && Time.time >= stepResumeAtSim)
            {
                stepResumeAtSim = -1f;
                Time.timeScale = 0f;
            }
            if (cliMode) return;

            // Global hotkeys
            if (Input.GetKeyDown(KeyCode.M)) SetAutoMode(!autoMode);
            if (Input.GetKeyDown(KeyCode.R)) ResetVehicle();
            if (Input.GetKeyDown(KeyCode.P)) SetPaused(!paused);
            if (Input.GetKeyDown(KeyCode.N)) StepOnce();
            if (Input.GetKeyDown(KeyCode.Y)) CycleSlowMotion();
            if (Input.GetKeyDown(KeyCode.Tab)) leftWindowZoom = !leftWindowZoom;
            if (Input.GetKeyDown(KeyCode.F)) showRawInLeft = !showRawInLeft;
            if (Input.GetKeyDown(KeyCode.V)) CycleView();
            if (Input.GetKeyDown(KeyCode.Alpha1)) SetBranchTarget(0);
            if (Input.GetKeyDown(KeyCode.Alpha2)) SetBranchTarget(1);
            if (Input.GetKeyDown(KeyCode.Alpha3)) SetBranchTarget(2);
            if (Input.GetKeyDown(KeyCode.T) && weather != null) weather.NextWeather();
            if (Input.GetKeyDown(KeyCode.G)) gcsMission.Enabled = !gcsMission.Enabled;
            if (Input.GetKeyDown(KeyCode.E)) ExportFrozenFrame();
            if (Input.GetKeyDown(KeyCode.H)) hudVisible = !hudVisible;
            if (Input.GetKeyDown(KeyCode.F1)) vehicle.ApplyProfile(0);
            if (Input.GetKeyDown(KeyCode.F2)) vehicle.ApplyProfile(1);
            if (Input.GetKeyDown(KeyCode.F3)) vehicle.ApplyProfile(2);

            if (!autoMode)
            {
                float steerIn = 0f, thrIn = 0f;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) steerIn += 1f;
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) steerIn -= 1f;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) thrIn += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) thrIn -= 1f;
                manualSteer = Mathf.MoveTowards(manualSteer, steerIn, 2.8f * Time.unscaledDeltaTime);
                manualThrottle = Mathf.MoveTowards(manualThrottle, thrIn, 2.2f * Time.unscaledDeltaTime);
                manualBrake = Input.GetKey(KeyCode.Space);
            }
        }

        private void FixedUpdate()
        {
            if (!initialized || vehicle == null) return;
            float dt = Time.fixedDeltaTime;
            if (testControl)
            {
                vehicle.driveEnabled = true;
                vehicle.StepSimulation(dt);
                return;
            }
            // Planner runs each physics step from the latest vision frame; no ground truth access.
            float lat;
            currentPlan = planner.Build(vision.latest, vision.AgeSeconds, vehicle.actualSpeed, branchTarget, cruiseSpeed, vehicle.profile, out lat, vehicle.actualYawRate);
            currentPlanLatencyMs = lat;
            // V2.2 task arrival: a blue overhead terminal board is perceived from raw camera pixels.
            // Only its apparent image width/range is used; no route/ground-truth position is read here.
            var pf = vision.latest;
            if (!terminalStopLatched && pf != null && pf.terminalDetected && pf.status != 3 &&
                pf.terminalRangeEstM > 0f && pf.terminalRangeEstM <= terminalTriggerRangeM)
            {
                terminalStopLatched = true;
                terminalStopRangeEstM = pf.terminalRangeEstM;
                terminalStopLatchedTime = Time.time;
                terminalStopReason = "到站停车：视觉终点标志";
            }
            if (terminalStopLatched)
            {
                currentPlan.valid = true;
                currentPlan.stop = true;
                currentPlan.targetSpeed = 0f;
                currentPlan.stopReason = terminalStopReason;
                currentPlan.branchNote = "terminal_range_est=" + terminalStopRangeEstM.ToString("F2", CultureInfo.InvariantCulture) + "m";
            }
            if (autoMode && gcsMission.Enabled && gcsMission.HasMission)
            {
                PlannerResult gcsPlan = gcsMission.Build(vehicle.transform.position, vehicle.transform.forward, vehicle.actualSpeed);
                if (gcsPlan != null) currentPlan = gcsPlan;
            }
            if (currentPlan.stop) planStopDuration += dt; else planStopDuration = 0f;
            if (autoMode)
            {
                float steer = pursuit.Compute(currentPlan, vehicle.actualSpeed, vehicle.profile);
                pursuitLookahead = pursuit.lookaheadUsed;
                pursuitLookaheadPoint = pursuit.lookaheadPoint;
                vehicle.commandSteerRad = steer;
                vehicle.commandSpeed = currentPlan.stop || !currentPlan.valid ? 0f : currentPlan.targetSpeed;
                vehicle.emergencyBrake = false;
            }
            else
            {
                // 纯手动优先：视觉规划结果不接管油门/转向，也不触发自动 AEB。
                // Space 是驾驶员主动刹车；树木、护栏和车辆碰撞仍由物理 Collider 处理。
                pursuitLookahead = 0f;
                pursuitLookaheadPoint = Vector2.zero;
                vehicle.commandSteerRad = manualSteer * vehicle.MaxEquivalentSteerRad;
                vehicle.commandSpeed = manualBrake ? 0f : vehicle.profile.maxSpeed * 0.75f * manualThrottle;
                vehicle.emergencyBrake = manualBrake;
            }
            vehicle.driveEnabled = true;
            vehicle.StepSimulation(dt);

            if (hasLastPos)
            {
                Vector3 d = vehicle.transform.position - lastPos;
                d.y = 0f;
                distanceTravelled += d.magnitude;
            }
            lastPos = vehicle.transform.position;
            hasLastPos = true;
            float sp = Mathf.Abs(vehicle.actualSpeed);
            if (sp > maxSpeedSeen) maxSpeedSeen = sp;
            Vector3 e = vehicle.transform.eulerAngles;
            float pitch = Mathf.DeltaAngle(0f, e.x);
            float roll = Mathf.DeltaAngle(0f, e.z);
            if (Mathf.Abs(pitch) > maxAbsPitchDeg) maxAbsPitchDeg = Mathf.Abs(pitch);
            if (Mathf.Abs(roll) > maxAbsRollDeg) maxAbsRollDeg = Mathf.Abs(roll);
            elapsedRunTime += dt;
        }

        private void LateUpdate()
        {
            if (!initialized || mainCamera == null || vehicle == null) return;
            UpdateCamera(Time.unscaledDeltaTime);
        }

        public void SnapCamera() { snapCamera = true; UpdateCamera(0.016f); }

        private void UpdateCamera(float dt)
        {
            if (mainCamera == null || vehicle == null) return;
            Transform vt = vehicle.transform;
            float halfT = vehicle.profile.track * 0.5f;
            float halfL = vehicle.profile.wheelbase * 0.5f;
            Vector3 desiredPos = vt.position + vt.rotation * new Vector3(0f, 1.55f, -3.1f);
            Vector3 lookAt = vt.position + vt.up * 0.42f + vt.forward * 1.1f;
            float fov = 52f;
            bool smooth = true;
            switch (viewMode)
            {
                case 0:
                    desiredPos = vt.position + vt.rotation * new Vector3(0.55f, 1.38f, -3.0f);
                    lookAt = vt.position + Vector3.up * 0.40f + vt.forward * 1.15f;
                    fov = 48f; break;
                case 1:
                    desiredPos = vt.TransformPoint(new Vector3(-halfT - 0.68f, 0.28f, halfL + 0.48f));
                    lookAt = vt.TransformPoint(new Vector3(-halfT, 0.14f, halfL + 0.06f));
                    fov = 34f; smooth = false; break;
                case 2:
                    desiredPos = vt.TransformPoint(new Vector3(halfT + 0.62f, 0.34f, -halfL - 0.55f));
                    lookAt = vt.TransformPoint(new Vector3(halfT, 0.18f, -halfL));
                    fov = 34f; smooth = false; break;
                case 3:
                    desiredPos = vt.position + vt.rotation * new Vector3(0f, 8.5f, -1.4f);
                    lookAt = vt.position + vt.forward * 0.6f;
                    fov = 45f; break;
                case 4:
                    desiredPos = vt.TransformPoint(new Vector3(0f, 0.82f, halfL + 0.62f));
                    lookAt = vt.TransformPoint(new Vector3(0f, 0.52f, halfL + 5.5f));
                    fov = 62f; smooth = false; break;
                case 5:
                    desiredPos = vt.TransformPoint(new Vector3(-2.9f, 1.05f, 0.5f));
                    lookAt = vt.position + Vector3.up * 0.32f + vt.forward * 0.2f;
                    fov = 38f; break;
                default:
                    desiredPos = vt.TransformPoint(new Vector3(0f, 0.92f, 0.68f));
                    lookAt = vt.TransformPoint(new Vector3(0f, 0.62f, 6.0f));
                    fov = 60f; smooth = false; break;
            }
            if (viewMode == 1 || viewMode == 2)
            {
                // Close-ups must track wheel without smoothing lag.
                smooth = false;
            }
            if (snapCamera || !smooth)
            {
                if (viewMode == 1 || viewMode == 2)
                {
                    // keep hard tracking every frame for wheel close-ups
                    mainCamera.transform.position = desiredPos;
                    mainCamera.transform.rotation = Quaternion.LookRotation((lookAt - desiredPos).normalized, vt.up);
                }
                else
                {
                    mainCamera.transform.position = desiredPos;
                    mainCamera.transform.rotation = Quaternion.LookRotation((lookAt - desiredPos).normalized, Vector3.up);
                }
                camPosVel = Vector3.zero;
                if (snapCamera) snapCamera = false;
            }
            else
            {
                float k = 1f - Mathf.Exp(-Mathf.Max(0.001f, dt) * 5.5f);
                mainCamera.transform.position = Vector3.Lerp(mainCamera.transform.position, desiredPos, k);
                Quaternion q = Quaternion.LookRotation((lookAt - mainCamera.transform.position).normalized, Vector3.up);
                mainCamera.transform.rotation = Quaternion.Slerp(mainCamera.transform.rotation, q, k);
            }
            mainCamera.fieldOfView = Mathf.Lerp(mainCamera.fieldOfView, fov, 0.25f);
            if (viewMode == 1 || viewMode == 2) mainCamera.fieldOfView = fov;
        }
    }
}
