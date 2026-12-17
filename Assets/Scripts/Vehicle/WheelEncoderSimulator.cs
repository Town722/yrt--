using System;

namespace PatrolV2
{
    /// <summary>
    /// 增量式正交编码器仿真：以后轮实际角速度积分，输出 A/B 相、边沿增量、16 位原始计数与圈数。
    /// 每一步累加全部边沿（不丢脉冲），支持正反转、raw 回绕与离地空转。
    /// </summary>
    [Serializable]
    public class WheelEncoderSimulator
    {
        public string name = "RL";
        public int countsPerRev = 36000;
        public float samplePeriod = 0.01f;

        public long totalCount;
        public long absCount;
        public long lastDelta;
        public long maxStepDelta;
        public double quantRemainder;
        public bool phaseA;
        public bool phaseB;
        public ushort rawU16;
        public short rawS16;
        public float lastRpm;
        public float lastWheelSpeed;
        public float lastWheelAngleDeg;
        public bool lastGrounded = true;
        public float lastSampleTime;
        public int stepCount;

        public void Reset(int newCountsPerRev)
        {
            countsPerRev = newCountsPerRev;
            totalCount = 0;
            absCount = 0;
            lastDelta = 0;
            maxStepDelta = 0;
            quantRemainder = 0.0;
            phaseA = false;
            phaseB = false;
            rawU16 = 0;
            rawS16 = 0;
            lastRpm = 0f;
            lastWheelSpeed = 0f;
            lastWheelAngleDeg = 0f;
            lastGrounded = true;
            lastSampleTime = 0f;
            stepCount = 0;
        }

        /// <summary>按真实角速度推进一个采样周期，返回本步带符号边沿数。</summary>
        public long Step(float dt, float rpm, float wheelSpeed, bool grounded, float time)
        {
            if (dt <= 0f) return 0;
            double omega = rpm * (Math.PI * 2.0 / 60.0);
            double deltaCount = omega * dt * (countsPerRev / (Math.PI * 2.0));
            quantRemainder += deltaCount;
            long whole = (long)Math.Truncate(quantRemainder);
            quantRemainder -= whole;
            long delta = whole;
            if (delta == 0) delta = 0;
            totalCount += delta;
            absCount += Math.Abs(delta);
            lastDelta = delta;
            if (Math.Abs(delta) > maxStepDelta) maxStepDelta = Math.Abs(delta);
            lastRpm = rpm;
            lastWheelSpeed = wheelSpeed;
            lastGrounded = grounded;
            lastSampleTime = time;
            lastWheelAngleDeg = (float)((totalCount % (long)countsPerRev) * 360.0 / countsPerRev);
            rawU16 = (ushort)(totalCount & 0xffffL);
            rawS16 = unchecked((short)rawU16);
            long state = ((totalCount % 4) + 4) % 4;
            phaseA = state == 1 || state == 2;
            phaseB = state == 2 || state == 3;
            stepCount++;
            return delta;
        }

        public long RevolutionsSigned { get { return countsPerRev > 0 ? totalCount / countsPerRev : 0; } }
        public double RevolutionsExact { get { return countsPerRev > 0 ? totalCount / (double)countsPerRev : 0.0; } }
        public double AbsRevolutionsExact { get { return countsPerRev > 0 ? absCount / (double)countsPerRev : 0.0; } }
        public int PhaseCode { get { return (phaseA ? 1 : 0) | (phaseB ? 2 : 0); } }
        public long Pulses { get { return countsPerRev / 4 > 0 ? totalCount / (countsPerRev / 4) : 0; } }
    }
}