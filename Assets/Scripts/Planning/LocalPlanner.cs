using System;
using System.Collections.Generic;
using UnityEngine;

namespace PatrolV2
{
    public class PlannerResult
    {
        public bool valid;
        public bool stop;
        public string stopReason = "";
        public float targetSpeed;
        public float confidence;
        public float visionAge;
        public float lateralDev;
        public int branchTarget; // 0 straight, 1 left, 2 right
        public bool junctionInRange;
        public JunctionInfo activeJunction;
        public bool targetBranchAvailable = true;
        public string branchNote = "";
        public List<Vector2> path = new List<Vector2>();
        public List<float> curvature = new List<float>();
        public List<float> speedLimit = new List<float>();
        public List<float> sAlong = new List<float>();
        public float pathLength;
        public float planLatencyMs;
    }

    /// <summary>
    /// 纯视觉局部规划：只使用 VisionPerception 输出的 BEV 中心/边界/路口候选，不读取地图或真值路线。
    /// 目标分支只根据视觉路口候选选择；不可用或过期时停车。
    /// </summary>
    public class LocalPlanner
    {
        private class TrackedJunction
        {
            public string type;
            public float xStart, xEnd, extL, extR, conf;
            public bool hasL, hasR, forward;
            public int seenCount;
            public int lastSeq;
            public float lastTime;
        }

        private readonly List<TrackedJunction> tracked = new List<TrackedJunction>();
        private int lastProcessedSeq = -1;
        private int lastFrameSeq = -1;
        private float lastVisionTime = -999f;
        // V2.1 bounded branch blind-continuation: after a target branch has been visually
        // confirmed, a sharp 90-degree turn briefly leaves the low camera's FOV. The last
        // vision-only plan is dead-reckoned with wheel speed + yaw rate for at most 2.5 s / 2 m.
        private bool branchLocked;
        private int branchLockedTarget;
        private float branchLockedTime = -999f;
        private List<Vector2> lastGoodPath = new List<Vector2>();
        private bool blindActive;
        private float blindStartTime;
        private float blindDist;
        private List<Vector2> blindPath = new List<Vector2>();
        // V2.1 explicit low-confidence crawl budget (status==2 only):
        // max 6.0 s AND max 2.0 m cumulative (target speed <= 0.30 m/s), reset only after >=1.0 s of continuous OK frames.
        private float lowConfElapsed;
        private float lowConfDist;
        private float okSince = -1f;

        public void Reset()
        {
            tracked.Clear();
            lastProcessedSeq = -1;
            lastFrameSeq = -1;
            lastVisionTime = -999f;
            branchLocked = false;
            branchLockedTarget = 0;
            branchLockedTime = -999f;
            lastGoodPath.Clear();
            blindActive = false;
            blindStartTime = 0f;
            blindDist = 0f;
            blindPath.Clear();
            lowConfElapsed = 0f;
            lowConfDist = 0f;
            okSince = -1f;
        }

        public PlannerResult Build(PerceptionFrame frame, float ageSeconds, float currentSpeed,
            int targetBranch, float cruiseSpeed, VehicleProfile profile, out float planLatencyMs, float yawRate = 0f)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = new PlannerResult();
            res.branchTarget = targetBranch;
            if (targetBranch == 0 || targetBranch != branchLockedTarget) { branchLocked = false; blindActive = false; }
            res.confidence = frame != null ? frame.confidence : 0f;
            res.visionAge = ageSeconds;
            res.lateralDev = frame != null ? frame.lateralDev : 0f;
            res.pathLength = 0f;

            if (frame == null || !HasNewFrame(frame, ageSeconds))
            {
                if (frame == null || ageSeconds > 0.30f)
                {
                    res.valid = false;
                    res.stop = true;
                    res.stopReason = "视觉数据过期/掉帧 (" + ageSeconds.ToString("F2") + " s)";
                    res.targetSpeed = 0f;
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    blindActive = false;
                    return res;
                }
            }
            UpdateTracker(frame);
            AdvanceTrackedJunctions(currentSpeed, frame.seq);

            // V2.1: status==2 (LOW_CONF) is a perception-fault state, never a licence to crawl.
            // The only exception is the bounded, target-branch blind continuation declared above.
            bool statusOk = frame.status == 1 && frame.fitted && frame.metricValid && frame.confidence >= 0.30f;
            if (statusOk)
            {
                if (okSince < 0f) okSince = Time.time;
                if (Time.time - okSince >= 1.0f) { lowConfElapsed = 0f; lowConfDist = 0f; }
            }
            else okSince = -1f;
            bool lowConfCrawl = false;
            if (!statusOk)
            {
                if (TryContinueBranchBlind(frame, currentSpeed, targetBranch, cruiseSpeed, profile, yawRate, res))
                {
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    return res;
                }
                // Bounded low-confidence crawl: only status==2 with valid fit/calibration,
                // and only while BOTH the 6.0 s and 2.0 m budgets are unspent. It never
                // applies to status==3, stale/occluded frames, confidence<0.25 or invalid fit.
                bool lowConfEligible = frame.status == 2 && frame.fitted && frame.metricValid && frame.confidence >= 0.25f;
                if (lowConfEligible && lowConfElapsed < 6.0f && lowConfDist < 2.0f)
                {
                    float dtL = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    lowConfElapsed += dtL;
                    lowConfDist += Mathf.Abs(currentSpeed) * dtL;
                    lowConfCrawl = true;
                }
                else
                {
                    blindActive = false;
                    res.valid = false;
                    res.stop = true;
                    res.stopReason = frame.status == 2 ? "道路置信度低（慢行预算耗尽或不可拟合）" : (frame.status == 3 ? "未检测到有效道路" : (frame.status != 1 ? "感知状态异常" : "视觉拟合/标定不可用"));
                    res.targetSpeed = 0f;
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    return res;
                }
            }
            if (!lowConfCrawl) blindActive = false;

            // ---- Base path from vision center curve ----
            List<Vector2> basePts = ExtractCenter(frame);
            if (basePts.Count < 3)
            {
                res.valid = false;
                res.stop = true;
                res.stopReason = "道路中心线点数不足";
                res.targetSpeed = 0f;
                res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                planLatencyMs = res.planLatencyMs;
                return res;
            }

            // ---- Stable visual junction candidate ----
            TrackedJunction tj = FindStableJunction(frame);
            JunctionInfo rawJ = FindBestRawCandidate(frame);
            JunctionInfo junc = null;
            if (tj != null)
            {
                junc = new JunctionInfo
                {
                    type = tj.type, state = "candidate", xStart = tj.xStart, xEnd = tj.xEnd,
                    extL = tj.extL, extR = tj.extR, conf = tj.conf, hasL = tj.hasL, hasR = tj.hasR,
                    forward = tj.forward, rejected = false
                };
            }
            res.activeJunction = junc;
            res.junctionInRange = junc != null && junc.xStart <= 6.2f;
            float cruise = Mathf.Clamp(cruiseSpeed, 0.25f, profile.maxSpeed);
            float targetSpeed = cruise;
            if (lowConfCrawl)
            {
                targetSpeed = Mathf.Min(targetSpeed, 0.30f);
                res.branchNote = "低置信度慢行 " + lowConfElapsed.ToString("F2") + "/6.00s " + lowConfDist.ToString("F2") + "/2.00m";
            }

            // Confidence-based gentle slowdown.
            if (frame.confidence < 0.50f) targetSpeed = Mathf.Min(targetSpeed, 0.55f);
            if (junc != null && junc.xStart < 3.8f) targetSpeed = Mathf.Min(targetSpeed, 0.75f);

            bool useBranchArc = false;
            float arcStartX = 0f, arcY0 = 0f;

            if (targetBranch == 1 || targetBranch == 2)
            {
                bool left = targetBranch == 1;
                if (junc != null && junc.xStart <= 6.2f)
                {
                    bool sideAvail = left ? junc.hasL : junc.hasR;
                    if (!sideAvail)
                    {
                        res.targetBranchAvailable = false;
                        res.branchNote = "目标分支不可用：视觉候选无对应出口";
                        if (junc.xStart < 4.6f)
                        {
                            res.stop = true;
                            res.stopReason = res.branchNote;
                            targetSpeed = 0f;
                        }
                        else targetSpeed = Mathf.Min(targetSpeed, 0.45f);
                    }
                    else
                    {
                        res.targetBranchAvailable = true;
                        useBranchArc = true;
                        branchLocked = true;
                        branchLockedTarget = targetBranch;
                        branchLockedTime = Time.time;
                        buildArcParams(basePts, junc, left, frame, out arcStartX, out arcY0);
                        res.branchNote = left ? "视觉确认左分支" : "视觉确认右分支";
                        if (junc.xStart < 4.0f) targetSpeed = Mathf.Min(targetSpeed, 0.55f);
                    }
                }
                else
                {
                    // Target branch requested but no stable visual candidate yet: creep forward & wait.
                    res.targetBranchAvailable = false;
                    res.branchNote = rawJ != null ? "路口候选稳定中..." : "等待视觉路口候选";
                    targetSpeed = Mathf.Min(targetSpeed, 0.42f);
                }
            }

            if (res.stop)
            {
                res.valid = true;
                res.targetSpeed = 0f;
                res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                planLatencyMs = res.planLatencyMs;
                return res;
            }

            List<Vector2> path = useBranchArc
                ? BuildBranchPath(basePts, arcStartX, arcY0, targetBranch == 1, junc, targetSpeed)
                : basePts;

            // ---- Curvature, speed limit, arc-length ----
            int n = path.Count;
            res.path = path;
            res.curvature = new List<float>(n);
            res.speedLimit = new List<float>(n);
            res.sAlong = new List<float>(n);
            float s = 0f;
            res.sAlong.Add(0f);
            for (int i = 1; i < n; i++)
            {
                s += Vector2.Distance(path[i - 1], path[i]);
                res.sAlong.Add(s);
            }
            res.pathLength = s;
            const float latAccel = 0.85f;
            for (int i = 0; i < n; i++)
            {
                float k = CurvatureAt(path, i);
                res.curvature.Add(k);
                float vK = Mathf.Sqrt(latAccel / Mathf.Max(Mathf.Abs(k), 0.03f));
                res.speedLimit.Add(Mathf.Min(cruise, vK));
            }
            // Backward speed propagation with braking decel.
            float decel = 1.1f;
            for (int i = n - 2; i >= 0; i--)
            {
                float ds = Mathf.Max(0.01f, res.sAlong[i + 1] - res.sAlong[i]);
                float vNext = res.speedLimit[i + 1];
                float vAllowed = Mathf.Sqrt(Mathf.Max(0f, vNext * vNext + 2f * decel * ds));
                res.speedLimit[i] = Mathf.Min(res.speedLimit[i], vAllowed);
            }
            // Caps from junction / confidence / stop.
            if (junc != null && junc.xStart < 3.8f)
            {
                for (int i = 0; i < n; i++)
                {
                    float x = path[i].x;
                    if (x > junc.xStart - 0.2f) res.speedLimit[i] = Mathf.Min(res.speedLimit[i], Mathf.Max(targetSpeed, 0.50f));
                }
            }
            if (frame.confidence < 0.50f)
            {
                for (int i = 0; i < n; i++) res.speedLimit[i] = Mathf.Min(res.speedLimit[i], 0.60f);
            }
            targetSpeed = Mathf.Min(targetSpeed, res.speedLimit[Mathf.Min(n - 1, 2)]);
            // Smooth target with current speed to avoid jerk (accel limit 0.9 m/s^2, brake 1.8 m/s^2).
            float dt = 0.05f;
            if (targetSpeed > currentSpeed) targetSpeed = Mathf.Min(targetSpeed, currentSpeed + 0.9f * dt);
            else targetSpeed = Mathf.Max(targetSpeed, currentSpeed - 1.8f * dt);
            // Creep floor: below ~0.15 m/s the wheel-collider drive cannot overcome tyre stiction,
            // which would deadlock the accel-ramp (target keeps resetting to 0.045 * currentSpeed=0).
            if (targetSpeed > 0f) targetSpeed = Mathf.Max(targetSpeed, 0.20f);
            if (lowConfCrawl) targetSpeed = Mathf.Min(targetSpeed, 0.30f);
            res.valid = true;
            res.targetSpeed = Mathf.Clamp(targetSpeed, 0f, profile.maxSpeed);
            if (!lowConfCrawl) lastGoodPath = new List<Vector2>(path);
            if (branchLocked && targetBranch == branchLockedTarget) branchLockedTime = Time.time;
            res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
            planLatencyMs = res.planLatencyMs;
            return res;
        }

        private bool TryContinueBranchBlind(PerceptionFrame frame, float currentSpeed, int targetBranch,
            float cruiseSpeed, VehicleProfile profile, float yawRate, PlannerResult res)
        {
            if (targetBranch != 1 && targetBranch != 2) return false;
            if (!branchLocked || branchLockedTarget != targetBranch) return false;
            if (lastGoodPath == null || lastGoodPath.Count < 3) return false;
            float now = Time.time;
            if (now - branchLockedTime > 3.5f) return false;
            if (currentSpeed < 0.03f || currentSpeed > 1.0f) return false;
            if (!blindActive)
            {
                blindActive = true; blindStartTime = now; blindDist = 0f;
                blindPath = new List<Vector2>(lastGoodPath);
            }
            float dt = Mathf.Max(0.001f, Time.deltaTime);
            float elapsed = now - blindStartTime;
            if (elapsed > 2.5f || blindDist > 2.0f) return false;
            float ds = Mathf.Max(0f, currentSpeed) * dt;
            float dpsi = -yawRate * dt; // positive = left
            float cs = Mathf.Cos(dpsi), sn = Mathf.Sin(dpsi);
            var np = new List<Vector2>(blindPath.Count + 1);
            np.Add(Vector2.zero);
            for (int i = 0; i < blindPath.Count; i++)
            {
                Vector2 p = blindPath[i];
                float rx = p.x - ds, ry = p.y;
                Vector2 q = new Vector2(rx * cs + ry * sn, -rx * sn + ry * cs);
                if (q.x < 0.10f) continue;
                if (Vector2.Distance(np[np.Count - 1], q) > 0.025f) np.Add(q);
            }
            if (np.Count < 3) return false;
            blindPath = np; blindDist += ds;
            int n = blindPath.Count;
            res.path = new List<Vector2>(blindPath);
            res.curvature = new List<float>(n); res.speedLimit = new List<float>(n); res.sAlong = new List<float>(n);
            float sAcc = 0f; res.sAlong.Add(0f);
            for (int i = 1; i < n; i++) { sAcc += Vector2.Distance(blindPath[i - 1], blindPath[i]); res.sAlong.Add(sAcc); }
            res.pathLength = sAcc;
            const float latAccel = 0.85f;
            for (int i = 0; i < n; i++)
            {
                float k = CurvatureAt(blindPath, i);
                res.curvature.Add(k);
                res.speedLimit.Add(Mathf.Min(cruiseSpeed, Mathf.Sqrt(latAccel / Mathf.Max(Mathf.Abs(k), 0.03f))));
            }
            float decel = 1.1f;
            for (int i = n - 2; i >= 0; i--)
            {
                float dsg = Mathf.Max(0.01f, res.sAlong[i + 1] - res.sAlong[i]);
                float vAllowed = Mathf.Sqrt(Mathf.Max(0f, res.speedLimit[i + 1] * res.speedLimit[i + 1] + 2f * decel * dsg));
                res.speedLimit[i] = Mathf.Min(res.speedLimit[i], vAllowed);
            }
            float targetSpeed = Mathf.Min(Mathf.Min(cruiseSpeed, 0.55f), res.speedLimit[Mathf.Min(n - 1, 2)]);
            targetSpeed = Mathf.Max(targetSpeed, currentSpeed - 1.6f * dt);
            if (targetSpeed < 0.20f && elapsed < 2.2f) targetSpeed = 0.20f;
            res.valid = true; res.stop = false; res.stopReason = "";
            res.targetSpeed = Mathf.Clamp(targetSpeed, 0f, profile.maxSpeed);
            res.branchTarget = targetBranch;
            res.targetBranchAvailable = true;
            res.branchNote = "视觉暂失：已确认支路轨迹盲行 " + elapsed.ToString("F1") + "s/" + blindDist.ToString("F2") + "m";
            res.confidence = frame != null ? frame.confidence : 0f;
            res.visionAge = 0f;
            res.lateralDev = frame != null ? frame.lateralDev : 0f;
            res.junctionInRange = false; res.activeJunction = null;
            return true;
        }

        private bool HasNewFrame(PerceptionFrame frame, float age)
        {
            if (lastFrameSeq == frame.seq) return false;
            lastFrameSeq = frame.seq;
            return true;
        }

        private void UpdateTracker(PerceptionFrame frame)
        {
            if (lastProcessedSeq == frame.seq) return;
            lastProcessedSeq = frame.seq;
            float now = Time.time;
            for (int i = tracked.Count - 1; i >= 0; i--)
            {
                // A confirmed junction (>=2 consistent visual frames) is latched while the
                // vehicle closes in; near the mouth V1.1 output often turns into a rejected
                // "apron" candidate, so dropping it after 1 s would abort the turn early.
                float ttl = tracked[i].seenCount >= 2 ? 8.0f : 1.0f;
                if (now - tracked[i].lastTime > ttl || tracked[i].xStart < -1.8f) tracked.RemoveAt(i);
            }
            foreach (var j in frame.junctions)
            {
                if (!j.IsCandidate) continue;
                TrackedJunction best = null;
                float bestD = 1.6f;
                foreach (var t in tracked)
                {
                    float d = Mathf.Abs(t.xStart - j.xStart) + Mathf.Abs(t.extL - j.extL) * 0.15f + Mathf.Abs(t.extR - j.extR) * 0.15f;
                    if (d < bestD) { bestD = d; best = t; }
                }
                if (best == null)
                {
                    tracked.Add(new TrackedJunction
                    {
                        type = j.type, xStart = j.xStart, xEnd = j.xEnd, extL = j.extL, extR = j.extR,
                        hasL = j.hasL, hasR = j.hasR, forward = j.forward, conf = j.conf, seenCount = 1,
                        lastSeq = frame.seq, lastTime = now
                    });
                }
                else
                {
                    best.type = j.type; best.xStart = Mathf.Lerp(best.xStart, j.xStart, 0.5f);
                    best.xEnd = j.xEnd; best.extL = Mathf.Lerp(best.extL, j.extL, 0.5f);
                    best.extR = Mathf.Lerp(best.extR, j.extR, 0.5f);
                    best.hasL = best.hasL || j.hasL; best.hasR = best.hasR || j.hasR;
                    best.forward = j.forward; best.conf = Mathf.Max(best.conf, j.conf);
                    best.seenCount++; best.lastSeq = frame.seq; best.lastTime = now;
                }
            }
        }

        // Dead-reckon a latched (not re-observed this frame) junction in the ego frame so
        // its xStart decreases as the vehicle approaches the mouth.
        private void AdvanceTrackedJunctions(float currentSpeed, int frameSeq)
        {
            float ds = Mathf.Max(0f, currentSpeed) * Time.deltaTime;
            if (ds <= 0f) return;
            foreach (var t in tracked)
            {
                if (t.lastSeq == frameSeq) continue;
                t.xStart -= ds;
                t.xEnd -= ds;
            }
        }

        private TrackedJunction FindStableJunction(PerceptionFrame frame)
        {
            TrackedJunction best = null;
            float bestX = 99f;
            foreach (var t in tracked)
            {
                if (t.seenCount < 2 || t.conf < 0.40f) continue;
                if (t.xStart < -1.6f || t.xStart > 6.2f) continue;
                if (t.xStart < bestX) { bestX = t.xStart; best = t; }
            }
            return best;
        }

        private JunctionInfo FindBestRawCandidate(PerceptionFrame frame)
        {
            JunctionInfo best = null;
            foreach (var j in frame.junctions)
            {
                if (!j.IsCandidate) continue;
                if (best == null || j.xStart < best.xStart) best = j;
            }
            return best;
        }

        private List<Vector2> ExtractCenter(PerceptionFrame frame)
        {
            var raw = new List<Vector2>();
            float prevX = -1f;
            foreach (var p in frame.center)
            {
                if (!IsFinite(p.x) || !IsFinite(p.y)) continue;
                if (p.x < 0.45f || p.x > 6.6f) continue;
                if (p.x <= prevX + 1e-4f) continue;
                if (Mathf.Abs(p.y) > 3.5f) continue;
                raw.Add(p);
                prevX = p.x;
            }
            if (raw.Count < 2) return raw;
            // Light 3-point smoothing to remove pixel stepping.
            var sm = new List<Vector2>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                Vector2 sum = raw[i]; int cnt = 1;
                if (i > 0) { sum += raw[i - 1]; cnt++; }
                if (i + 1 < raw.Count) { sum += raw[i + 1]; cnt++; }
                sm.Add(sum / cnt);
            }
            var pts = new List<Vector2>();
            pts.Add(Vector2.zero);
            // Smoothly connect origin to the first center point.
            float x0 = sm[0].x;
            if (x0 > 0.25f)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(x0 / 0.25f));
                for (int k = 1; k <= steps; k++)
                {
                    float t = (float)k / steps;
                    pts.Add(new Vector2(sm[0].x * t, sm[0].y * t));
                }
            }
            foreach (var p in sm)
            {
                if (Vector2.Distance(pts[pts.Count - 1], p) > 0.02f) pts.Add(p);
            }
            return pts;
        }

        private float InterpBaseY(List<Vector2> pts, float x)
        {
            if (pts.Count == 0) return 0f;
            if (x <= pts[0].x) return pts[0].y;
            for (int i = 1; i < pts.Count; i++)
            {
                if (x <= pts[i].x)
                {
                    float dx = Mathf.Max(1e-4f, pts[i].x - pts[i - 1].x);
                    float t = Mathf.Clamp01((x - pts[i - 1].x) / dx);
                    return Mathf.Lerp(pts[i - 1].y, pts[i].y, t);
                }
            }
            return pts[pts.Count - 1].y;
        }

        private void buildArcParams(List<Vector2> basePts, JunctionInfo junc, bool left, PerceptionFrame frame,
            out float x0, out float y0)
        {
            x0 = Mathf.Clamp(junc.xStart - 0.35f, 0.15f, 4.1f);
            y0 = InterpBaseY(basePts, x0);
        }

        private List<Vector2> BuildBranchPath(List<Vector2> basePts, float x0, float y0, bool left,
            JunctionInfo junc, float capSpeed)
        {
            var pts = new List<Vector2>();
            // Base path before arc start.
            foreach (var p in basePts)
            {
                if (p.x < x0) pts.Add(p);
                else break;
            }
            if (pts.Count == 0) pts.Add(Vector2.zero);
            // Heading at arc start from base curve tangent.
            float tangentX = 1f, tangentY = 0f;
            Vector2 ahead = new Vector2(x0 + 0.4f, InterpBaseY(basePts, x0 + 0.4f));
            Vector2 here = new Vector2(x0, y0);
            Vector2 tan = ahead - here;
            if (tan.sqrMagnitude > 1e-4f) { tan.Normalize(); tangentX = tan.x; tangentY = tan.y; }
            float heading = Mathf.Atan2(tangentY, tangentX);
            float side = left ? 1f : -1f;
            float ext = left ? junc.extL : junc.extR;
            float edgeY = 1.3f;
            if (left && basePts.Count > 0) edgeY = Mathf.Max(1.0f, 0.5f * frameHalfWidth(basePts, x0, y0));
            float targetY = Mathf.Clamp((left ? Mathf.Abs(edgeY) : -Mathf.Abs(edgeY)) + side * 0.5f * Mathf.Max(ext, 2.0f), left ? 1.6f : -3.6f, left ? 3.6f : -1.6f);
            float lateralNeeded = Mathf.Abs(targetY - y0);
            float R = Mathf.Clamp(lateralNeeded, 1.55f, 2.6f);
            float arcLen = Mathf.PI * 0.5f * R;
            float curSpeedCap = Mathf.Min(capSpeed, 0.58f);

            // Start point exactly at x0 along base line.
            Vector2 pos = new Vector2(x0, y0);
            if (pts.Count == 0 || Vector2.Distance(pts[pts.Count - 1], pos) > 0.03f) pts.Add(pos);
            pos = pts[pts.Count - 1];

            float ds = 0.12f;
            float travelled = 0f;
            // Circular arc (90 degrees) integrated kinematically.
            while (travelled < arcLen)
            {
                float step = Mathf.Min(ds, arcLen - travelled);
                float k = side / R;
                float hMid = heading + 0.5f * k * step;
                pos += new Vector2(Mathf.Cos(hMid), Mathf.Sin(hMid)) * step;
                heading += k * step;
                travelled += step;
                if (pos.x > 0.05f && Vector2.Distance(Vector2.zero, pos) <= 6.55f)
                {
                    if (pts.Count == 0 || Vector2.Distance(pts[pts.Count - 1], pos) > 0.04f)
                    {
                        pts.Add(pos);
                        if (pos.y > 4.2f || pos.y < -4.2f) break;
                    }
                }
            }
            // Straight continuation into the branch to the preview horizon.
            float maxLen = 6.55f;
            while (Vector2.Distance(Vector2.zero, pos) < maxLen)
            {
                pos += new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * ds;
                if (Vector2.Distance(Vector2.zero, pos) > maxLen) break;
                if (Mathf.Abs(pos.y) > 4.2f) break;
                if (pts.Count == 0 || Vector2.Distance(pts[pts.Count - 1], pos) > 0.04f) pts.Add(pos);
                if (pos.x < -0.5f) break;
            }
            return pts;
        }

        private static float frameHalfWidth(List<Vector2> basePts, float x, float y0)
        {
            // Heuristic nominal lane half-width when raw edge samples are unavailable.
            return 2.6f;
        }

        private static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }

        public static float CurvatureAt(List<Vector2> path, int i)
        {
            if (path.Count < 3) return 0f;
            int a = Mathf.Max(0, i - 1), b = i, c = Mathf.Min(path.Count - 1, i + 1);
            if (a == b) { a = 0; b = 1; c = Mathf.Min(2, path.Count - 1); }
            if (b == c) { c = path.Count - 1; b = path.Count - 2; a = Mathf.Max(0, b - 1); }
            Vector2 A = path[a], B = path[b], C = path[c];
            float ab = Vector2.Distance(A, B);
            float bc = Vector2.Distance(B, C);
            float ca = Vector2.Distance(C, A);
            if (ab < 1e-4f || bc < 1e-4f || ca < 1e-4f) return 0f;
            float cross = (B.x - A.x) * (C.y - A.y) - (B.y - A.y) * (C.x - A.x);
            float k = 2f * cross / (ab * bc * ca);
            return Mathf.Clamp(k, -1.2f, 1.2f);
        }
    }

    public class PurePursuitController
    {
        public float lookaheadUsed;
        public Vector2 lookaheadPoint;
        public float lastSteerCommandRad;

        public void Reset()
        {
            lookaheadUsed = 0f;
            lookaheadPoint = Vector2.zero;
            lastSteerCommandRad = 0f;
        }

        public float Compute(PlannerResult plan, float currentSpeed, VehicleProfile profile)
        {
            if (plan == null || !plan.valid || plan.stop || plan.path == null || plan.path.Count < 2)
            {
                lastSteerCommandRad = 0f;
                return 0f;
            }
            float ld = Mathf.Clamp(0.85f + 0.55f * Mathf.Max(0f, currentSpeed), 0.95f, 1.75f);
            if (plan.junctionInRange || plan.branchTarget != 0) ld = Mathf.Min(ld, 1.35f);
            float accum = 0f;
            Vector2 target = plan.path[plan.path.Count - 1];
            for (int i = 1; i < plan.path.Count; i++)
            {
                float seg = Vector2.Distance(plan.path[i - 1], plan.path[i]);
                if (accum + seg >= ld && seg > 1e-5f)
                {
                    float t = (ld - accum) / seg;
                    target = Vector2.Lerp(plan.path[i - 1], plan.path[i], t);
                    break;
                }
                accum += seg;
            }
            lookaheadUsed = ld;
            lookaheadPoint = target;
            float dist2 = Mathf.Max(0.01f, target.sqrMagnitude);
            float curvature = 2f * target.y / dist2;
            float delta = Mathf.Atan(profile.wheelbase * curvature);
            float maxEq = VehicleProfiles.EffectiveSteerMaxDeg(profile) * Mathf.Deg2Rad;
            delta = Mathf.Clamp(delta, -maxEq, maxEq);
            lastSteerCommandRad = delta;
            return delta;
        }
    }
}

