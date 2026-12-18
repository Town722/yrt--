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
        private float latencySumMs;
        private float tempCfgPathAscii = 0f;
        private string tempCfgPath = "";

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
            if (initOk && !string.IsNullOrEmpty(tempCfgPath)) { try { VisionNative.VnavV2_Reset(tempCfgPath); } catch { } }
        }

        public void Initialize(string streamingAssetsDir)
        {
            // Prefab was serialized with the old 15 Hz target; enforce >=20 Hz at runtime.
            if (captureHz < 19.5f) captureHz = 20f;
            if (initialized) return;
            initialized = true;
            try
            {
                managedStructSize = Marshal.SizeOf(typeof(VnavFrameV2));
                nativeStructSize = VisionNative.VnavV2_StructSize();
                nativeVersion = VisionNative.VnavV2_Version();
                string src = Path.Combine(streamingAssetsDir, "default.cfg");
                string tempDir = Path.Combine(Application.temporaryCachePath, "vnav_v2");
                Directory.CreateDirectory(tempDir);
                tempCfgPath = Path.Combine(tempDir, "patrol_v2.cfg");
                File.Copy(src, tempCfgPath, true);
                int r = VisionNative.VnavV2_Reset(tempCfgPath);
                initOk = r == 1 && nativeStructSize == managedStructSize && nativeVersion == 2;
                initMessage = "reset=" + r + " nativeSize=" + nativeStructSize + " managedSize=" + managedStructSize + " ver=" + nativeVersion;
                if (r != 1) initOk = false;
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
            float maxErr = 0f;
            var sb = new StringBuilder();
            sb.AppendLine("x_m,y_left_m,native_u,native_v,unity_u,unity_v,error_px");
            for (int ix = 1; ix <= 5; ix++)
            {
                for (int iy = -1; iy <= 1; iy++)
                {
                    float x = ix * 1.0f, y = iy * 1.0f;
                    float u, v;
                    int rr = VisionNative.VnavV2_ProjectGround(x, y, out u, out v);
                    Vector3 local = new Vector3(-y, 0f, camLocalZ + x);
                    Transform baseT = displayCamera.transform.parent != null ? displayCamera.transform.parent : transform;
                    Vector3 world = baseT.TransformPoint(local);
                    Vector3 vp = displayCamera.WorldToViewportPoint(world);
                    float uu = vp.x * 320f;
                    float vv = (1f - vp.y) * 240f;
                    float err = rr == 0 ? 999f : Mathf.Sqrt((u - uu) * (u - uu) + (v - vv) * (v - vv));
                    if (err < 999f && err > maxErr) maxErr = err;
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3}",
                        x, y, u, v, uu, vv, err));
                }
            }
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