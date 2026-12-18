using System;
using UnityEngine;

namespace PatrolV2
{
    /// <summary>
    /// 四轮刚性物理车辆：4 个 WheelCollider + 前轮独立阿克曼转向 + 后轮双电机电子差速 + 双后轮正交编码器。
    /// 所有视觉轮姿态（转向角、滚动角、悬挂位移）均来自同一物理轮状态。
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class VehiclePhysicsController : MonoBehaviour
    {
        public const int FL = 0, FR = 1, RL = 2, RR = 3;

        [Header("Profile")]
        public int profileIndex = 2;
        public bool useDefaultDL = true;
        [NonSerialized] public string profileOverrideId = "";

        [Header("References (set by builder; falls back to child lookup)")]
        public WheelCollider[] wheelColliders = new WheelCollider[4];
        public Transform[] knuckles = new Transform[4];
        public Transform[] wheelVisuals = new Transform[4];
        public Transform collisionProxy;
        public Transform bodyVisual;
        public LODGroup lodGroup;

        // Commands (written by Game/TestHarness each fixed step)
        [NonSerialized] public float commandSpeed;
        [NonSerialized] public float commandSteerRad;
        [NonSerialized] public bool emergencyBrake;
        [NonSerialized] public bool driveEnabled = true;

        // Public telemetry
        [NonSerialized] public VehicleProfile profile;
        [NonSerialized] public float steerActualRad;
        [NonSerialized] public float steerLeftRad;
        [NonSerialized] public float steerRightRad;
        [NonSerialized] public float actualSpeed;
        [NonSerialized] public float actualYawRate;
        [NonSerialized] public float targetSpeedLeft;
        [NonSerialized] public float targetSpeedRight;
        [NonSerialized] public float rearRpmLeft;
        [NonSerialized] public float rearRpmRight;
        [NonSerialized] public float motorTorqueLeft;
        [NonSerialized] public float motorTorqueRight;
        [NonSerialized] public float brakeTorqueRear;
        [NonSerialized] public float brakeTorqueFront;
        [NonSerialized] public float airborneOmegaRL;
        [NonSerialized] public float airborneOmegaRR;
        [NonSerialized] public float rollDegFL, rollDegFR, rollDegRL, rollDegRR;
        [NonSerialized] public bool groundedFL, groundedFR, groundedRL, groundedRR;
        [NonSerialized] public float slipRL, slipRR;
        [NonSerialized] public float steerSlewRadPerSec;
        [NonSerialized] public int collisionCount;
        [NonSerialized] public int hardCollisionCount;
        // V2.4: one-step high brake impulse after ResetTo to physically bleed residual WheelCollider internal rpm.
        [NonSerialized] public bool resetWheelLockPending = false;
        [NonSerialized] public float maxCollisionSpeed;
        [NonSerialized] public float lastCollisionTime = -999f;

        [NonSerialized] public WheelEncoderSimulator encoderRL = new WheelEncoderSimulator { name = "RL" };
        [NonSerialized] public WheelEncoderSimulator encoderRR = new WheelEncoderSimulator { name = "RR" };

        private Rigidbody rb;
        private Vector3[] colliderBasePos = new Vector3[4];
        private Vector3[] knuckleRestPos = new Vector3[4];
        private float[] ineffectiveIntegral = new float[4];
        private float[] frictionStiffFwd = new float[4];
        private float[] frictionStiffSide = new float[4];
        private bool testMotorOverride;
        private float overrideLeftTorque, overrideRightTorque;
        private bool initialized;
        private const float WheelInertia = 0.025f;
        private const float KpSpeed = 2.8f;
        private const float KiSpeed = 5.0f;

        public Rigidbody Body { get { return rb; } }
        public bool GroundedRL { get { return groundedRL; } }
        public bool GroundedRR { get { return groundedRR; } }
        public float MaxEquivalentSteerRad
        {
            get { return profile != null ? VehicleProfiles.EffectiveSteerMaxDeg(profile) * Mathf.Deg2Rad : 0.35f; }
        }

        private void Awake()
        {
            rb = GetComponent<Rigidbody>();
        }

        public void EnsureInitialized()
        {
            if (initialized) return;
            if (rb == null) rb = GetComponent<Rigidbody>();
            AutoFindReferences();
            int idx = useDefaultDL ? 2 : Mathf.Clamp(profileIndex, 0, VehicleProfiles.All.Length - 1);
            if (string.IsNullOrEmpty(profileOverrideId))
            {
                string env = Environment.GetEnvironmentVariable("PATROL_PROFILE");
                if (!string.IsNullOrEmpty(env)) profileOverrideId = env;
            }
            if (!string.IsNullOrEmpty(profileOverrideId))
            {
                var forced = VehicleProfiles.Resolve(profileOverrideId);
                for (int i = 0; i < VehicleProfiles.All.Length; i++) if (VehicleProfiles.All[i] == forced) idx = i;
            }
            ApplyProfile(idx);
            initialized = true;
        }

        private void AutoFindReferences()
        {
            string[] tags = { "FL", "FR", "RL", "RR" };
            for (int i = 0; i < 4; i++)
            {
                if (wheelColliders[i] == null)
                {
                    var t = FindDeep(transform, "WheelCollider_" + tags[i]);
                    if (t != null) wheelColliders[i] = t.GetComponent<WheelCollider>();
                }
                if (knuckles[i] == null)
                {
                    var t = FindDeep(transform, "Wheel_" + tags[i] + "_Knuckle");
                    if (t != null) knuckles[i] = t;
                }
                if (wheelVisuals[i] == null)
                {
                    var t = FindDeep(transform, "Wheel_" + tags[i] + "_Visual");
                    if (t != null) wheelVisuals[i] = t;
                }
            }
            if (collisionProxy == null) collisionProxy = transform.Find("CollisionProxy");
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var r = FindDeep(root.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }

        public void ApplyProfile(int idx)
        {
            EnsureRefsOnly();
            idx = Mathf.Clamp(idx, 0, VehicleProfiles.All.Length - 1);
            profileIndex = idx;
            profile = VehicleProfiles.All[idx];
            int cpr = profile.countsPerRev > 0 ? profile.countsPerRev : profile.encoderLines * profile.encoderMultiples * Mathf.RoundToInt(profile.gearRatio);
            if (encoderRL == null) encoderRL = new WheelEncoderSimulator { name = "RL" };
            if (encoderRR == null) encoderRR = new WheelEncoderSimulator { name = "RR" };
            encoderRL.Reset(cpr);
            encoderRR.Reset(cpr);

            rb.mass = profile.mass;
            rb.drag = 0.04f;
            rb.angularDrag = 0.15f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            float comZ = profile.hasFieldGeometry ? profile.wheelbase * 0.5f + 0.015f : 0.02f;
            rb.centerOfMass = new Vector3(0f, profile.hasFieldGeometry ? 0.145f : 0.19f, comZ);
            float massScale = Mathf.Clamp(profile.mass / 24f, 0.45f, 1.2f);
            rb.inertiaTensor = profile.hasFieldGeometry ? new Vector3(0.12f, 0.16f, 0.24f) : new Vector3(0.45f, 0.55f, 0.95f);
            rb.inertiaTensorRotation = Quaternion.identity;
            rb.maxAngularVelocity = 8f;
            rb.sleepThreshold = 0f;

            float halfT = profile.track * 0.5f;
            float halfL = profile.wheelbase * 0.5f;
            float radius = profile.wheelDiameter * 0.5f;
            float[] xs = { -halfT, halfT, -halfT, halfT };
            // V2.3 field profile uses the manual coordinate frame: origin = rear-axle centre on ground,
            // +Z forward, so front axle sits at z=+wheelbase and rear axle at z=0.
            float[] zs = profile.hasFieldGeometry
                ? new[] { profile.wheelbase, profile.wheelbase, 0f, 0f }
                : new[] { halfL, halfL, -halfL, -halfL };
            if (bodyVisual != null)
            {
                bodyVisual.localPosition = profile.hasFieldGeometry ? new Vector3(0f, 0f, halfL) : Vector3.zero;
            }
            for (int i = 0; i < 4; i++)
            {
                var wc = wheelColliders[i];
                if (wc != null)
                {
                    var t = wc.transform;
                    float suspDist = profile.hasFieldGeometry ? 0.045f : 0.085f;
                    float targetPos = 0.55f;
                    float wheelMass = profile.hasFieldGeometry ? 0.32f : 1.2f;
                    // Mount height: root origin lies on the ground plane when suspension sits at targetPos (wheel bottom touches y=0 at root.y=0).
                    // Calibrated rest mount for the field suspension: at mount=radius+0.060 m the loaded
// chassis root sits on the physical road plane, so measured optical height = 0.240 m.
                    float mountY = profile.hasFieldGeometry
                        ? radius + 0.060f
                        : radius + suspDist * (1f - targetPos);
                    t.localPosition = new Vector3(xs[i], mountY, zs[i]);
                    t.localRotation = Quaternion.identity;
                    colliderBasePos[i] = t.localPosition;
                    wc.radius = radius;
                    wc.suspensionDistance = suspDist;
                    wc.forceAppPointDistance = 0.03f;
                    wc.mass = wheelMass;
                    // V2.1: 0.25 damping produced ~2 N·m per wheel at 1 m/s (~63 N rolling drag = 2.6 m/s²),
            // forcing ~8% longitudinal slip and inflating encoder distance. Small tyre rolling drag.
                    // V2.3: small 62.5 mm wheels need lower rolling damping; 0.02 N·m/(rad/s) caused ~8% steady slip inflation
                    // in the encoder distance on the field profile.
                    wc.wheelDampingRate = profile.hasFieldGeometry ? 0.003f : 0.02f;
                    // Spring/damper sized for a 24 kg-class robot (critical-ish damping); the earlier 22k+ N/m values were car-scale and launched the chassis.
                    float staticLoad = (profile.mass + 4f * wheelMass) * 9.81f * 0.25f;
                    float springK = Mathf.Max(900f, staticLoad / (suspDist * targetPos) * 1.1f);
                    float damperC = Mathf.Max(80f, 2f * 0.6f * Mathf.Sqrt(springK * (profile.mass * 0.25f + wheelMass)));
                    wc.suspensionSpring = new JointSpring { spring = springK, damper = damperC, targetPosition = targetPos };
                    var f = wc.forwardFriction;
                    f.extremumSlip = 0.35f; f.extremumValue = 1.0f; f.asymptoteSlip = 1.4f; f.asymptoteValue = 0.65f; f.stiffness = 1.0f;
                    wc.forwardFriction = f;
                    var s = wc.sidewaysFriction;
                    s.extremumSlip = 0.28f; s.extremumValue = 1.0f; s.asymptoteSlip = 1.1f; s.asymptoteValue = 0.62f; s.stiffness = 1.05f;
                    wc.sidewaysFriction = s;
                    frictionStiffFwd[i] = 1.0f;
                    frictionStiffSide[i] = 1.05f;
                    wc.motorTorque = 0f;
                    wc.brakeTorque = 0f;
                    wc.steerAngle = 0f;
                    wc.ConfigureVehicleSubsteps(5f, 12, 15);
                }
                if (knuckles[i] != null)
                {
                    var kt = knuckles[i];
                    kt.localPosition = new Vector3(xs[i], radius, zs[i]);
                    kt.localRotation = Quaternion.identity;
                    knuckleRestPos[i] = kt.localPosition;
                }
                if (wheelVisuals[i] != null)
                {
                    wheelVisuals[i].localScale = new Vector3(profile.tireWidth, radius, radius);
                    wheelVisuals[i].localRotation = Quaternion.identity;
                }
            }
            if (bodyVisual == null) bodyVisual = transform.Find("BodyVisual");
            if (bodyVisual != null)
            {
                if (profile.hasFieldGeometry)
                {
                    // Field visual is authored 1:1 at measured dimensions; never non-uniformly rescale it.
                    bodyVisual.localScale = Vector3.one;
                }
                else
                {
                    float sx = profile.track / 0.595f;
                    float sy = 0.80f + 0.20f * Mathf.Clamp01(profile.mass / 24f);
                    float sz = (profile.wheelbase + 0.25f) / (0.525f + 0.25f);
                    bodyVisual.localScale = new Vector3(sx, sy, sz);
                }
            }
            if (collisionProxy != null)
            {
                var box = collisionProxy.GetComponent<BoxCollider>();
                if (box != null)
                {
                    if (profile.hasFieldGeometry)
                    {
                        box.size = new Vector3(profile.bodyWidth, profile.bodyHeight * 0.68f, profile.bodyLength);
                        // Keep the collision proxy clear of the ground so the four tires (not the belly box)
                        // carry the 12.8 kg chassis and root origin stays on the rear-axle ground plane.
                        box.center = new Vector3(0f, 0.080f + profile.bodyHeight * 0.34f, halfL);
                    }
                    else
                    {
                        box.size = new Vector3(profile.track * 0.92f, 0.30f, profile.wheelbase * 1.55f + 0.18f);
                        box.center = new Vector3(0f, 0.20f, 0.02f);
                    }
                }
            }
            if (profile.hasFieldGeometry)
            {
                // Real front camera: optical centre (0,240,353.7) mm above rear-axle ground, horizontal pitch 0.
                foreach (var cam in GetComponentsInChildren<Camera>(true))
                {
                    if (cam == null) continue;
                    if (cam.name == "AlgCamera" || cam.name == "DisplayCamera")
                    {
                        cam.transform.localPosition = new Vector3(profile.cameraLocalX, profile.cameraLocalY, profile.cameraLocalZ);
                        cam.transform.localRotation = Quaternion.Euler(profile.cameraPitchDeg, 0f, 0f);
                    }
                }
            }
            ResetState();
        }

        private void EnsureRefsOnly()
        {
            if (rb == null) rb = GetComponent<Rigidbody>();
            if (wheelColliders == null || wheelColliders.Length != 4) wheelColliders = new WheelCollider[4];
            if (knuckles == null || knuckles.Length != 4) knuckles = new Transform[4];
            if (wheelVisuals == null || wheelVisuals.Length != 4) wheelVisuals = new Transform[4];
            if (wheelColliders[0] == null || knuckles[0] == null || wheelVisuals[0] == null) AutoFindReferences();
        }

        public void ResetState()
        {
            commandSpeed = 0f;
            commandSteerRad = 0f;
            emergencyBrake = false;
            steerActualRad = 0f;
            steerLeftRad = 0f;
            steerRightRad = 0f;
            actualSpeed = 0f;
            actualYawRate = 0f;
            targetSpeedLeft = targetSpeedRight = 0f;
            rearRpmLeft = rearRpmRight = 0f;
            motorTorqueLeft = motorTorqueRight = 0f;
            brakeTorqueFront = brakeTorqueRear = 0f;
            airborneOmegaRL = airborneOmegaRR = 0f;
            rollDegFL = rollDegFR = rollDegRL = rollDegRR = 0f;
            groundedFL = groundedFR = groundedRL = groundedRR = true;
            slipRL = slipRR = 0f;
            collisionCount = 0;
            hardCollisionCount = 0;
            maxCollisionSpeed = 0f;
            lastCollisionTime = -999f;
            steerSlewRadPerSec = 0f;
            testMotorOverride = false;
            overrideLeftTorque = overrideRightTorque = 0f;
            for (int i = 0; i < 4; i++)
            {
                ineffectiveIntegral[i] = 0f;
                if (wheelColliders[i] != null)
                {
                    wheelColliders[i].motorTorque = 0f;
                    wheelColliders[i].brakeTorque = 7f;
                    wheelColliders[i].steerAngle = 0f;
                    if (colliderBasePos[i] != Vector3.zero) wheelColliders[i].transform.localPosition = colliderBasePos[i];
                }
            }
            if (encoderRL == null) encoderRL = new WheelEncoderSimulator { name = "RL" };
            if (encoderRR == null) encoderRR = new WheelEncoderSimulator { name = "RR" };
            int cpr = profile != null ? (profile.countsPerRev > 0 ? profile.countsPerRev : profile.encoderLines * profile.encoderMultiples * Mathf.RoundToInt(profile.gearRatio)) : 36000;
            encoderRL.Reset(cpr);
            encoderRR.Reset(cpr);
        }

        public void ResetTo(Vector3 position, Quaternion rotation)
        {
            EnsureInitialized();
            // V2.3: never write velocity while isKinematic=true (Unity ignores it and logs a warning).
            // Teleport kinematically, restore dynamics, then clear linear/angular momentum.
            rb.isKinematic = true;
            transform.position = position;
            transform.rotation = rotation;
            rb.position = position;
            rb.rotation = rotation;
            rb.isKinematic = false;
            Physics.SyncTransforms();
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            ResetState();
            resetWheelLockPending = true;
            // Re-zero after ResetState touched collider torques so the first physics step starts from rest.
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            UpdateVisualPose();
        }

        public void SetFriction(float forwardStiffness, float sideStiffness)
        {
            EnsureInitialized();
            for (int i = 0; i < 4; i++)
            {
                var wc = wheelColliders[i];
                if (wc == null) continue;
                var f = wc.forwardFriction; f.stiffness = forwardStiffness; wc.forwardFriction = f;
                var s = wc.sidewaysFriction; s.stiffness = sideStiffness; wc.sidewaysFriction = s;
                frictionStiffFwd[i] = forwardStiffness;
                frictionStiffSide[i] = sideStiffness;
            }
        }

        public void SetTestMotorOverride(bool enabled, float leftTorque, float rightTorque)
        {
            EnsureInitialized();
            testMotorOverride = enabled;
            overrideLeftTorque = leftTorque;
            overrideRightTorque = rightTorque;
        }

        public void SetWheelLift(int idx, float liftMeters)
        {
            EnsureInitialized();
            if (idx < 0 || idx > 3) return;
            var wc = wheelColliders[idx];
            if (wc == null) return;
            wc.transform.localPosition = colliderBasePos[idx] + Vector3.up * liftMeters;
            Physics.SyncTransforms();
        }

        public void ClearWheelLifts()
        {
            EnsureInitialized();
            for (int i = 0; i < 4; i++)
            {
                if (wheelColliders[i] != null) wheelColliders[i].transform.localPosition = colliderBasePos[i];
            }
            Physics.SyncTransforms();
        }

        /// <summary>由 Game/TestHarness 在每个物理步长调用一次，保证与视觉输出顺序确定。</summary>
        public void StepSimulation(float dt)
        {
            EnsureInitialized();
            if (dt <= 0f || dt > 0.1f) dt = 0.01f;

            actualSpeed = Vector3.Dot(rb.velocity, transform.forward);
            actualYawRate = Vector3.Dot(rb.angularVelocity, transform.up);

            // ---- Steering actuator: rate limit + first-order lag + small deadzone ----
            float maxEq = MaxEquivalentSteerRad;
            float cmd = Mathf.Clamp(commandSteerRad, -maxEq, maxEq);
            if (Mathf.Abs(cmd) < 0.004f) cmd = 0f;
            float rate = profile.steerRateDeg * Mathf.Deg2Rad;
            float prevActual = steerActualRad;
            float moved = Mathf.MoveTowards(steerActualRad, cmd, rate * dt);
            float lag = 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, profile.steerLagTau));
            steerActualRad = Mathf.Lerp(steerActualRad, moved, Mathf.Clamp01(0.55f + lag * 0.45f));
            steerSlewRadPerSec = Mathf.Abs(steerActualRad - prevActual) / dt;
            ComputeWheelSteerAngles(steerActualRad, profile, out steerLeftRad, out steerRightRad);

            // ---- Kinematic desired rear wheel speeds (electronic differential) ----
            float radius = profile.wheelDiameter * 0.5f;
            float halfT = profile.track * 0.5f;
            float halfL = profile.wheelbase * 0.5f;
            float vCmd = driveEnabled ? Mathf.Clamp(commandSpeed, -profile.maxSpeed, profile.maxSpeed) : 0f;
            // Unity does not wake a sleeping Rigidbody when only WheelCollider motorTorque changes: wheels spin while the chassis stays asleep.
            if (rb.IsSleeping()) rb.WakeUp();
            if (Mathf.Abs(vCmd) < 0.012f) vCmd = 0f;
            float delta = steerActualRad;
            float vL = vCmd, vR = vCmd;
            if (Mathf.Abs(delta) > 1e-4f && Mathf.Abs(vCmd) > 1e-4f)
            {
                float R = profile.wheelbase / Mathf.Tan(Mathf.Abs(delta));
                float inner = Mathf.Abs(vCmd) * (R - halfT) / R;
                float outer = Mathf.Abs(vCmd) * (R + halfT) / R;
                float sgn = Mathf.Sign(vCmd);
                if (delta > 0f) { vL = sgn * inner; vR = sgn * outer; }
                else { vR = sgn * inner; vL = sgn * outer; }
            }
            targetSpeedLeft = vL;
            targetSpeedRight = vR;

            // ---- Wheel angular states & ground contact ----
            float[] effOmega = new float[4];
            float[] effRpm = new float[4];
            for (int i = 0; i < 4; i++)
            {
                var wc = wheelColliders[i];
                bool grounded = false;
                WheelHit hit;
                if (wc != null) grounded = wc.GetGroundHit(out hit);
                float wcOmega = wc != null ? wc.rpm * Mathf.PI * 2f / 60f : 0f;
                if (i == RL)
                {
                    groundedRL = grounded;
                    if (grounded) airborneOmegaRL = wcOmega;
                    effOmega[i] = grounded ? wcOmega : airborneOmegaRL;
                    effRpm[i] = effOmega[i] * 60f / (Mathf.PI * 2f);
                }
                else if (i == RR)
                {
                    groundedRR = grounded;
                    if (grounded) airborneOmegaRR = wcOmega;
                    effOmega[i] = grounded ? wcOmega : airborneOmegaRR;
                    effRpm[i] = effOmega[i] * 60f / (Mathf.PI * 2f);
                }
                else
                {
                    if (i == FL) groundedFL = grounded; else groundedFR = grounded;
                    effOmega[i] = wcOmega;
                    effRpm[i] = wc != null ? wc.rpm : 0f;
                }
            }

            float frontBrake = 0f, rearBrake = 0f;
            float brakeScale = profile != null && profile.hasFieldGeometry ? 0.22f : 1f;
            if (emergencyBrake)
            {
                // Realistic braking: 24 kg, wheel radius 0.127 m. Requested torque is capped
                // near the tyre friction limit instead of slamming the wheels with 30 N·m.
                // Field profile scales torque with mass/radius so deceleration stays in the same range.
                frontBrake = 4.5f * brakeScale;
                rearBrake = 5.5f * brakeScale;
                motorTorqueLeft = motorTorqueRight = 0f;
                ineffectiveIntegral[RL] = ineffectiveIntegral[RR] = 0f;
            }
            else if (testMotorOverride)
            {
                frontBrake = 0f;
                rearBrake = 0f;
                motorTorqueLeft = overrideLeftTorque;
                motorTorqueRight = overrideRightTorque;
            }
            else if (Mathf.Abs(vCmd) < 0.01f)
            {
                // Hold / park brake; avoid locking abruptly while still rolling fast.
                float hold = Mathf.Lerp(7.0f, 4.0f, Mathf.Clamp01(Mathf.Abs(actualSpeed) / 0.8f));
                if (!driveEnabled) hold = 7.0f;
                frontBrake = Mathf.Min(hold, 4.5f) * brakeScale;
                rearBrake = hold * brakeScale;
                motorTorqueLeft = 0f;
                motorTorqueRight = 0f;
                ineffectiveIntegral[RL] = ineffectiveIntegral[RR] = 0f;
            }
            else
            {
                // Free-rolling front axle: any non-zero brakeTorque locks the undriven front wheels (their rpm collapses to 0) and scrubs against the driven rear axle.
                frontBrake = 0f;
                rearBrake = 0f;
                motorTorqueLeft = ComputeRearTorque(RL, targetSpeedLeft, effOmega[RL], radius, dt);
                motorTorqueRight = ComputeRearTorque(RR, targetSpeedRight, effOmega[RR], radius, dt);
            }

            if (emergencyBrake || (testMotorOverride && Mathf.Abs(vCmd) < 0.01f))
            {
                // keep override torque untouched
            }
            if (resetWheelLockPending)
            {
                // One 10 ms physical brake pulse: 7 N·m only removed ~99 of 101.5 rpm in the first step;
                // 600 N·m clamps the cached WheelCollider angular state to zero without touching telemetry.
                frontBrake = 600f; rearBrake = 600f; motorTorqueLeft = 0f; motorTorqueRight = 0f;
                resetWheelLockPending = false;
            }
            if (wheelColliders[FL] != null) { wheelColliders[FL].motorTorque = 0f; wheelColliders[FL].brakeTorque = frontBrake; wheelColliders[FL].steerAngle = -steerLeftRad * Mathf.Rad2Deg; }
            if (wheelColliders[FR] != null) { wheelColliders[FR].motorTorque = 0f; wheelColliders[FR].brakeTorque = frontBrake; wheelColliders[FR].steerAngle = -steerRightRad * Mathf.Rad2Deg; }
            if (wheelColliders[RL] != null) { wheelColliders[RL].motorTorque = motorTorqueLeft; wheelColliders[RL].brakeTorque = rearBrake; wheelColliders[RL].steerAngle = 0f; }
            if (wheelColliders[RR] != null) { wheelColliders[RR].motorTorque = motorTorqueRight; wheelColliders[RR].brakeTorque = rearBrake; wheelColliders[RR].steerAngle = 0f; }
            brakeTorqueFront = frontBrake;
            brakeTorqueRear = rearBrake;

            // Airborne wheel spin integration (WheelCollider rpm is not driven when no contact).
            if (!groundedRL) RollAirborne(ref airborneOmegaRL, motorTorqueLeft, dt, !groundedRL && !emergencyBrake && !(Mathf.Abs(vCmd) < 0.01f && !testMotorOverride));
            if (!groundedRR) RollAirborne(ref airborneOmegaRR, motorTorqueRight, dt, !groundedRR && !emergencyBrake && !(Mathf.Abs(vCmd) < 0.01f && !testMotorOverride));

            // Refresh effective omega/rpm after airborne integration.
            if (!groundedRL) { effOmega[RL] = airborneOmegaRL; effRpm[RL] = effOmega[RL] * 60f / (Mathf.PI * 2f); }
            if (!groundedRR) { effOmega[RR] = airborneOmegaRR; effRpm[RR] = effOmega[RR] * 60f / (Mathf.PI * 2f); }
            rearRpmLeft = effRpm[RL];
            rearRpmRight = effRpm[RR];

            float wSpeedL = effOmega[RL] * radius;
            float wSpeedR = effOmega[RR] * radius;
            float now = Time.time;
            encoderRL.countsPerRev = encoderRL.countsPerRev > 0 ? encoderRL.countsPerRev : profile.encoderLines * profile.encoderMultiples * Mathf.RoundToInt(profile.gearRatio);
            encoderRR.countsPerRev = encoderRR.countsPerRev > 0 ? encoderRR.countsPerRev : profile.encoderLines * profile.encoderMultiples * Mathf.RoundToInt(profile.gearRatio);
            encoderRL.Step(dt, effRpm[RL], wSpeedL, groundedRL, now);
            encoderRR.Step(dt, effRpm[RR], wSpeedR, groundedRR, now);
            slipRL = groundedRL ? Mathf.Abs(wSpeedL - actualSpeed) : Mathf.Abs(wSpeedL);
            slipRR = groundedRR ? Mathf.Abs(wSpeedR - actualSpeed) : Mathf.Abs(wSpeedR);

            float rad2deg = Mathf.Rad2Deg;
            rollDegFL = Mathf.Repeat(rollDegFL + effOmega[FL] * dt * rad2deg, 360f);
            rollDegFR = Mathf.Repeat(rollDegFR + effOmega[FR] * dt * rad2deg, 360f);
            rollDegRL = Mathf.Repeat(rollDegRL + effOmega[RL] * dt * rad2deg, 360f);
            rollDegRR = Mathf.Repeat(rollDegRR + effOmega[RR] * dt * rad2deg, 360f);
        }

        private float ComputeRearTorque(int idx, float targetWheelSpeed, float currentOmega, float radius, float dt)
        {
            // V2.1: speed-tracking driver with a slip limiter. The old controller tracked wheel
            // omega, so the tyre spun ~8% faster than the ground at steady state. Feedback now
            // acts on chassis speed (targetWheelSpeed - actualSpeed), with an anti-slip torque
            // reduction when the wheel surface speed exceeds ground speed.
            float speedErr = targetWheelSpeed - actualSpeed;
            ineffectiveIntegral[idx] = Mathf.Clamp(ineffectiveIntegral[idx] + speedErr * dt, -2f, 2f);
            float t = (KpSpeed * 3.0f) * speedErr + (KiSpeed * 1.5f) * ineffectiveIntegral[idx];
            float surface = currentOmega * radius;
            float longSlip = surface - actualSpeed;
            float dir = Mathf.Sign(targetWheelSpeed);
            if (Mathf.Abs(targetWheelSpeed) > 1e-4f && dir * longSlip > 0.06f)
            {
                float fade = 1f - Mathf.Clamp01((dir * longSlip - 0.06f) / 0.12f);
                t *= fade;
            }
            return Mathf.Clamp(t, -profile.maxMotorTorque, profile.maxMotorTorque);
        }

        private static void RollAirborne(ref float omega, float torque, float dt, bool powered)
        {
            if (!powered) torque = 0f;
            float drag = 0.45f * omega;
            omega += ((torque / WheelInertia) - drag) * dt;
            omega = Mathf.Clamp(omega, -120f, 120f);
        }

        public static void ComputeWheelSteerAngles(float eqRad, VehicleProfile p, out float leftRad, out float rightRad)
        {
            float maxRad = p.maxSteerDeg * Mathf.Deg2Rad;
            if (Mathf.Abs(eqRad) < 1e-5f)
            {
                leftRad = rightRad = 0f;
                return;
            }
            float absEq = Mathf.Abs(eqRad);
            float R = p.wheelbase / Mathf.Tan(absEq);
            float halfT = p.track * 0.5f;
            float inner = Mathf.Atan(p.wheelbase / Mathf.Max(0.05f, R - halfT));
            float outer = Mathf.Atan(p.wheelbase / Mathf.Max(0.05f, R + halfT));
            inner = Mathf.Min(inner, maxRad);
            outer = Mathf.Min(outer, maxRad);
            if (eqRad > 0f) { leftRad = inner; rightRad = outer; }
            else { leftRad = -outer; rightRad = -inner; }
        }

        /// <summary>仅物理轮姿态用于渲染：转向来自执行器实际转角、滚动角来自同一物理轮 rpm、悬挂来自 WheelCollider pose。</summary>
        private void LateUpdate()
        {
            if (!initialized) return;
            UpdateVisualPose();
        }

        public void UpdateVisualPose()
        {
            if (!initialized) return;
            float[] steer = { steerLeftRad, steerRightRad, 0f, 0f };
            float[] roll = { rollDegFL, rollDegFR, rollDegRL, rollDegRR };
            for (int i = 0; i < 4; i++)
            {
                var wc = wheelColliders[i];
                if (knuckles[i] != null)
                {
                    Vector3 pos = knuckleRestPos[i];
                    if (wc != null)
                    {
                        Vector3 wp;
                        Quaternion wq;
                        wc.GetWorldPose(out wp, out wq);
                        Vector3 lp = transform.InverseTransformPoint(wp);
                        float radius = profile.wheelDiameter * 0.5f;
                        float y = Mathf.Clamp(lp.y, radius - 0.13f, radius + 0.13f);
                        pos = new Vector3(knuckleRestPos[i].x, y, knuckleRestPos[i].z);
                    }
                    knuckles[i].localPosition = pos;
                    knuckles[i].localRotation = Quaternion.Euler(0f, -steer[i] * Mathf.Rad2Deg, 0f);
                }
                if (wheelVisuals[i] != null)
                {
                    // Axle along local X, forward rolling = +X rotation.
                    wheelVisuals[i].localRotation = Quaternion.Euler(roll[i], 0f, 0f);
                }
            }
        }

        private void OnCollisionEnter(Collision c)
        {
            if (rb == null) return;
            float v = c.relativeVelocity.magnitude;
            if (v > 0.9f)
            {
                collisionCount++;
                if (v > maxCollisionSpeed) maxCollisionSpeed = v;
                if (v > 1.8f) hardCollisionCount++;
                lastCollisionTime = Time.time;
            }
        }

        public float FrontInnerMaxDeg
        {
            get { return profile != null ? profile.maxSteerDeg : 25f; }
        }
    }
}