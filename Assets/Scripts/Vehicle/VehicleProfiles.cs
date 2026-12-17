using System;
using UnityEngine;

namespace PatrolV2
{
    [Serializable]
    public class VehicleProfile
    {
        public string id;
        public string title;
        public float track;          // 轮距 m
        public float wheelbase;      // 轴距 m
        public float wheelDiameter;  // 轮径 m
        public float minTurnRadius;  // 固件最小转弯半径 m
        public float maxSteerDeg;    // 单轮最大转角 deg
        public int encoderLines = 500;
        public int encoderMultiples = 4;
        public float gearRatio;
        public int countsPerRev;
        public float mass = 24f;
        public float maxMotorTorque = 8f;
        public float maxSpeed = 1.4f;
        public float steerRateDeg = 95f;
        public float steerLagTau = 0.045f;
        public float tireWidth = 0.085f;
        public string sourceNote;
    }

    public static class VehicleProfiles
    {
        public const string Badge = "仿真参数·待标定";

        public static readonly VehicleProfile[] All =
        {
            new VehicleProfile
            {
                id = "SENIOR_AKM", title = "高配阿克曼 SENIOR_AKM（常规）",
                track = 0.322f, wheelbase = 0.322f, wheelDiameter = 0.125f, minTurnRadius = 0.75f,
                maxSteerDeg = 30f, gearRatio = 27f, countsPerRev = 500 * 4 * 27,
                mass = 12f, maxMotorTorque = 4.5f, maxSpeed = 1.4f, tireWidth = 0.065f,
                sourceNote = "固件 Robot_Init case 0: 轮距/轴距/轮径/减速比 MD36N_27/GMR_500/限角30°；其余为假设值"
            },
            new VehicleProfile
            {
                id = "TOP_AKM_BS", title = "顶配摆式悬挂 TOP_AKM_BS（常规）",
                track = 0.510f, wheelbase = 0.594f, wheelDiameter = 0.180f, minTurnRadius = 1.40f,
                maxSteerDeg = 25f, gearRatio = 18f, countsPerRev = 500 * 4 * 18,
                mass = 18f, maxMotorTorque = 6.5f, maxSpeed = 1.4f, tireWidth = 0.085f,
                sourceNote = "固件 Robot_Init case 2: 轮距/轴距/轮径/减速比 18/GMR_500/限角25°；其余为假设值"
            },
            new VehicleProfile
            {
                id = "TOP_AKM_DL", title = "顶配独立悬挂 TOP_AKM_DL（常规）",
                track = 0.595f, wheelbase = 0.525f, wheelDiameter = 0.254f, minTurnRadius = 1.20f,
                maxSteerDeg = 25f, gearRatio = 18f, countsPerRev = 500 * 4 * 18,
                mass = 24f, maxMotorTorque = 8.0f, maxSpeed = 1.4f, tireWidth = 0.110f,
                sourceNote = "固件 Robot_Init case 4: 轮距/轴距/轮径/减速比 MD60N_18/GMR_500/限角25°；质量为假设值"
            }
        };

        public static float EffectiveSteerMaxDeg(VehicleProfile p)
        {
            // 让内轮不超过单轮机械限角时对应的等效自行车转角
            float innerRadius = p.wheelbase / Mathf.Tan(p.maxSteerDeg * Mathf.Deg2Rad);
            float centerRadius = innerRadius + p.track * 0.5f;
            return Mathf.Atan(p.wheelbase / centerRadius) * Mathf.Rad2Deg;
        }
    }
}