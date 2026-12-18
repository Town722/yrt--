using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace PatrolV2
{
    public class JunctionInfo
    {
        public int index;
        public string type;
        public string state;
        public float xStart, xEnd, extL, extR, depth, conf;
        public bool hasL, hasR, forward, rejected;
        public int exitMask;
        public bool IsCandidate { get { return state == "candidate" && !rejected && conf >= 0.35f; } }
    }

    public class PerceptionFrame
    {
        public int seq;
        // V2.3: episode/turn id lets planners/tests reject frames from a previous reset/teleport even if timestamps wrap.
        public int episode;
        public long timestampNs;
        public int nativeFrameIdx;
        public int status;
        public int errorCode;
        public float confidence;
        public float seedScore;
        public float lateralDev;
        public float headingDev;
        public float curvature;
        public float widthNear;
        public float maskArea;
        public float shadowRatio;
        public float blownRatio;
        public float latencyMs;
        public bool appearanceFrozen;
        public bool fitted;
        public bool metricValid;
        public bool stopActive;
        // V2.5 confidence-factor diagnostics (native independent observables).
        public double diagSegQuality, diagFitQ, diagVfFactor, diagValidFrac, diagRms;
        public double diagSegRawQuality, diagWidthNear, diagMinVisibleX, diagMaxVisibleX;
        public int diagVcnt, diagVtot, diagRidx, diagRows, diagCValid, diagRawValid, diagRowsVisible, diagVcntVisibleMask, diagVtotVisibleMask; public bool diagSpanOk;
        public bool diagFrozen, diagFitted;
        public float[] rowX = new float[0], rowL = new float[0], rowR = new float[0], rowValidColFrac = new float[0];
        public int[] rowFlags = new int[0];
        public void ClearDiag()
        {
            diagSegQuality = diagFitQ = diagVfFactor = diagValidFrac = diagRms = 0;
            diagSegRawQuality = diagWidthNear = diagMinVisibleX = diagMaxVisibleX = 0;
            diagVcnt = diagVtot = diagRidx = diagRows = diagCValid = diagRawValid = diagRowsVisible = diagVcntVisibleMask = diagVtotVisibleMask = 0;
            diagFrozen = diagFitted = false;
            rowX = new float[0]; rowL = new float[0]; rowR = new float[0]; rowValidColFrac = new float[0]; rowFlags = new int[0];
        }
        // V2.2: perceivable terminal marker detector output (from raw RGB only; no scene truth).
        public bool terminalDetected;
        public float terminalRangeEstM = -1f;
        public int terminalWidthPx;
        public int terminalPixels;
        public Vector2 lookahead;   // x forward, y left (m)
        public Vector2 stopPoint;
        public List<Vector2> center = new List<Vector2>();
        public List<Vector2> leftEdge = new List<Vector2>();
        public List<Vector2> rightEdge = new List<Vector2>();
        public List<JunctionInfo> junctions = new List<JunctionInfo>();
        public bool validForPlanning { get { return status == 1 && fitted && metricValid; } }
        public string StatusText
        {
            get
            {
                switch (status)
                {
                    case 1: return "OK";
                    case 2: return "低置信度";
                    case 3: return "未检测到道路";
                    case 4: return "输入无效";
                    case 5: return "感知未就绪";
                    default: return "未知";
                }
            }
        }
    }

    /// <summary>
    /// 320x240 算法相机捕获 → Native 感知；同时维护同视场 4:3 高分辨率显示相机。
    /// 规划器只消费这里解码出的视觉结构，不读取场景真值。
    /// </summary>
    [DefaultExecutionOrder(-30)]
    public class VisionPerception : MonoBehaviour
    {
        public Camera algorithmCamera;
        public Camera displayCamera;
        public VehiclePhysicsController vehicle;
        public float captureHz = 20f; // V2.1: target 20 Hz so measured update rate stays >=15 Hz under frame pacing
        public bool captureEnabled = true;
        public bool occludedForTest = false;

        [NonSerialized] public bool initialized;
        [NonSerialized] public bool initOk;
        [NonSerialized] public string initMessage = "";
        [NonSerialized] public int nativeStructSize = -1;
        [NonSerialized] public int nativeVersion = -1;
        [NonSerialized] public int managedStructSize = -1;
        [NonSerialized] public int captureCount;
        [NonSerialized] public int droppedCaptureFrames;
        [NonSerialized] public int nativeErrorCount;
        [NonSerialized] public float lastProcessTime = -999f;
        [NonSerialized] public float lastCaptureRealtime = -999f;
        [NonSerialized] public float avgLatencyMs;
        [NonSerialized] public PerceptionFrame latest = new PerceptionFrame();
        [NonSerialized] public RenderTexture algRT;
        [NonSerialized] public RenderTexture displayRT;
        [NonSerialized] public Texture2D rawUprightTex; // 320x240 upright RGB24 for UI/freeze export

        private Texture2D readTex;
        private byte[] rawBottomUp;
        private byte[] rawUprightBytes;
        private VnavFrameV2 nativeFrame;
        private float nextCaptureTime;
        private bool hasLatest;
        private long frameSeq;
        [NonSerialized] public int episodeId;
        [NonSerialized] public string configSource = "";
        [NonSerialized] public string configTempPath = "";
        [NonSerialized] public ulong configHash = 0;
        [NonSerialized] public ulong nativeConfigHash = 0;
        [NonSerialized] public bool configCheckOk = false;
        [NonSerialized] public int configCheckCount = 0;
        [NonSerialized] public int configMismatchCount = 0;
        [NonSerialized] public string configCheckMessage = "";
        [NonSerialized] public double[] nativeCalib = new double[12];
        [NonSerialized] public float measuredCameraGroundHeight = -1f;
        [NonSerialized] public float lastProjectionMaxErrorM = -1f;
        // V2.5 diagnostic-only camera sweep (final driving always uses profile field config).
        [NonSerialized] public bool diagOverride = false;
        [NonSerialized] public float diagH = 0.24f, diagPitch = 0f;
        private float latencySumMs;
        private float tempCfgPathAscii = 0f;
        private string tempCfgPath = "";
        private string streamingRoot = "";

        public bool HasLatest { get { return hasLatest; } }
        public float AgeSeconds { get { return hasLatest ? Mathf.Max(0f, Time.time - lastProcessTime) : 999f; } }
        public VnavFrameV2 LatestNative { get { return nativeFrame; } }

        public void plannerReset()
        {
            // V2.3: increment episode and advance seq so no frame captured before this reset can be
            // accepted by the planner; clear latest and any cached texture state as well.
            episodeId++;
            frameSeq++;
            hasLatest = false;
            latest = new PerceptionFrame();
            latest.episode = episodeId;
            latest.seq = (int)frameSeq;
            latest.status = 5;
            latest.stopActive = true;
            lastProcessTime = Time.time;
            nextCaptureTime = Time.time;
            if (readTex != null) readTex.Apply(false, false);
            // V2.2: clear native temporal interpolation/visual queue on reset/teleport so stale frames
            // cannot leak into the next scored segment.
            if (initOk && !string.IsNullOrEmpty(tempCfgPath))
            {
                try { VisionNative.VnavV2_Reset(tempCfgPath); } catch { }
                VerifyNativeConfig("plannerReset");
            }
        }

        /// <summary>V2.5 诊断专用：固定车体/道路/曝光，仅切换相机高度和俯角并同步生成匹配标定配置。</summary>
        public bool ConfigureDiagnosticCamera(float heightM, float pitchDeg)
        {
            try
            {
                var prof = vehicle != null ? vehicle.profile : null;
                if (prof == null) return false;
                diagOverride = true; diagH = heightM; diagPitch = pitchDeg;
                string baseCfg = Path.Combine(streamingRoot, "field.cfg");
                string text = File.ReadAllText(baseCfg);
                var lines = text.Replace("\r\n", "\n").Split('\n');
                var sb = new StringBuilder();
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln.StartsWith("calib.height_m=")) ln = "calib.height_m=" + heightM.ToString("F3", CultureInfo.InvariantCulture);
                    else if (ln.StartsWith("calib.pitch_deg=")) ln = "calib.pitch_deg=" + pitchDeg.ToString("F2", CultureInfo.InvariantCulture);
                    sb.Append(ln); if (i < lines.Length - 1) sb.Append('\n');
                }
                File.WriteAllText(tempCfgPath, sb.ToString(), new UTF8Encoding(false));
                configSource = "diag_h" + heightM.ToString("F2", CultureInfo.InvariantCulture) + "_p" + pitchDeg.ToString("F1", CultureInfo.InvariantCulture);
                int r = VisionNative.VnavV2_Reset(tempCfgPath);
                initOk = r == 1;
                if (algorithmCamera != null)
                    algorithmCamera.transform.localPosition = new Vector3(prof.cameraLocalX, heightM, prof.cameraLocalZ);
                if (displayCamera != null)
                    displayCamera.transform.localPosition = new Vector3(prof.cameraLocalX, heightM, prof.cameraLocalZ);
                foreach (var cam in new[] { algorithmCamera, displayCamera })
                {
                    if (cam == null) continue;
                    cam.transform.localRotation = Quaternion.Euler(pitchDeg, 0f, 0f);
                }
                return initOk && VerifyNativeConfig("diagConfig");
            }
            catch (Exception e)
            {
                Debug.LogError("[VisionPerception] diag camera config failed: " + e.Message);
                return false;
            }
        }

        private static ulong Fnv1a64(byte[] data)
        {
            ulong h = 1469598103934665603UL;
            if (data == null) return 0;
            for (int i = 0; i < data.Length; i++) { h ^= data[i]; h *= 1099511628211UL; }
            return h;
        }

        /// <summary>V2.4: 校验 C++ Config 实际解析到的内外参、哈希与当前车辆档一致，防止两档共用旧配置文件。</summary>
        public bool VerifyNativeConfig(string stage)
        {
            configCheckCount++;
            try
            {
                double[] vals = new double[12];
                ulong nh;
                int rc = VisionNative.VnavV2_GetConfigInfo(vals, vals.Length, out nh);
                nativeCalib = vals;
                nativeConfigHash = nh;
                byte[] bytes = File.Exists(tempCfgPath) ? File.ReadAllBytes(tempCfgPath) : null;
                configHash = Fnv1a64(bytes);
                var prof = vehicle != null ? vehicle.profile : null;
                bool field = prof != null && prof.hasFieldGeometry;
                float wantH = diagOverride ? diagH : (field ? prof.cameraLocalY : 0.55f);
                float wantPitch = diagOverride ? diagPitch : (field ? prof.cameraPitchDeg : 12f);
                bool ok = rc == 1 && nh == configHash && vals[8] == 320.0 && vals[9] == 240.0 &&
                          vals[10] == 1.0 && vals[11] == 1.0 &&
                          Mathf.Abs((float)vals[4] - wantH) <= 1e-4f &&
                          Mathf.Abs((float)vals[5] - wantPitch) <= 1e-4f;
                if (field || diagOverride)
                {
                    // 光心真实局部位置（后轴地面原点系）也必须与配置高度/俯角一致。
                    if (algorithmCamera != null)
                    {
                        Vector3 lp = algorithmCamera.transform.localPosition;
                        ok = ok && Mathf.Abs(lp.y - wantH) <= 1e-3f &&
                             Mathf.Abs(lp.z - prof.cameraLocalZ) <= 1e-3f &&
                             Mathf.Abs(Mathf.DeltaAngle(algorithmCamera.transform.localEulerAngles.x, wantPitch)) <= 0.05f;
                    }
                }
                configCheckOk = ok;
                configCheckMessage = string.Format(CultureInfo.InvariantCulture,
                    "{0}: rc={1} hash={2:X16}/{3:X16} cfgH={4:F4} cfgPitch={5:F4} wantH={6:F4} wantPitch={7:F4} fx={8:F1} fy={9:F1} cx={10:F1} cy={11:F1} size={12}x{13}",
                    stage, rc, configHash, nh, vals[4], vals[5], wantH, wantPitch, vals[0], vals[1], vals[2], vals[3], (int)vals[8], (int)vals[9]);
                if (!ok)
                {
                    configMismatchCount++;
                    Debug.LogError("[VisionPerception] 配置校验失败 " + configCheckMessage);
                }
                else
                {
                    Debug.Log("[VisionPerception] 配置校验通过 " + configCheckMessage);
                }
                return ok;
            }
            catch (Exception e)
            {
                configCheckOk = false; configMismatchCount++;
                configCheckMessage = stage + ": exception " + e.Message;
                Debug.LogError("[VisionPerception] 配置校验异常 " + configCheckMessage);
                return false;
            }
        }

        public void Initialize(string streamingAssetsDir)
        {
            streamingRoot = streamingAssetsDir;
            // Prefab was serialized with the old 15 Hz target; enforce >=20 Hz at runtime.
            if (captureHz < 19.5f) captureHz = 20f;
            if (initialized) return;
            initialized = true;
            try
            {
                managedStructSize = Marshal.SizeOf(typeof(VnavFrameV2));
                nativeStructSize = VisionNative.VnavV2_StructSize();
                nativeVersion = VisionNative.VnavV2_Version();
                var prof = vehicle != null ? vehicle.profile : null;
                bool field = prof != null && prof.hasFieldGeometry;
                configSource = field ? "field.cfg" : "default.cfg";
                string src = Path.Combine(streamingAssetsDir, configSource);
                if (!File.Exists(src))
                {
                    initOk = false;
                    initMessage = "missing profile config: " + src;
                    return;
                }
                string tempDir = Path.Combine(Application.temporaryCachePath, "vnav_v2");
                Directory.CreateDirectory(tempDir);
                tempCfgPath = Path.Combine(tempDir, field ? "patrol_field_v24.cfg" : "patrol_old_v24.cfg");
                File.Copy(src, tempCfgPath, true);
                int r = VisionNative.VnavV2_Reset(tempCfgPath);
                initOk = r == 1 && nativeStructSize == managedStructSize && nativeVersion == 2;
                initMessage = "cfg=" + configSource + " profile=" + (prof != null ? prof.id : "null") + " reset=" + r + " nativeSize=" + nativeStructSize + " managedSize=" + managedStructSize + " ver=" + nativeVersion;
                if (r != 1) initOk = false;
                if (initOk) initOk = VerifyNativeConfig("init");
            }
            catch (Exception e)
            {
                initOk = false;
                initMessage = "native init exception: " + e.GetType().Name + ": " + e.Message;
            }

            CreateRenderTextures();
            nativeFrame = VnavFrameV2.CreateEmpty();
            rawBottomUp = new byte[320 * 240 * 3];
            rawUprightBytes = new byte[320 * 240 * 3];
            readTex = new Texture2D(320, 240, TextureFormat.RGB24, false, false);
            rawUprightTex = new Texture2D(320, 240, TextureFormat.RGB24, false, false);
            rawUprightTex.wrapMode = TextureWrapMode.Clamp;
            if (!initOk) Debug.LogError("[VisionPerception] 初始化失败: " + initMessage);
            else Debug.Log("[VisionPerception] 初始化成功: " + initMessage);
        }

        private void CreateRenderTextures()
        {
            if (algorithmCamera != null && algRT == null)
            {
                algRT = new RenderTexture(320, 240, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                algRT.name = "V2_AlgRT_320x240";
                algRT.antiAliasing = 1;
                algRT.Create();
                algorithmCamera.targetTexture = algRT;
                algorithmCamera.aspect = 4f / 3f;
                algorithmCamera.enabled = false; // manual Render() only (15 Hz); avoids double render
            }
            if (displayCamera != null && displayRT == null)
            {
                displayRT = new RenderTexture(960, 720, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                displayRT.name = "V2_DisplayRT_4x3";
                displayRT.antiAliasing = 4;
                displayRT.Create();
                displayCamera.targetTexture = displayRT;
                displayCamera.aspect = 4f / 3f;
                displayCamera.enabled = true;
            }
        }

        private void Update()
        {
            if (!initialized) return;
            if (!captureEnabled)
            {
                droppedCaptureFrames++;
                return;
            }
            if (Time.time + 1e-5f >= nextCaptureTime)
            {
                CaptureOnce();
                nextCaptureTime = Time.time + 1f / Mathf.Max(1f, captureHz);
            }
        }

        public void ForceCaptureNow()
        {
            if (!initialized) return;
            if (!captureEnabled) { droppedCaptureFrames++; return; }
            CaptureOnce();
        }

        /// <summary>V2.5: 保存当前 320x240 算法输入原始字节（bottom-up），供同帧冻结回放。</summary>
        public byte[] SnapshotRawInput()
        {
            if (rawBottomUp == null) return new byte[0];
            byte[] copy = new byte[rawBottomUp.Length];
            Buffer.BlockCopy(rawBottomUp, 0, copy, 0, rawBottomUp.Length);
            return copy;
        }

        /// <summary>V2.5: 把同一冻结帧按当前已加载配置送入 native，不经过相机/时序。</summary>
        public PerceptionFrame ProcessFrozenRaw(byte[] rawBottomUpBytes, int seq)
        {
            if (!initOk || rawBottomUpBytes == null || rawBottomUpBytes.Length < 320 * 240 * 3) return latest;
            GCHandle pin = GCHandle.Alloc(rawBottomUpBytes, GCHandleType.Pinned);
            int rc;
            try { rc = VisionNative.VnavV2_Process(pin.AddrOfPinnedObject(), 320, 240, (long)(Time.time * 1e9), seq, 0f, 0f, 1, ref nativeFrame); }
            finally { pin.Free(); }
            if (rc < 0) nativeErrorCount++;
            Decode(nativeFrame, seq, episodeId);
            latest.episode = episodeId;
            return latest;
        }

        public void CaptureOnce()
        {
            if (!initialized || algorithmCamera == null) return;
            int captureEpisode = episodeId;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            algRT = algRT != null ? algRT : null;
            if (algRT == null) CreateRenderTextures();
            RenderTexture prev = RenderTexture.active;
            try
            {
                if (occludedForTest)
                {
                    // Simulated lens occlusion: no valid image reaches perception; never let native
                    // classify a uniform dark frame as road. Output an explicit invalid frame.
                    for (int i = 0; i < rawBottomUp.Length; i++) rawBottomUp[i] = (byte)(16 + ((i * 37) & 7));
                    Buffer.BlockCopy(rawBottomUp, 0, rawUprightBytes, 0, rawBottomUp.Length);
                    rawUprightTex.LoadRawTextureData(rawUprightBytes);
                    rawUprightTex.Apply(false, false);
                    PerceptionFrame occ = new PerceptionFrame();
                    occ.episode = episodeId;
                    occ.seq = (int)frameSeq;
                    occ.timestampNs = (long)(Time.time * 1e9);
                    occ.nativeFrameIdx = (int)frameSeq;
                    occ.status = 3;
                    occ.errorCode = -10;
                    occ.confidence = 0f;
                    occ.stopActive = true;
                    occ.metricValid = false;
                    occ.fitted = false;
                    latest = occ;
                    hasLatest = true;
                    frameSeq++;
                    captureCount++;
                    lastProcessTime = Time.time;
                    lastCaptureRealtime = Time.unscaledTime;
                    latest.latencyMs = 0f;
                    return;
                }
                if (initOk)
                {
                    algorithmCamera.Render();
                    RenderTexture.active = algRT;
                    readTex.ReadPixels(new Rect(0, 0, 320, 240), 0, 0, false);
                    readTex.Apply(false, false);
                    byte[] data = readTex.GetRawTextureData();
                    if (data != null) Buffer.BlockCopy(data, 0, rawBottomUp, 0, Mathf.Min(data.Length, rawBottomUp.Length));
                }
                RenderTexture.active = prev;

                // Upright copy for HUD/export. On D3D, Texture2D.GetRawTextureData() rows are already top-down.
                Buffer.BlockCopy(rawBottomUp, 0, rawUprightBytes, 0, Mathf.Min(rawBottomUp.Length, rawUprightBytes.Length));
                rawUprightTex.LoadRawTextureData(rawUprightBytes);
                rawUprightTex.Apply(false, false);

                if (initOk)
                {
                    GCHandle pin = GCHandle.Alloc(rawBottomUp, GCHandleType.Pinned);
                    float wl = vehicle != null ? vehicle.encoderRL.lastWheelSpeed : 0f;
                    float wr = vehicle != null ? vehicle.encoderRR.lastWheelSpeed : 0f;
                    int rc;
                    try
                    {
                        rc = VisionNative.VnavV2_Process(pin.AddrOfPinnedObject(), 320, 240,
                            (long)(Time.time * 1e9), (int)frameSeq, wl, wr, 1, ref nativeFrame); // 1 = raw bytes originate bottom-up (ReadPixels)
                    }
                    finally { pin.Free(); }
                    if (rc < 0) nativeErrorCount++;
                    Decode(nativeFrame, frameSeq, captureEpisode);
                    latest.episode = captureEpisode;
                    DetectTerminalMarker(rawBottomUp, 320, 240, latest);
                }
                else
                {
                    latest = new PerceptionFrame();
                    latest.seq = (int)frameSeq;
                    latest.status = 5;
                    latest.errorCode = -100;
                }
                hasLatest = true;
                frameSeq++;
                captureCount++;
                lastProcessTime = Time.time;
                lastCaptureRealtime = Time.unscaledTime;
            }
            catch (Exception e)
            {
                nativeErrorCount++;
                Debug.LogError("[VisionPerception] capture exception: " + e.Message);
            }
            finally
            {
                RenderTexture.active = prev;
            }
            sw.Stop();
            float ms = (float)sw.Elapsed.TotalMilliseconds;
            latest.latencyMs = ms;
            latencySumMs += ms;
            avgLatencyMs = latencySumMs / Mathf.Max(1, captureCount);
        }

        private static void DetectTerminalMarker(byte[] raw, int w, int h, PerceptionFrame p)
        {
            if (p == null || raw == null) return;
            int minX = w, maxX = -1, minY = h, maxY = -1, count = 0;
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 3;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 3;
                    int r = raw[i], g = raw[i + 1], b = raw[i + 2];
                    if (b > 150 && r < 85 && g < 135 && (b - r) > 75 && (b - g) > 45)
                    {
                        count++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (count < 180) return;
            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            if (bw < 8 || bh < 6) return;
            float aspect = (float)bw / Mathf.Max(1, bh);
            if (aspect < 0.60f || aspect > 2.40f) return;
            float density = (float)count / Mathf.Max(1, bw * bh);
            // Allow posts/edge clipping only if compact; reject sky/terrain blue noise.
            if (density < 0.45f) return;
            // Clipped board: cannot trust apparent width for range; still report detection but invalid range.
            bool clipped = minX <= 0 || maxX >= w - 1 || minY <= 0 || maxY >= h - 1;
            p.terminalDetected = true;
            p.terminalWidthPx = bw;
            p.terminalPixels = count;
            p.terminalRangeEstM = clipped ? -1f : (210f * 0.75f / Mathf.Max(1, bw));
        }

        private void Decode(VnavFrameV2 f, long seq, int episode = 0)
        {
            PerceptionFrame p = new PerceptionFrame();
            p.episode = episode;
            p.seq = (int)seq;
            p.timestampNs = f.timestamp_ns;
            p.nativeFrameIdx = f.frame_idx;
            p.status = f.status;
            p.errorCode = f.error_code;
            p.confidence = f.confidence;
            p.seedScore = f.seed_score;
            p.lateralDev = f.lateral_dev_m;
            p.headingDev = f.heading_dev;
            p.curvature = f.curvature;
            p.widthNear = f.width_near;
            p.maskArea = f.mask_area_m2;
            p.shadowRatio = f.shadow_ratio;
            p.blownRatio = f.blown_ratio;
            p.appearanceFrozen = f.appearance_frozen != 0;
            p.fitted = f.fitted != 0;
            p.metricValid = f.metric_valid != 0;
            p.stopActive = f.stop_active != 0;
            p.lookahead = new Vector2(f.lookahead_x, f.lookahead_y);
            p.stopPoint = new Vector2(f.stop_x, f.stop_y);
            int cn = Mathf.Clamp(f.center_n, 0, f.center_x != null ? f.center_x.Length : 0);
            for (int i = 0; i < cn; i++) p.center.Add(new Vector2(f.center_x[i], f.center_y[i]));
            int ln = Mathf.Clamp(f.left_n, 0, f.left_x != null ? f.left_x.Length : 0);
            for (int i = 0; i < ln; i++) p.leftEdge.Add(new Vector2(f.left_x[i], f.left_y[i]));
            int rn = Mathf.Clamp(f.right_n, 0, f.right_x != null ? f.right_x.Length : 0);
            for (int i = 0; i < rn; i++) p.rightEdge.Add(new Vector2(f.right_x[i], f.right_y[i]));
            int jn = Mathf.Clamp(f.junction_n, 0, 8);
            for (int i = 0; i < jn; i++)
            {
                p.junctions.Add(new JunctionInfo
                {
                    index = i,
                    type = f.JuncType(i),
                    state = f.JuncState(i),
                    xStart = f.junc_x_start[i], xEnd = f.junc_x_end[i],
                    extL = f.junc_ext_l[i], extR = f.junc_ext_r[i],
                    depth = f.junc_depth[i], conf = f.junc_conf[i],
                    hasL = f.junc_has_l[i] != 0, hasR = f.junc_has_r[i] != 0,
                    forward = f.junc_forward[i] != 0, rejected = f.junc_rejected[i] != 0,
                    exitMask = f.junc_exit_mask[i]
                });
            }
            latest = p;
            PopulateDiag(p);
        }

        private void PopulateDiag(PerceptionFrame p)
        {
            if (p == null) return;
            try
            {
                double[] dv = new double[24];
                VisionNative.VnavV2_GetLastDiag(dv, dv.Length);
                p.diagSegQuality = dv[1]; p.diagFitQ = dv[2]; p.diagVfFactor = dv[3];
                p.diagValidFrac = dv[4]; p.diagRms = dv[5];
                p.diagVcnt = (int)Math.Round(dv[6]); p.diagVtot = (int)Math.Round(dv[7]);
                p.diagRidx = (int)Math.Round(dv[8]); p.diagRows = (int)Math.Round(dv[9]);
                p.diagCValid = (int)Math.Round(dv[10]); p.diagRawValid = (int)Math.Round(dv[11]);
                p.diagFrozen = dv[14] > 0.5; p.diagWidthNear = dv[15];
                p.diagSegRawQuality = dv[16]; p.diagFitted = dv[17] > 0.5; p.diagSpanOk = dv[18] > 0.5;
                p.diagRowsVisible = (int)Math.Round(dv[19]);
                p.diagVcntVisibleMask = (int)Math.Round(dv[20]);
                p.diagVtotVisibleMask = (int)Math.Round(dv[21]);
                p.diagMinVisibleX = dv[22]; p.diagMaxVisibleX = dv[23];
                int cap = 256;
                float[] xs = new float[cap], ls = new float[cap], rs = new float[cap], vf = new float[cap];
                int[] fl = new int[cap];
                int n = VisionNative.VnavV2_GetRowDiag(xs, ls, rs, vf, fl, cap);
                if (n > 0)
                {
                    p.rowX = new float[n]; p.rowL = new float[n]; p.rowR = new float[n]; p.rowValidColFrac = new float[n]; p.rowFlags = new int[n];
                    Array.Copy(xs, p.rowX, n); Array.Copy(ls, p.rowL, n); Array.Copy(rs, p.rowR, n);
                    Array.Copy(vf, p.rowValidColFrac, n); Array.Copy(fl, p.rowFlags, n);
                }
            }
            catch { }
        }

        /// <summary>直接把 BEV 地面点投影到 320x240 输入像素（左上前向坐标）。</summary>
        public Vector2 ProjectGroundToInput(float xForward, float yLeft)
        {
            float u, v;
            int r = VisionNative.VnavV2_ProjectGround(xForward, yLeft, out u, out v);
            if (r == 0) return new Vector2(-9999f, -9999f);
            return new Vector2(u, v);
        }

        /// <summary>平地重投影自检：Native 公式 vs Unity 显示相机 WorldToViewport，单位：320x240 输入像素。</summary>
        public float RunProjectionSelfTest(string csvPath)
        {
            if (!initialized) Initialize(Application.streamingAssetsPath);
            CreateRenderTextures();
            if (displayCamera == null || vehicle == null) return -1f;
            displayCamera.enabled = true;
            float camLocalZ = displayCamera.transform.localPosition.z;
            float maxErr = 0f, maxErrM = 0f;
            var sb = new StringBuilder();
            sb.AppendLine("x_m,y_left_m,dist_m,native_u,native_v,unity_u,unity_v,error_px,error_m");
            Transform baseT = displayCamera.transform.parent != null ? displayCamera.transform.parent : transform;
            // V2.4: independent ground clearance check: raycast down from actual camera world position, skipping robot colliders.
            {
                Vector3 cw = displayCamera.transform.position;
                RaycastHit[] hits = Physics.RaycastAll(new Vector3(cw.x, cw.y + 0.02f, cw.z), Vector3.down, 3f);
                float best = 999f;
                for (int h = 0; h < hits.Length; h++)
                {
                    if (hits[h].collider == null) continue;
                    if (hits[h].collider.transform.IsChildOf(vehicle.transform)) continue;
                    best = Mathf.Min(best, hits[h].distance + 0.02f);
                }
                measuredCameraGroundHeight = best < 900f ? best : -1f;
            }
            float[] xs = { 0.6f, 1.0f, 1.5f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f, 8.0f };
            float[] ys = { -1.0f, -0.5f, 0.0f, 0.5f, 1.0f };
            for (int ix = 0; ix < xs.Length; ix++)
            {
                for (int iy = 0; iy < ys.Length; iy++)
                {
                    float x = xs[ix], y = ys[iy];
                    float u, v;
                    int rr = VisionNative.VnavV2_ProjectGround(x, y, out u, out v);
                    Vector3 local = new Vector3(-y, 0f, camLocalZ + x);
                    Vector3 world = baseT.TransformPoint(local);
                    Vector3 vp = displayCamera.WorldToViewportPoint(world);
                    float uu = vp.x * 320f;
                    float vv = (1f - vp.y) * 240f;
                    bool inFront = vp.z > 0f;
                    float err = (!inFront || rr == 0) ? 999f : Mathf.Sqrt((u - uu) * (u - uu) + (v - vv) * (v - vv));
                    float errM = 999f;
                    if (err < 900f)
                    {
                        // Map pixel delta back to metres via native Jacobian at this ground point.
                        float eps = 0.01f;
                        float ux1 = 0, vx1 = 0, ux0 = 0, vx0 = 0, uy1 = 0, vy1 = 0, uy0 = 0, vy0 = 0;
                        bool okJ = VisionNative.VnavV2_ProjectGround(x + eps, y, out ux1, out vx1) != 0 &&
                                   VisionNative.VnavV2_ProjectGround(x - eps, y, out ux0, out vx0) != 0 &&
                                   VisionNative.VnavV2_ProjectGround(x, y + eps, out uy1, out vy1) != 0 &&
                                   VisionNative.VnavV2_ProjectGround(x, y - eps, out uy0, out vy0) != 0;
                        if (okJ)
                        {
                            double a = (ux1 - ux0) / (2 * eps), b = (uy1 - uy0) / (2 * eps);
                            double c = (vx1 - vx0) / (2 * eps), d = (vy1 - vy0) / (2 * eps);
                            double det = a * d - b * c;
                            if (Math.Abs(det) > 1e-9)
                            {
                                double du = u - uu, dv = v - vv;
                                double dx = (d * du - b * dv) / det;
                                double dy = (-c * du + a * dv) / det;
                                errM = (float)Math.Sqrt(dx * dx + dy * dy);
                            }
                        }
                    }
                    if (err < 999f && err > maxErr) maxErr = err;
                    if (errM < 999f && errM > maxErrM) maxErrM = errM;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2:F2},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F4}",
                        x, y, x, u, v, uu, vv, err, errM));
                }
            }
            lastProjectionMaxErrorM = maxErrM < 999f ? maxErrM : -1f;
            if (!string.IsNullOrEmpty(csvPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(csvPath));
                File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(false));
            }
            return maxErr;
        }

        private void OnDestroy()
        {
            if (algorithmCamera != null) algorithmCamera.targetTexture = null;
            if (displayCamera != null) displayCamera.targetTexture = null;
            if (algRT != null) algRT.Release();
            if (displayRT != null) displayRT.Release();
        }
    }
}