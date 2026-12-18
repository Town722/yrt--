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
        public float dbgArcStart=-1f, dbgAnchor=-1f, dbgJuncX=-1f, dbgTurnYaw=0f;
        public bool dbgTurnDone=false;
    }

    /// <summary>
    /// 纯视觉局部规划：只使用 VisionPerception 输出的 BEV 中心/边界/路口候选，不读取地图或真值路线。
    /// 目标分支只根据视觉路口候选选择；不可用或过期时停车。
    /// </summary>
    public class LocalPlanner
    {
        // V2.5: single admission predicate shared by planner normal driving and fault-test injection gate.
        public static bool IsStatusOk(PerceptionFrame frame)
        {
            return frame != null && frame.status == 1 && frame.fitted && frame.metricValid && frame.confidence >= 0.30f;
        }

        // V2.5: real injection admission gate used by TestHarness. Reuses planner criteria; returns
        // a concrete rejection reason instead of timeout-based self-declared pass.
        public static bool EvaluateInjectionGate(PerceptionFrame frame, float ageSeconds, float absSpeed,
            bool planValid, bool planStop, out string reason)
        {
            if (!planValid) { reason = "plan_invalid"; return false; }
            if (planStop) { reason = "plan_stop_requested"; return false; }
            if (frame == null) { reason = "no_frame"; return false; }
            if (ageSeconds > 0.30f) { reason = "stale_frame_age_" + ageSeconds.ToString("F2"); return false; }
            if (frame.status == 2)
            {
                bool lowEligible = frame.fitted && frame.metricValid && frame.confidence >= 0.25f;
                reason = lowEligible ? "status2_low_confidence_crawl" : "status2_invalid_fit_or_conf";
                return false;
            }
            if (frame.status != 1) { reason = "status_" + frame.status; return false; }
            if (!frame.fitted) { reason = "not_fitted"; return false; }
            if (!frame.metricValid) { reason = "metric_invalid"; return false; }
            if (frame.confidence < 0.30f) { reason = "confidence_below_0.30"; return false; }
            if (absSpeed <= 0.20f) { reason = "speed_not_above_0.2"; return false; }
            reason = "ok";
            return true;
        }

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
        // V2.2: lock the branch turn arc to odometry once the visual junction is confirmed.
        // Rebuilding the arc every frame from a noisy/lost junction estimate made the car
        // re-plan late and steer back onto the main road when the candidate flickered.
        private bool branchArcActive;
        private float branchAnchorDist = 0.15f;
        private float branchArcY0;
        private float branchArcTravel;
        private float lastAnchorTime;
        private JunctionInfo lockedJunc;
        private bool branchTurnDone;
        private float branchTurnYaw;
        // V2.5-fix: a few bridged/held frames must not reset the physical blind-execution clock.
        // The session is cleared only by sustained real vision recovery, turn completion, reset,
        // target change, or a new branch lock.
        private float branchBlindSessionStart = -1f;
        private float branchBlindSessionDist;
        private float branchNoRawVisionSince = -1f;
        private List<Vector2> lastGoodPath = new List<Vector2>();
        private bool blindActive;
        private float branchSearchTime, branchSearchDist;
        private float branchPreTravel; private int branchPreTarget; private float branchLockLat;
        // V2.5 branch diagnostics/ablation switches (defaults preserve V2.4 behaviour unless noted).
        private static string ResolveProfileId()
        {
            string p = Environment.GetEnvironmentVariable("PATROL_PROFILE");
            if (string.IsNullOrEmpty(p))
            {
                string[] a = Environment.GetCommandLineArgs();
                for (int i = 0; i + 1 < a.Length; i++) if (a[i] == "-profile") { p = a[i + 1]; break; }
            }
            if (string.IsNullOrEmpty(p))
            {
                string[] a = Environment.GetCommandLineArgs();
                for (int i = 0; i < a.Length; i++)
                    if (a[i].StartsWith("-profile=")) { p = a[i].Substring(9); break; }
            }
            return p ?? "";
        }
        private static readonly bool IsFieldCameraProfile = ResolveProfileId().IndexOf("FIELD", StringComparison.OrdinalIgnoreCase) >= 0;
        // Geometry-only branch parameters calibrated per camera profile (not perception thresholds):
        // the high-mounted legacy camera (0.55 m/12 deg) estimates the side-road mouth ~1 m closer
        // at its lock distance, so its arc start needs the corresponding longitudinal compensation.
        private static readonly float BranchAnchorOffset = EnvFloat("PATROL_BRANCH_AOFF", -0.40f);
        private static readonly float BranchAnchorOffsetLeft = EnvFloat("PATROL_BRANCH_AOFF_L", IsFieldCameraProfile ? 0.35f : 1.30f);
        private static readonly float BranchAnchorMax = EnvFloat("PATROL_BRANCH_AMAX", IsFieldCameraProfile ? 4.1f : 6.1f);
        private static readonly float BranchLatComp = EnvFloat("PATROL_BRANCH_KD", 0f);
        private static readonly bool BranchTrackRecent = EnvInt("PATROL_BRANCH_RECENT", 0) != 0;
        private static readonly bool BranchLeftMid = EnvInt("PATROL_BRANCH_LMID", 0) != 0;
        private static readonly bool BranchYaw15 = EnvInt("PATROL_BRANCH_YAW15", 0) != 0;
        private static readonly bool BranchRmid = EnvFloat("PATROL_BRANCH_RMID", 1f) > 0.5f;
        private static readonly bool BranchYlineNew = EnvInt("PATROL_BRANCH_YLINE", 1) != 0;
        // V2.5-fix: bounded odometry/yaw arc executor after a target junction is visually locked.
        // It does not add time/distance budget; it only replaces unstable transformed old-path
        // replay with the already latched geometric arc while frames are missing/low-confidence.
        private static readonly bool BranchYawExecutor = EnvInt("PATROL_BRANCH_YAW_EXEC", 1) != 0;
        private static float EnvFloat(string k, float d) { float v; return float.TryParse(Environment.GetEnvironmentVariable(k), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }
        private static int EnvInt(string k, int d) { int v; return int.TryParse(Environment.GetEnvironmentVariable(k), out v) ? v : d; }
        private float blindStartTime;
        private bool blindExhausted;
        private float blindNoVisionSince = -1f;
        private float blindDist;
        private List<Vector2> blindPath = new List<Vector2>();
        // V2.1 explicit low-confidence crawl budget (status==2 only):
        // max 6.0 s AND max 2.0 m cumulative (target speed <= 0.30 m/s), reset only after >=1.0 s of continuous OK frames.
        private float lowConfElapsed;
        private float lowConfDist;
        private float okSince = -1f;
        private PerceptionFrame lastHealthyFrame;
        private float lastHealthyTime = -999f;
        [System.NonSerialized] public bool temporalHoldActive;
        [System.NonSerialized] public float temporalHoldSeconds;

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
            blindActive = false; branchSearchTime = 0f; branchSearchDist = 0f;
            blindStartTime = 0f; blindExhausted = false; blindNoVisionSince = -1f;
            blindDist = 0f;
            blindPath.Clear();
            branchArcActive = false;
            branchArcY0 = 0f;
            branchArcTravel = 0f;
            lockedJunc = null;
            branchTurnDone = false;
            branchTurnYaw = 0f; branchArcTravel = 0f;
            branchBlindSessionStart = -1f;
            branchBlindSessionDist = 0f;
            branchNoRawVisionSince = -1f;
            branchAnchorDist = 0.15f;
            lowConfElapsed = 0f;
            lowConfDist = 0f;
            okSince = -1f;
            lastHealthyFrame = null;
            lastHealthyTime = -999f;
            temporalHoldActive = false;
            temporalHoldSeconds = 0f;
        }

        public PlannerResult Build(PerceptionFrame frame, float ageSeconds, float currentSpeed,
            int targetBranch, float cruiseSpeed, VehicleProfile profile, out float planLatencyMs, float yawRate = 0f)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = new PlannerResult();
            res.branchTarget = targetBranch;
            if (targetBranch == 0 || targetBranch != branchLockedTarget) { branchLocked = false; blindActive = false; blindExhausted = false; blindNoVisionSince = -1f; branchNoRawVisionSince = -1f; branchBlindSessionStart = -1f; branchBlindSessionDist = 0f; branchArcActive = false; branchArcTravel = 0f; lockedJunc = null; branchTurnDone = false; branchTurnYaw = 0f; branchArcTravel = 0f; if (targetBranch == 0) { branchSearchTime = 0f; branchSearchDist = 0f; branchPreTravel = 0f; branchPreTarget = 0; branchLockLat = 0f; } }
            if (targetBranch != 0 && branchPreTarget != targetBranch) { branchPreTarget = targetBranch; branchPreTravel = 0f; }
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
                    blindActive = false; branchSearchTime = 0f; branchSearchDist = 0f;
                    return res;
                }
            }
            temporalHoldActive = false;
            temporalHoldSeconds = 0f;
            bool rawStatusOk = IsStatusOk(frame);
            if (rawStatusOk)
            {
                lastHealthyFrame = frame;
                lastHealthyTime = Time.time;
            }
            else if (lastHealthyFrame != null && currentSpeed > 0.10f && frame.status != 4 && frame.status != 5
                     && Time.time - lastHealthyTime <= 0.105f)
            {
                // Bounded 0.1 s temporal bridging over a single transient low-confidence/no-road frame.
                // Native thresholds and the 0.30 planner confidence gate are unchanged; if bad
                // frames persist beyond 0.1 s (or the vehicle is slow/stopped) normal stop logic runs.
                temporalHoldActive = true;
                temporalHoldSeconds = Time.time - lastHealthyTime;
                frame = lastHealthyFrame;
            }
            else if (!rawStatusOk)
            {
                lastHealthyFrame = null;
            }
            // Fault timing must use the real incoming frame, not the 0.1 s temporal bridge.
            if ((targetBranch == 1 || targetBranch == 2) && branchLocked && !rawStatusOk)
            {
                if (branchNoRawVisionSince < 0f) branchNoRawVisionSince = Time.time;
            }
            else if (rawStatusOk)
            {
                branchNoRawVisionSince = -1f;
            }
            UpdateTracker(frame);
            AdvanceTrackedJunctions(currentSpeed, frame.seq);
            if ((targetBranch == 1 || targetBranch == 2) && !branchLocked) branchPreTravel += Mathf.Abs(currentSpeed) * Mathf.Clamp(Time.deltaTime, 0f, 0.1f);
            if ((targetBranch == 1 || targetBranch == 2) && !branchLocked && branchPreTravel < 0.02f && Mathf.Abs(currentSpeed) < 0.05f) tracked.Clear();
            if (branchLocked && lockedJunc != null && targetBranch == branchLockedTarget && !branchArcActive)
            {
                float dtP = Mathf.Clamp(Time.time - lastAnchorTime, 0f, 0.10f);
                lockedJunc.xStart = Mathf.Max(0.05f, lockedJunc.xStart - Mathf.Abs(currentSpeed) * dtP);
                lastAnchorTime = Time.time;
            }
            if (branchArcActive && branchLocked && targetBranch == branchLockedTarget)
            {
                float dtA = Mathf.Clamp(Time.time - lastAnchorTime, 0f, 0.10f);
                lastAnchorTime = Time.time;
                float arcDs = Mathf.Abs(currentSpeed) * dtA;
                branchAnchorDist = Mathf.Max(0.05f, branchAnchorDist - arcDs);
                branchArcTravel += arcDs;
                if (branchArcActive && Mathf.Abs(currentSpeed) > 0.10f)
                    branchTurnYaw += (targetBranch == 1 ? 1f : -1f) * (-yawRate) * dtA;
            }

            // V2.1: status==2 (LOW_CONF) is a perception-fault state, never a licence to crawl.
            // The only exception is the bounded, target-branch blind continuation declared above.
            bool statusOk = IsStatusOk(frame);
            if (temporalHoldActive)
            {
                res.branchNote = "短时视觉保持 " + temporalHoldSeconds.ToString("F2") + "s";
            }
            if (statusOk)
            {
                // A temporal bridge is still a real perception outage for blind-bookkeeping.
                if (!temporalHoldActive) blindNoVisionSince = -1f;
                if (okSince < 0f) okSince = Time.time;
                if (!temporalHoldActive && Time.time - okSince >= 1.0f)
                {
                    lowConfElapsed = 0f; lowConfDist = 0f; blindExhausted = false;
                    branchBlindSessionStart = -1f; branchBlindSessionDist = 0f;
                }
            }
            else okSince = -1f;
            bool lowConfCrawl = false;
            // V2.2: visible terminal board (pixel-detected marker + range estimate only).
            bool terminalApproach = frame.terminalDetected && frame.terminalRangeEstM > 0f && frame.terminalRangeEstM <= 8.0f;
            if (!statusOk)
            {
                if (TryContinueBranchBlind(frame, currentSpeed, targetBranch, cruiseSpeed, profile, yawRate, res))
                {
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    return res;
                }
                // blind budget expiry falls through to the normal bounded low-confidence/stop logic
                if (!branchLocked && TryBranchSearchCreep(frame, currentSpeed, targetBranch, profile, res))
                {
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    return res;
                }
                // Bounded low-confidence crawl: only status==2 with valid fit/calibration,
                // and only while BOTH the 6.0 s and 2.0 m budgets are unspent. It never
                // applies to status==3, stale/occluded frames, confidence<0.25 or invalid fit.
                bool lowConfEligible = frame.status == 2 && frame.fitted && frame.metricValid && frame.confidence >= 0.25f;
                // V2.2: a perceived terminal board (blue board, pure pixel detection + range) may briefly
                // reduce road confidence while approaching it; allow a bounded slow crawl toward the visible
                // marker. This uses only vision outputs (no scene/route truth) and never applies to status3/stale.
                float confBudgetT = terminalApproach ? 30.0f : 6.0f;
                float confBudgetD = terminalApproach ? 9.5f : 2.0f;
                if (lowConfEligible && lowConfElapsed < confBudgetT && lowConfDist < confBudgetD)
                {
                    float dtL = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                    lowConfElapsed += dtL;
                    lowConfDist += Mathf.Abs(currentSpeed) * dtL;
                    lowConfCrawl = true;
                }
                else
                {
                    blindActive = false; branchSearchTime = 0f; branchSearchDist = 0f;
                    res.valid = false;
                    res.stop = true;
                    res.stopReason = frame.status == 2 ? "道路置信度低（慢行预算耗尽或不可拟合）" : (frame.status == 3 ? "未检测到有效道路" : (frame.status != 1 ? "感知状态异常" : "视觉拟合/标定不可用"));
                    res.targetSpeed = 0f;
                    res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                    planLatencyMs = res.planLatencyMs;
                    return res;
                }
            }
            // Do not close/reopen a blind session on a single bridged frame; that reset the
            // 2.5 s/2.0 m budget whenever a flicker was replaced by the last healthy frame.
            if (!lowConfCrawl && !(temporalHoldActive && branchLocked)) blindActive = false;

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
            JunctionInfo rawAny = FindAnyRawJunction(frame);
            res.activeJunction = junc;
            res.junctionInRange = junc != null && junc.xStart <= 6.2f;
            float cruise = Mathf.Clamp(cruiseSpeed, 0.25f, profile.maxSpeed);
            float targetSpeed = cruise;
            if (lowConfCrawl)
            {
                targetSpeed = Mathf.Min(targetSpeed, terminalApproach ? 0.45f : 0.30f);
                res.branchNote = terminalApproach ? "终点标志接近慢行 " + lowConfElapsed.ToString("F2") + "s " + lowConfDist.ToString("F2") + "m" : "低置信度慢行 " + lowConfElapsed.ToString("F2") + "/6.00s " + lowConfDist.ToString("F2") + "/2.00m";
            }

            // Confidence-based gentle slowdown.
            if (frame.confidence < 0.50f) targetSpeed = Mathf.Min(targetSpeed, 0.55f);
            if (junc != null && junc.xStart < 3.8f) targetSpeed = Mathf.Min(targetSpeed, 0.75f);

            bool useBranchArc = false;
            float arcStartX = 0f, arcY0 = 0f;

            res.dbgJuncX = junc != null ? junc.xStart : -1f;
            res.dbgAnchor = branchAnchorDist;
            res.dbgTurnYaw = branchTurnYaw;
            res.dbgTurnDone = branchTurnDone;
            JunctionInfo branchJunc = junc;
            if ((targetBranch == 1 || targetBranch == 2) && !branchTurnDone)
            {
                bool left = targetBranch == 1;
                // When a target branch is requested, a rejected apron candidate that is still
                // clearly detected by the vision stack (state apron, low conf) may be used as
                // a weak branch-latch trigger.  This is vision-only (no scene truth) and lets
                // offset initial positions acquire the branch when the strict candidate gate
                // rejects the apron; missing-side cases still have no matching side flag.
                JunctionInfo branchEv = junc;
                if (branchEv == null && branchPreTravel > 0.30f && currentSpeed > 0.08f && rawAny != null && rawAny.xStart <= 3.05f
                    && rawAny.state == "apron" && (left ? rawAny.hasL : rawAny.hasR) && rawAny.conf >= 0.25f && rawAny.conf <= 0.52f && frame.confidence >= 0.25f
                    && (frame.status == 1 || frame.status == 2))
                {
                    branchEv = rawAny;
                    res.junctionInRange = true;
                    res.activeJunction = branchEv;
                    res.dbgJuncX = branchEv.xStart;
                }
                if ((branchPreTravel > 0.30f || junc != null) && !branchArcActive && !branchLocked && rawAny != null && rawAny.xStart <= 4.6f && !(left ? rawAny.hasL : rawAny.hasR))
                {
                    branchLocked = false; branchLockedTarget = 0; blindActive = false;
                    res.targetBranchAvailable = false;
                    res.branchNote = "目标分支不可用：视觉候选无对应出口";
                    res.dbgJuncX = rawAny.xStart;
                    res.stop = true; res.stopReason = res.branchNote; targetSpeed = 0f;
                }
                bool hasObservedSide = branchEv != null && (left ? branchEv.hasL : branchEv.hasR);
                if (branchEv != null && branchEv.xStart <= 6.2f && hasObservedSide && (branchLocked || branchPreTravel > 0.30f || object.ReferenceEquals(branchEv, junc)))
                {
                    res.targetBranchAvailable = true;
                    if (!branchLocked) branchLockLat = frame.lateralDev;
                    bool useMidpointAnchor = branchEv.hasL && branchEv.hasR && ((BranchRmid && targetBranch == 2 && branchLockLat < -0.015f) || (BranchLeftMid && targetBranch == 1 && branchLockLat < -0.05f));
                    branchLocked = true;
                    branchLockedTarget = targetBranch;
                    branchLockedTime = Time.time;
                    lockedJunc = new JunctionInfo
                    {
                        type = branchEv.type, xStart = useMidpointAnchor ? BranchCenterX(branchEv) : branchEv.xStart, xEnd = branchEv.xEnd,
                        extL = branchEv.extL, extR = branchEv.extR, hasL = branchEv.hasL, hasR = branchEv.hasR,
                        forward = branchEv.forward, conf = branchEv.conf
                    };
                    if (!branchArcActive)
                    {
                        // The long-range junction estimate is biased/useful only as a trigger;
                        // lock the turn anchor once the junction is within ~3.6 m (before the
                        // low camera's natural blackout zone right at the mouth).
                        float lockX = object.ReferenceEquals(branchEv, junc) ? 4.0f : 3.05f;
                        float anchorX = useMidpointAnchor ? BranchCenterX(branchEv) : branchEv.xStart;
                        float latComp = (left && branchLockLat < -0.03f) ? BranchLatComp * (-branchLockLat) : 0f;
                        float anchorVal = anchorX + (left ? BranchAnchorOffsetLeft : BranchAnchorOffset) - latComp;
                        if (anchorX <= lockX)
                        {
                            branchArcActive = true;
                            branchAnchorDist = Mathf.Clamp(anchorVal, 0.05f, BranchAnchorMax);
                            lastAnchorTime = Time.time;
                            branchTurnYaw = 0f; branchArcTravel = 0f;
                        }
                    }
                    if (branchArcActive)
                    {
                        useBranchArc = true;
                        arcStartX = Mathf.Clamp(branchAnchorDist, 0.05f, 4.1f);
                        arcY0 = PredictMainY(basePts, arcStartX);
                        branchArcY0 = arcY0;
                        res.branchNote = left ? "视觉确认左分支" : "视觉确认右分支";
                        if (branchEv.xStart < 4.0f) targetSpeed = Mathf.Min(targetSpeed, 0.55f);
                    }
                    else
                    {
                        useBranchArc = false;
                        res.branchNote = left ? "视觉确认左分支（接近）" : "视觉确认右分支（接近）";
                    }
                }
                else if (branchLocked && branchLockedTarget == targetBranch && lockedJunc != null)
                {
                    if (!branchArcActive && lockedJunc.xStart <= 4.0f)
                    {
                        float latComp = (left && branchLockLat < -0.03f) ? BranchLatComp * (-branchLockLat) : 0f;
                        float anchorVal = lockedJunc.xStart + (left ? BranchAnchorOffsetLeft : BranchAnchorOffset) - latComp;
                        branchArcActive = true;
                        branchAnchorDist = Mathf.Clamp(anchorVal, 0.05f, BranchAnchorMax);
                        lastAnchorTime = Time.time;
                        branchTurnYaw = 0f; branchArcTravel = 0f;
                    }
                    branchJunc = lockedJunc;
                    if (branchArcActive) branchJunc.xStart = Mathf.Clamp(branchAnchorDist, 0.15f, 6.1f);
                    res.targetBranchAvailable = true;
                    res.junctionInRange = true;
                    res.dbgJuncX = branchJunc.xStart;
                    if (branchArcActive)
                    {
                        useBranchArc = true;
                        branchLockedTime = Time.time;
                        arcStartX = Mathf.Clamp(branchAnchorDist, 0.05f, 4.1f);
                        arcY0 = PredictMainY(basePts, arcStartX);
                        branchArcY0 = arcY0;
                        res.branchNote = left ? "视觉确认左分支（锁存）" : "视觉确认右分支（锁存）";
                        if (branchAnchorDist < 4.0f) targetSpeed = Mathf.Min(targetSpeed, 0.55f);
                    }
                    else
                    {
                        useBranchArc = false;
                        res.branchNote = left ? "视觉确认左分支（锁存接近）" : "视觉确认右分支（锁存接近）";
                        targetSpeed = Mathf.Min(targetSpeed, 0.45f);
                    }
                }
                else if (branchEv != null && branchEv.xStart <= 6.2f && (branchLocked || branchPreTravel > 0.30f))
                {
                    // Candidate is present but the requested side is not available.
                    res.targetBranchAvailable = false;
                    res.branchNote = "目标分支不可用：视觉候选无对应出口";
                    if (branchEv.xStart < 4.6f)
                    {
                        res.stop = true;
                        res.stopReason = res.branchNote;
                        targetSpeed = 0f;
                    }
                    else targetSpeed = Mathf.Min(targetSpeed, 0.45f);
                }
                else
                {
                    // Target branch requested but no stable visual candidate yet: creep forward & wait.
                    res.targetBranchAvailable = false;
                    res.branchNote = rawJ != null ? "路口候选稳定中..." : "等待视觉路口候选"; res.dbgJuncX = rawJ != null ? rawJ.xStart : (rawAny != null ? rawAny.xStart : -1f);
                    targetSpeed = Mathf.Min(targetSpeed, 0.42f);
                }
                if (useBranchArc) targetSpeed = Mathf.Min(targetSpeed, branchAnchorDist <= 1.4f ? 0.36f : 0.55f);
                float turnDoneYaw = (targetBranch == 2 && branchLockLat < -0.015f && branchLocked && lockedJunc != null && lockedJunc.hasL && lockedJunc.hasR) ? 1.45f : ((BranchYaw15 && targetBranch == 1 && branchLockLat < -0.05f && branchLocked && lockedJunc != null && lockedJunc.hasL && lockedJunc.hasR) ? 1.45f : 1.10f);
                if (branchArcActive && branchTurnTargetReady(targetBranch) && branchTurnYaw >= turnDoneYaw && statusOk)
                {
                    // Turn complete: hand control back to the vision road centreline so the car follows
                    // the branch's forward curve instead of holding the junction arc forever.
                    branchTurnDone = true;
                    branchArcActive = false;
                    branchLocked = false;
                    blindActive = false; blindExhausted = false; blindNoVisionSince = -1f;
                    branchNoRawVisionSince = -1f; branchBlindSessionStart = -1f; branchBlindSessionDist = 0f;
                    branchSearchTime = 0f; branchSearchDist = 0f;
                    res.activeJunction = null;
                    res.junctionInRange = false;
                    res.branchNote = "支路转弯完成";
                }
            }
            else if (branchTurnDone)
            {
                res.targetBranchAvailable = true;
                res.junctionInRange = false;
                res.activeJunction = null;
            }

            res.dbgArcStart = arcStartX;
            res.dbgAnchor = branchAnchorDist;
            res.dbgTurnYaw = branchTurnYaw;
            res.dbgTurnDone = branchTurnDone;
            if (res.stop)
            {
                res.valid = true;
                res.targetSpeed = 0f;
                res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
                planLatencyMs = res.planLatencyMs;
                return res;
            }

            List<Vector2> path = useBranchArc
                ? BuildBranchPath(basePts, arcStartX, arcY0, targetBranch == 1, branchJunc, targetSpeed)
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
            if (lowConfCrawl) targetSpeed = Mathf.Min(targetSpeed, terminalApproach ? 0.45f : 0.30f);
            res.valid = true;
            res.targetSpeed = Mathf.Clamp(targetSpeed, 0f, profile.maxSpeed);
            if (!lowConfCrawl || branchArcActive) lastGoodPath = new List<Vector2>(path);
            if (branchLocked && targetBranch == branchLockedTarget) branchLockedTime = Time.time;
            res.planLatencyMs = (float)sw.Elapsed.TotalMilliseconds;
            planLatencyMs = res.planLatencyMs;
            return res;
        }

        // Bounded straight creep used only while a target branch is requested but no branch
        // has been latched yet and vision briefly drops out (e.g. low camera blind zone /
        // offset start pose).  Never applies to missing-side junctions, never turns, and is
        // strictly time/distance capped.
        private bool TryBranchSearchCreep(PerceptionFrame frame, float currentSpeed, int targetBranch,
            VehicleProfile profile, PlannerResult res)
        {
            if (targetBranch != 1 && targetBranch != 2) return false;
            if (frame != null && frame.status == 2 && frame.confidence >= 0.25f) { blindNoVisionSince = -1f; return false; }
            if (branchLocked) return false;
            if (currentSpeed > 0.60f) return false;
            if (branchSearchTime > 5.0f || branchSearchDist > 1.2f) return false;
            bool left = targetBranch == 1;
            if (frame != null && frame.junctions != null)
            {
                foreach (var j in frame.junctions)
                {
                    if (j.xStart <= 5.2f && j.xStart >= -0.5f && j.IsCandidate && !(left ? j.hasL : j.hasR))
                        return false; // vision already shows this junction lacks the requested side
                }
            }
            float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
            branchSearchTime += dt;
            branchSearchDist += Mathf.Abs(currentSpeed) * dt;
            var pts = new List<Vector2> { Vector2.zero, new Vector2(0.5f, 0f), new Vector2(1.1f, 0f), new Vector2(1.8f, 0f), new Vector2(2.4f, 0f) };
            int n = pts.Count;
            res.path = pts;
            res.curvature = new List<float>(n); res.speedLimit = new List<float>(n); res.sAlong = new List<float>(n);
            float sAcc = 0f; res.sAlong.Add(0f);
            for (int i = 1; i < n; i++) { sAcc += Vector2.Distance(pts[i - 1], pts[i]); res.sAlong.Add(sAcc); res.curvature.Add(0f); res.speedLimit.Add(0.22f); }
            res.curvature.Add(0f); res.speedLimit.Add(0.22f);
            res.pathLength = sAcc;
            res.valid = true; res.stop = false; res.stopReason = "";
            res.targetSpeed = 0.22f;
            res.branchTarget = targetBranch;
            res.targetBranchAvailable = false;
            res.branchNote = "目标支路搜索缓行 " + branchSearchTime.ToString("F1") + "s/" + branchSearchDist.ToString("F2") + "m";
            res.confidence = frame != null ? frame.confidence : 0f;
            res.visionAge = 0f;
            res.junctionInRange = false; res.activeJunction = null;
            return true;
        }
        private bool TryContinueBranchBlind(PerceptionFrame frame, float currentSpeed, int targetBranch,
            float cruiseSpeed, VehicleProfile profile, float yawRate, PlannerResult res)
        {
            if (targetBranch != 1 && targetBranch != 2) return false;
            if (frame != null && frame.status == 2 && frame.confidence >= 0.25f) { blindNoVisionSince = -1f; return false; }
            if (!branchLocked || branchLockedTarget != targetBranch) return false;
            // Once the bounded session is exhausted it must not restart from a flicker/held frame.
            if (blindExhausted) return false;
            bool odomArcExecutor = BranchYawExecutor && branchArcActive && lockedJunc != null;
            if (!odomArcExecutor && (lastGoodPath == null || lastGoodPath.Count < 3)) return false;
            float now = Time.time;
            if (now - branchLockedTime > 3.5f) return false;
            if (currentSpeed < 0.03f || currentSpeed > 1.0f) return false;
            if (frame != null && frame.status == 3)
            {
                if (blindNoVisionSince < 0f) blindNoVisionSince = now;
                if (now - blindNoVisionSince > 3.40f)
                {
                    res.valid = false; res.stop = true; res.targetSpeed = 0f;
                    res.stopReason = "分支盲行连续无视觉超时"; res.branchNote = "视觉持续缺失：" + (now - blindNoVisionSince).ToString("F1") + "s";
                    return true;
                }
            }
            else blindNoVisionSince = -1f;
            if (!blindActive || branchBlindSessionStart < 0f)
            {
                blindActive = true; blindStartTime = now; blindDist = 0f;
                branchBlindSessionStart = now; branchBlindSessionDist = 0f;
                blindPath = odomArcExecutor
                    ? BuildBranchPath(null, branchAnchorDist, branchArcY0, targetBranch == 1, lockedJunc, cruiseSpeed)
                    : new List<Vector2>(lastGoodPath);
            }
            float dt = Mathf.Max(0.001f, Time.deltaTime);
            float elapsed = now - blindStartTime;
            if (elapsed > 2.5f || blindDist > 2.0f)
            {
                blindExhausted = true; blindActive = false;
                branchBlindSessionStart = -1f;
                return false;
            }
            float ds = Mathf.Max(0f, currentSpeed) * dt;
            if (odomArcExecutor)
            {
                // The junction was visually confirmed and the geometric arc is anchored by wheel
                // odometry/yaw integration in Build(). Regenerate it in the current rear-axle frame;
                // this avoids rotating/stale-transforming an old centreline into steering reversals.
                var arc = BuildBranchPath(null, branchAnchorDist, branchArcY0, targetBranch == 1, lockedJunc, cruiseSpeed);
                if (arc == null || arc.Count < 3) return false;
                blindPath = arc;
            }
            else
            {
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
                blindPath = np;
            }
            blindDist += ds;
            branchBlindSessionDist += ds;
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
            res.branchNote = (odomArcExecutor ? "视觉暂失：IMU/编码器支路弧线执行 " : "视觉暂失：已确认支路轨迹盲行 ")
                + elapsed.ToString("F1") + "s/" + blindDist.ToString("F2") + "m"
                + " yaw=" + branchTurnYaw.ToString("F2") + " arc=" + branchArcTravel.ToString("F2");
            res.dbgAnchor = branchAnchorDist;
            res.dbgArcStart = branchAnchorDist;
            res.dbgTurnYaw = branchTurnYaw;
            res.dbgTurnDone = branchTurnDone;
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
                float ttl = 0.6f;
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
                if (BranchTrackRecent)
                {
                    // V2.5: candidate temporarily dropped by a low-confidence frame but still recent;
                    // AdvanceTrackedJunctions dead-reckons xStart between observations.
                    if (Time.time - t.lastTime > 0.30f) continue;
                }
                else if (t.lastSeq != frame.seq) continue;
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

        private JunctionInfo FindAnyRawJunction(PerceptionFrame frame)
        {
            JunctionInfo best = null;
            foreach (var j in frame.junctions)
            {
                if (j.xStart > 6.2f || j.xStart < -0.5f) continue;
                if (j.state == "apron" || j.state == "candidate" || j.IsCandidate)
                {
                    if (best == null || j.xStart < best.xStart) best = j;
                }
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

        private bool branchTurnTargetReady(int targetBranch) { return branchLocked && branchLockedTarget == targetBranch; }
        // Vision junction xStart/xEnd bracket the side-opening; the perpendicular branch centreline
        // crosses the main path at the midpoint of that opening, not at its near edge.
        private static float BranchCenterX(JunctionInfo j) { return 0.5f * (j.xStart + j.xEnd); }

        private float PredictMainY(List<Vector2> basePts, float x)
        {
            if (basePts == null || basePts.Count < 2) return 0f;
            float maxX = basePts[basePts.Count - 1].x;
            float xa = Mathf.Min(1.2f, x);
            float ya = InterpBaseY(basePts, xa);
            if (x <= xa + 0.05f) return ya;
            float step = Mathf.Min(0.5f, Mathf.Max(0.1f, maxX - xa));
            float yb = InterpBaseY(basePts, xa + step);
            float slope = Mathf.Clamp((yb - ya) / step, -0.22f, 0.22f);
            return ya + slope * (x - xa);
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
            // Deterministic geometric turn anchored by the latched junction estimate only:
            // straight in the car's current heading to the arc start, then a quarter circle
            // of radius R onto the standard perpendicular branch.  The vision centreline is
            // deliberately NOT used through the apron: at the mouth V1.1's centreline is
            // biased by the side-road apron and previously steered the car across the lane
            // before the turn.  y0 is kept on the car origin line (0) for the same reason.
            float side = left ? 1f : -1f;
            float R = left ? 1.22f : 1.12f;
            { string rrEnv = System.Environment.GetEnvironmentVariable("PATROL_BRANCH_R"); if (!string.IsNullOrEmpty(rrEnv) && float.TryParse(rrEnv, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rvEnv) && rvEnv > 0.35f && rvEnv < 2.5f) R = rvEnv; }
            float yLEnv = 0.03f; { string yLs = System.Environment.GetEnvironmentVariable("PATROL_BRANCH_YL"); if (!string.IsNullOrEmpty(yLs)) float.TryParse(yLs, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out yLEnv); }
            float yLine = left ? (BranchYlineNew ? yLEnv : -0.05f) : (branchLockLat < -0.05f ? 0.05f : 0f);
            var pts = new List<Vector2>();
            pts.Add(Vector2.zero);
            float xEndPre = Mathf.Max(0.05f, x0);
            int preSteps = Mathf.Max(1, Mathf.CeilToInt(xEndPre / 0.20f));
            for (int i = 1; i <= preSteps; i++)
                pts.Add(new Vector2(xEndPre * i / preSteps, yLine));

            Vector2 pos = new Vector2(xEndPre, yLine);
            float heading = 0f;
            float arcLen = Mathf.PI * 0.5f * R;
            float ds = 0.10f;
            float travelled = 0f;
            while (travelled < arcLen)
            {
                float step = Mathf.Min(ds, arcLen - travelled);
                float k = side / R;
                float hMid = heading + 0.5f * k * step;
                pos += new Vector2(Mathf.Cos(hMid), Mathf.Sin(hMid)) * step;
                heading += k * step;
                travelled += step;
                if (Vector2.Distance(pts[pts.Count - 1], pos) > 0.03f)
                    pts.Add(pos);
            }
            float maxLen = 6.55f;
            while (Vector2.Distance(Vector2.zero, pos) < maxLen)
            {
                pos += new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * ds;
                if (Vector2.Distance(Vector2.zero, pos) > maxLen) break;
                if (Mathf.Abs(pos.y) > 4.2f) break;
                if (pts.Count == 0 || Vector2.Distance(pts[pts.Count - 1], pos) > 0.03f) pts.Add(pos);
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
            if (plan.branchTarget != 0) { float ldB = 1.35f; string ldBEnv = System.Environment.GetEnvironmentVariable("PATROL_BRANCH_LD"); if (!string.IsNullOrEmpty(ldBEnv)) float.TryParse(ldBEnv, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ldB); ld = Mathf.Min(ld, ldB); }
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


