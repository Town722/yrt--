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
        // V2.3 实车外观/相机几何（m）。旧档保持 0 表示沿用 prefab 原值。
        public float bodyLength, bodyWidth, bodyHeight;
        public float cameraLocalX, cameraLocalY, cameraLocalZ, cameraPitchDeg;
        public bool hasFieldGeometry;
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
            },
            new VehicleProfile
            {
                id = "FIELD_AKM_12_8KG", title = "实车阿克曼 FIELD_AKM_12_8KG（实测尺寸/质量）",
                track = 0.3212f, wheelbase = 0.3187f, wheelDiameter = 0.125f, minTurnRadius = 0.80f,
                maxSteerDeg = 28.56f, gearRatio = 5.18f, encoderLines = 500, encoderMultiples = 4, countsPerRev = 10360,
                mass = 12.8f, maxMotorTorque = 1.8f, maxSpeed = 1.4f, tireWidth = 0.0408f,
                bodyLength = 0.4447f, bodyWidth = 0.3645f, bodyHeight = 0.2785f,
                cameraLocalX = 0f, cameraLocalY = 0.240f, cameraLocalZ = 0.3537f, cameraPitchDeg = 0f,
                hasFieldGeometry = true,
                sourceNote = "卷尺实测：轮距321.2/轴距318.7/轮径123-127取125/胎宽40.8/轮胎直径61.5/整车长444.7/宽364.5/高278.5 mm；质量12.8kg；减速比5.18、编码器500线4倍频→10360计数/圈（实机换算）；最大转角由Rmin=0.80m与轮距/轴距反算28.56°；前伸相机(0,240,353.7)mm水平pitch0；电机扭矩1.8N·m为按12.8kg/62.5mm轮径折算的仿真假设（原24kg档8N·m量级等效），待堵转与制动力标定"
            }
        };

        public static VehicleProfile Resolve(string idOrNull)
        {
            if (string.IsNullOrEmpty(idOrNull)) idOrNull = "TOP_AKM_DL";
            foreach (var p in All) if (p.id == idOrNull) return p;
            return All[2];
        }

        public static float EffectiveSteerMaxDeg(VehicleProfile p)
        {
            // 让内轮不超过单轮机械限角时对应的等效自行车转角
            float innerRadius = p.wheelbase / Mathf.Tan(p.maxSteerDeg * Mathf.Deg2Rad);
            float centerRadius = innerRadius + p.track * 0.5f;
            return Mathf.Atan(p.wheelbase / centerRadius) * Mathf.Rad2Deg;
        }
    }
}