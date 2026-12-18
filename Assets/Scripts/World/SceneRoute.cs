using System;
using System.Collections.Generic;
using UnityEngine;

namespace PatrolV2
{
    [Serializable]
    public class RouteBranchData
    {
        public string name;
        public string side; // left / right
        public float startS;
        public float width;
        public Vector3[] points;
        public float[] widths;
        public int junctionIndex;
        public float mergeS;
        public string role = "outbound"; // outbound | return_merge
    }

    /// <summary>
    /// 场景路线/地形数据：仅用于场景构建、车辆出生点与独立评分器；规划器不会访问本组件。
    /// </summary>
    public class SceneRoute : MonoBehaviour
    {
        public Vector3[] points;
        public float[] widths;
        public float[] sAlong;
        public float totalLength;
        public RouteBranchData[] branches;
        public Vector3 spawnPosition;
        public float spawnYawDeg;
        public string branchVariantUsed = "narrow";

        /// <summary>V2.2：路口几何变体（narrow=V2.1 窄口 / old_wide=旧宽口重建 / new_shape=新路形），仅用于构建与交叉回放，规划器不读取。</summary>
        public static string EnvBranchVariant
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("PATROL_JUNCTION_VARIANT");
                if (string.IsNullOrEmpty(v)) v = "narrow";
                v = v.Trim().ToLowerInvariant();
                if (v != "narrow" && v != "old_wide" && v != "new_shape") v = "narrow";
                return v;
            }
        }

        public static readonly Vector2[] JunctionFractions =
        {
            new Vector2(0.285f, 1), // J1 right branch
            new Vector2(0.435f, 3), // J2 left + right cross
            new Vector2(0.585f, 2), // J3 left branch
            new Vector2(0.715f, 1), // J4 additional right branch
            new Vector2(0.835f, 2), // J5 additional left branch
        };

        public static Vector3 SampleCatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        public static Vector3[] ControlPoints()
        {
            // Smooth sweeping forest road (V2.1): curvature kept gentle so the V1.1 visual detector
            // (fixed 320x240 / fx=210 / 12 deg pitch calibration) keeps both road edges in view.
            // V2.2: 恢复有坡路面（纵向缓坡，最大纵坡约 3.2%，约 1.8°），用于姿态误差与地面投影观测。
            return new[]
            {
                                new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 18f),
                new Vector3(1f, 0f, 36f), new Vector3(3f, 0f, 52f),
                new Vector3(7f, 0f, 68f), new Vector3(11f, 0f, 84f),
                new Vector3(13f, 0f, 100f), new Vector3(12.5f, 0f, 116f),
                new Vector3(9f, 0f, 132f), new Vector3(4f, 0f, 148f),
                new Vector3(-2f, 0f, 164f), new Vector3(-6f, 0f, 180f),
                new Vector3(-7f, 0f, 196f), new Vector3(-6f, 0f, 212f),
                new Vector3(-3f, 0f, 228f), new Vector3(0f, 0f, 242f),
                new Vector3(2f, 0f, 256f), new Vector3(2.5f, 0f, 270f),
                new Vector3(0.5f, 0f, 284f), new Vector3(-3f, 0f, 298f),
                new Vector3(-7f, 0f, 312f), new Vector3(-10f, 0f, 326f),
                new Vector3(-11f, 0f, 340f),
            };
        }

        public static float WidthAtS(float s, float total)
        {
            float f = total > 0f ? s / total : 0f;
            float w = 2.85f;
            // Narrow section around 45%-52%.
            float narrow = Mathf.Exp(-Mathf.Pow((f - 0.49f) / 0.07f, 2f));
            w -= 0.42f * narrow;
            // Junction aprons slightly wider.
            for (int i = 0; i < JunctionFractions.Length; i++)
            {
                float d = (f - JunctionFractions[i].x) / 0.035f;
                w += 0.26f * Mathf.Exp(-d * d);
            }
            return w;
        }

        public void BuildMainRouteFromControls()
        {
            Vector3[] cp = ControlPoints();
            var dense = new List<Vector3>();
            int sub = 36;
            for (int i = 0; i < cp.Length - 1; i++)
            {
                Vector3 p0 = cp[Mathf.Max(0, i - 1)];
                Vector3 p1 = cp[i];
                Vector3 p2 = cp[i + 1];
                Vector3 p3 = cp[Mathf.Min(cp.Length - 1, i + 2)];
                for (int k = 0; k < sub; k++)
                {
                    float t = (float)k / sub;
                    dense.Add(SampleCatmullRom(p0, p1, p2, p3, t));
                }
            }
            dense.Add(cp[cp.Length - 1]);

            // Cumulative arc length.
            var cum = new float[dense.Count];
            cum[0] = 0f;
            for (int i = 1; i < dense.Count; i++) cum[i] = cum[i - 1] + Vector3.Distance(dense[i - 1], dense[i]);
            float total = cum[cum.Length - 1];
            totalLength = total;

            // Resample at 0.5 m.
            int n = Mathf.FloorToInt(total / 0.5f) + 1;
            points = new Vector3[n];
            widths = new float[n];
            sAlong = new float[n];
            int j = 0;
            for (int i = 0; i < n; i++)
            {
                float s = Mathf.Min(total, i * 0.5f);
                while (j < dense.Count - 2 && cum[j + 1] < s) j++;
                float seg = Mathf.Max(1e-4f, cum[j + 1] - cum[j]);
                float t = Mathf.Clamp01((s - cum[j]) / seg);
                points[i] = Vector3.Lerp(dense[j], dense[j + 1], t);
                sAlong[i] = s;
                widths[i] = WidthAtS(s, total);
            }
            // Ensure exact end.
            points[n - 1] = dense[dense.Count - 1];
            sAlong[n - 1] = total;
            widths[n - 1] = WidthAtS(total, total);

            branchVariantUsed = EnvBranchVariant;
            branches = BuildBranchData(points, widths, sAlong, total);
            spawnPosition = points[0] + Vector3.up * 0.15f;
            Vector3 t0 = (points[2] - points[0]).normalized;
            spawnYawDeg = Mathf.Atan2(t0.x, t0.z) * Mathf.Rad2Deg;
        }

        public static RouteBranchData[] BuildBranchData(Vector3[] pts, float[] wds, float[] sArr, float total)
        {
            var list = new List<RouteBranchData>();
            for (int ji = 0; ji < JunctionFractions.Length; ji++)
            {
                float s = total * JunctionFractions[ji].x;
                int mask = (int)JunctionFractions[ji].y;
                Vector3 p;
                Vector3 tan;
                Sample(pts, sArr, s, out p, out tan);
                Vector3 right = new Vector3(tan.z, 0f, -tan.x).normalized;
                Vector3 fwd = new Vector3(tan.x, 0f, tan.z).normalized;
                if ((mask & 2) != 0)
                {
                    var outbound = MakeBranch("J" + (ji + 1) + "_L", "left", s, p, -right, fwd, 2.05f, ji + 1);
                    list.Add(outbound);
                    list.Add(MakeReturnMerge(outbound, "left_return", s, p, -right, fwd, pts, sArr, total, ji));
                }
                if ((mask & 1) != 0)
                {
                    var outbound = MakeBranch("J" + (ji + 1) + "_R", "right", s, p, right, fwd, 2.05f, ji + 1);
                    list.Add(outbound);
                    list.Add(MakeReturnMerge(outbound, "right_return", s, p, right, fwd, pts, sArr, total, ji));
                }
            }
            return list.ToArray();
        }

        private static RouteBranchData MakeBranch(string name, string side, float s, Vector3 origin, Vector3 sideDir,
            Vector3 fwd, float width, int ji)
        {
            // V2.1 窄口基准：保留原转折点与 2.05 m 口部；内部（局部 ≥4 m）加宽。
            Vector3[] localNarrow =
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(1.8f, 0f, 0.15f),
                new Vector3(4.0f, 0f, 0.6f),
                new Vector3(6.8f, 0f, 1.8f),
                new Vector3(10.0f, 0f, 3.5f),
                new Vector3(13.5f, 0f, 5.0f),
                new Vector3(17.0f, 0f, 5.6f),
                new Vector3(20.0f, 0f, 5.2f),
            };
            float[] profile = { 1.00f, 1.00f, 1.12f, 1.28f, 1.34f, 1.34f, 1.28f, 1.20f };
            Vector3[] local = localNarrow;
            float mouthWidth = width;
            string variant = EnvBranchVariant;
            if (variant == "old_wide")
            {
                // 按 V2.1 整改记录重建“旧宽口”（口部 2.75 m，折线不变）。
                mouthWidth = 2.75f;
            }
            else if (variant == "new_shape")
            {
                // 独立的新路形：更平顺的出口曲线与略有不同的口部宽度，用于不放宽门槛的交叉回放。
                local = new[]
                {
                    new Vector3(0f, 0f, 0f),
                    new Vector3(2.1f, 0f, 0.08f),
                    new Vector3(4.6f, 0f, 0.42f),
                    new Vector3(7.6f, 0f, 1.45f),
                    new Vector3(10.8f, 0f, 3.05f),
                    new Vector3(14.2f, 0f, 4.70f),
                    new Vector3(17.6f, 0f, 5.40f),
                    new Vector3(20.8f, 0f, 5.00f),
                };
                mouthWidth = 2.18f;
            }
            Vector3[] pts = new Vector3[local.Length];
            float[] wds = new float[local.Length];
            for (int i = 0; i < local.Length; i++)
            {
                pts[i] = new Vector3(origin.x + sideDir.x * local[i].x + fwd.x * local[i].z, origin.y,
                    origin.z + sideDir.z * local[i].x + fwd.z * local[i].z);
                wds[i] = mouthWidth * profile[i];
            }
            return new RouteBranchData
            {
                name = name,
                side = side,
                startS = s,
                mergeS = s,
                width = mouthWidth,
                points = pts,
                widths = wds,
                junctionIndex = ji,
                role = "outbound"
            };
        }

        /// <summary>
        /// Forward acceleration-lane style connector from a side-road end back into the main route.
        /// It gives branch->main runs explicit geometry instead of treating every branch as a dead end.
        /// </summary>
        private static RouteBranchData MakeReturnMerge(RouteBranchData outbound, string side, float junctionS,
            Vector3 junctionP, Vector3 outward, Vector3 junctionFwd,
            Vector3[] mainPts, float[] mainS, float total, int ji)
        {
            float mergeS = Mathf.Min(total - 5f, junctionS + 25f + (ji % 3) * 2.5f);
            Vector3 mergeP;
            Vector3 mergeTan;
            Sample(mainPts, mainS, mergeS, out mergeP, out mergeTan);
            mergeTan.y = 0f;
            mergeTan.Normalize();

            Vector3 p0 = outbound.points[outbound.points.Length - 1];
            Vector3 p3 = mergeP;
            // Keep the first tangent aligned with the outbound curve and the final tangent aligned
            // with the main road. The outer control points avoid an immediate hairpin at the branch end.
            Vector3 p1 = p0 + junctionFwd * 7.0f + outward * 1.5f;
            Vector3 p2 = p3 - mergeTan * 8.0f + outward * 5.0f;
            const int n = 26;
            var pts = new Vector3[n];
            var wds = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / (n - 1);
                float u = 1f - t;
                pts[i] = u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
                pts[i].y = 0f;
                float taper = Mathf.Lerp(1.08f, 0.96f, t);
                wds[i] = 2.05f * taper;
            }
            return new RouteBranchData
            {
                name = outbound.name + "_RETURN",
                side = side,
                startS = junctionS,
                mergeS = mergeS,
                width = 2.05f,
                points = pts,
                widths = wds,
                junctionIndex = outbound.junctionIndex,
                role = "return_merge"
            };
        }

        private static void Sample(Vector3[] pts, float[] sArr, float s, out Vector3 p, out Vector3 tan)
        {
            if (s <= 0f) { p = pts[0]; tan = (pts[1] - pts[0]).normalized; return; }
            if (s >= sArr[sArr.Length - 1]) { p = pts[pts.Length - 1]; tan = (pts[pts.Length - 1] - pts[pts.Length - 2]).normalized; return; }
            int lo = 0, hi = sArr.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (sArr[mid] <= s) lo = mid; else hi = mid;
            }
            float t = (s - sArr[lo]) / Mathf.Max(1e-5f, sArr[hi] - sArr[lo]);
            p = Vector3.Lerp(pts[lo], pts[hi], t);
            tan = (pts[hi] - pts[lo]).normalized;
        }

        public Vector3 SpawnPoint()
        {
            if (points != null && points.Length > 0 && spawnPosition == Vector3.zero)
                spawnPosition = points[0] + Vector3.up * 0.15f;
            return spawnPosition;
        }

        public Vector3 SamplePosition(float s)
        {
            Vector3 p; Vector3 t;
            Sample(points, sAlong, Mathf.Clamp(s, 0f, totalLength), out p, out t);
            return p;
        }

        public Vector3 SampleTangent(float s)
        {
            Vector3 p; Vector3 t;
            Sample(points, sAlong, Mathf.Clamp(s, 0f, totalLength), out p, out t);
            return t;
        }

        public Quaternion SampleRotation(float s)
        {
            Vector3 t = SampleTangent(s);
            return Quaternion.LookRotation(new Vector3(t.x, 0f, t.z).normalized, Vector3.up);
        }

        /// <summary>独立评分器用：投影到主路线，返回横向偏差（右为正，m）并输出最近点与里程。</summary>
        public float ProjectToMain(Vector3 pos, out float sOut, out Vector3 closest, out float lateralSigned)
        {
            float bestD2 = float.MaxValue;
            float bestS = 0f;
            Vector3 bestP = points[0];
            Vector3 bestTan = Vector3.forward;
            for (int i = 0; i < points.Length - 1; i++)
            {
                Vector3 a = points[i], b = points[i + 1];
                Vector3 ab = b - a;
                float len2 = ab.x * ab.x + ab.z * ab.z;
                float t = len2 > 1e-8f ? ((pos.x - a.x) * ab.x + (pos.z - a.z) * ab.z) / len2 : 0f;
                t = Mathf.Clamp01(t);
                Vector3 q = a + (b - a) * t;
                float dx = pos.x - q.x, dz = pos.z - q.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    bestS = Mathf.Lerp(sAlong[i], sAlong[i + 1], t);
                    bestP = q;
                    bestTan = new Vector3(ab.x, 0f, ab.z).normalized;
                }
            }
            Vector3 right = new Vector3(bestTan.z, 0f, -bestTan.x);
            Vector3 delta = new Vector3(pos.x - bestP.x, 0f, pos.z - bestP.z);
            sOut = bestS;
            closest = bestP;
            lateralSigned = Vector3.Dot(delta, right);
            return Mathf.Sqrt(bestD2);
        }

        public float HalfWidthAtS(float s)
        {
            if (widths == null || widths.Length == 0) return 1.4f;
            float idx = Mathf.Clamp(s / 0.5f, 0f, widths.Length - 1);
            int i0 = Mathf.FloorToInt(idx);
            int i1 = Mathf.Min(widths.Length - 1, i0 + 1);
            return Mathf.Lerp(widths[i0], widths[i1], idx - i0) * 0.5f;
        }
    }
}
