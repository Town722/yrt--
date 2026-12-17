using System;
using System.Collections.Generic;
using UnityEngine;

namespace PatrolV2
{
    public class OverlayLine
    {
        public Vector2 a, b;          // normalized viewport coords (0..1, origin top-left)
        public Color32 color;
        public float widthPx320 = 1.5f;
        public bool dashed;
        public float dash = 0.025f;
    }

    public class OverlayPolygon
    {
        public List<Vector2> pts = new List<Vector2>();
        public Color32 color;
    }

    public class OverlayCircle
    {
        public Vector2 c;
        public float radiusNorm;
        public Color32 color;
        public bool filled;
        public bool cross;
    }

    public class OverlayArrow
    {
        public Vector2 a, b;
        public Color32 color;
        public float widthPx320 = 2f;
    }

    public class OverlayModel
    {
        public List<OverlayLine> lines = new List<OverlayLine>();
        public List<OverlayPolygon> polys = new List<OverlayPolygon>();
        public List<OverlayCircle> circles = new List<OverlayCircle>();
        public List<OverlayArrow> arrows = new List<OverlayArrow>();
    }

    public static class PatrolOverlayBuilder
    {
        private const int InputW = 320, InputH = 240;

        private static bool ToNorm(VisionPerception vision, float x, float y, out Vector2 n)
        {
            Vector2 px = vision.ProjectGroundToInput(x, y);
            if (px.x < -1000f) { n = Vector2.zero; return false; }
            n = new Vector2(px.x / InputW, px.y / InputH);
            return true;
        }

        private static Color32 C(int r, int g, int b, int a = 255) { return new Color32((byte)r, (byte)g, (byte)b, (byte)a); }

        public static OverlayModel Build(PerceptionFrame frame, PlannerResult plan, VehiclePhysicsController veh,
            VisionPerception vision, Vector2 lookahead, List<Vector2> predictedPath, bool showEdges = true)
        {
            var m = new OverlayModel();
            if (vision == null || frame == null) return m;

            // 1) Swept band of planned trajectory (behind other strokes).
            if (plan != null && plan.valid && !plan.stop && plan.path != null && plan.path.Count >= 2 && veh != null && veh.profile != null)
            {
                float halfW = veh.profile.track * 0.5f + veh.profile.tireWidth * 0.5f + 0.02f;
                List<Vector2> lp = OffsetPath(plan.path, halfW);
                List<Vector2> rp = OffsetPath(plan.path, -halfW);
                for (int i = 0; i < plan.path.Count - 1; i++)
                {
                    Vector2 a = Vector2.zero, b = Vector2.zero, c = Vector2.zero, d = Vector2.zero;
                    bool ok = ToNorm(vision, lp[i].x, lp[i].y, out a) &&
                              ToNorm(vision, lp[i + 1].x, lp[i + 1].y, out b) &&
                              ToNorm(vision, rp[i + 1].x, rp[i + 1].y, out c) &&
                              ToNorm(vision, rp[i].x, rp[i].y, out d);
                    if (!ok) continue;
                    var poly = new OverlayPolygon { color = C(40, 220, 235, 46) };
                    poly.pts.Add(a); poly.pts.Add(b); poly.pts.Add(c); poly.pts.Add(d);
                    m.polys.Add(poly);
                }
            }

            // 2) Detected BEV left/right edges (green).
            if (showEdges)
            {
                AddPolyline(m, vision, frame.leftEdge, C(70, 235, 110), 1.7f, false);
                AddPolyline(m, vision, frame.rightEdge, C(70, 235, 110), 1.7f, false);
            }

            // 3) Visual center curve (white dashed).
            AddPolyline(m, vision, frame.center, C(245, 248, 255, 235), 1.6f, true);

            // 4) Planned trajectory (cyan solid).
            if (plan != null && plan.valid && !plan.stop && plan.path != null)
            {
                List<Vector2> pathFrom06 = new List<Vector2>();
                foreach (var p in plan.path) if (p.x >= 0.35f) pathFrom06.Add(p);
                AddPolyline(m, vision, pathFrom06, C(35, 230, 250), 2.4f, false);
            }

            // 5) Predicted path from actual steering (orange dashed).
            if (predictedPath != null && predictedPath.Count >= 2)
            {
                AddPolyline(m, vision, predictedPath, C(255, 165, 55, 240), 2.0f, true, 0.028f);
            }

            // 6) Lookahead point (yellow circle + arrow from origin).
            if (plan != null && plan.valid && !plan.stop && lookahead.sqrMagnitude > 0.01f)
            {
                Vector2 lpN;
                if (ToNorm(vision, lookahead.x, lookahead.y, out lpN))
                {
                    m.circles.Add(new OverlayCircle { c = lpN, radiusNorm = 0.022f, color = C(255, 225, 50), filled = false });
                    m.circles.Add(new OverlayCircle { c = lpN, radiusNorm = 0.006f, color = C(255, 240, 140), filled = true });
                }
                Vector2 orgN;
                if (ToNorm(vision, 0.35f, 0f, out orgN))
                {
                    m.arrows.Add(new OverlayArrow { a = orgN, b = lpN, color = C(255, 225, 50, 230), widthPx320 = 1.7f });
                }
            }

            // 7) Junction candidate marker (violet diamond/circle).
            if (plan != null && plan.activeJunction != null)
            {
                Vector2 jn, jn2;
                float x = Mathf.Clamp(plan.activeJunction.xStart, 0.6f, 5.8f);
                if (ToNorm(vision, x, 0f, out jn))
                {
                    m.circles.Add(new OverlayCircle { c = jn, radiusNorm = 0.024f, color = C(185, 120, 255), filled = false });
                }
                if (ToNorm(vision, x, 1.15f, out jn2)) m.circles.Add(new OverlayCircle { c = jn2, radiusNorm = 0.008f, color = C(185, 120, 255), filled = true });
            }

            // 8) Red stop marker.
            if (plan != null && plan.stop)
            {
                Vector2 stop = new Vector2(0.55f, 0f);
                if (frame.stopActive) stop = new Vector2(Mathf.Max(0.45f, frame.stopPoint.x), frame.stopPoint.y);
                Vector2 sn;
                if (ToNorm(vision, stop.x, stop.y, out sn))
                {
                    m.circles.Add(new OverlayCircle { c = sn, radiusNorm = 0.032f, color = C(255, 55, 55), filled = false, cross = true });
                    m.circles.Add(new OverlayCircle { c = sn, radiusNorm = 0.011f, color = C(255, 80, 80), filled = true });
                }
            }
            return m;
        }

        private static void AddPolyline(OverlayModel m, VisionPerception vision, List<Vector2> pts, Color32 col, float width, bool dashed, float dash = 0.025f)
        {
            if (pts == null || pts.Count < 2) return;
            Vector2 prevN = Vector2.zero;
            bool havePrev = false;
            foreach (var p in pts)
            {
                Vector2 n;
                bool ok = ToNorm(vision, p.x, p.y, out n);
                if (!ok)
                {
                    havePrev = false;
                    continue;
                }
                if (havePrev)
                {
                    m.lines.Add(new OverlayLine { a = prevN, b = n, color = col, widthPx320 = width, dashed = dashed, dash = dash });
                }
                prevN = n;
                havePrev = true;
            }
        }

        public static List<Vector2> OffsetPath(List<Vector2> path, float offset)
        {
            var res = new List<Vector2>(path.Count);
            for (int i = 0; i < path.Count; i++)
            {
                Vector2 a = path[Mathf.Max(0, i - 1)];
                Vector2 b = path[Mathf.Min(path.Count - 1, i + 1)];
                Vector2 t = b - a;
                if (t.sqrMagnitude < 1e-6f) { res.Add(path[i]); continue; }
                t.Normalize();
                // left normal in (x forward, y left) coords.
                Vector2 n = new Vector2(-t.y, t.x);
                res.Add(path[i] + n * offset);
            }
            return res;
        }

        public static List<Vector2> BuildPredictedPath(VehiclePhysicsController veh, float distance = 4.2f, float ds = 0.18f)
        {
            var pts = new List<Vector2>();
            if (veh == null || veh.profile == null) return pts;
            float k = Mathf.Tan(Mathf.Clamp(veh.steerActualRad, -1.2f, 1.2f)) / Mathf.Max(0.1f, veh.profile.wheelbase);
            Vector2 pos = new Vector2(0.35f, 0f);
            float heading = 0f;
            pts.Add(pos);
            float travelled = 0f;
            while (travelled < distance)
            {
                float hMid = heading + 0.5f * k * ds;
                pos += new Vector2(Mathf.Cos(hMid), Mathf.Sin(hMid)) * ds;
                heading += k * ds;
                travelled += ds;
                pts.Add(pos);
                if (Mathf.Abs(pos.y) > 4.5f) break;
            }
            return pts;
        }
    }

    /// <summary>把 OverlayModel 光栅化到 960x720 未压缩 RGB 顶行图像，用于单帧冻结导出。</summary>
    public static class OverlayRasterizer
    {
        public static void DrawModel(byte[] rgb, int w, int h, OverlayModel m)
        {
            if (rgb == null || m == null) return;
            foreach (var poly in m.polys)
            {
                if (poly.pts.Count >= 3) FillPolygon(rgb, w, h, poly.pts, poly.color);
            }
            foreach (var line in m.lines)
            {
                if (line.dashed) DrawDashed(rgb, w, h, line);
                else DrawThickLine(rgb, w, h, ToPx(line.a, w, h), ToPx(line.b, w, h), ScaleWidth(line.widthPx320, w), line.color);
            }
            foreach (var arrow in m.arrows)
            {
                Vector2 a = ToPx(arrow.a, w, h), b = ToPx(arrow.b, w, h);
                DrawThickLine(rgb, w, h, a, b, ScaleWidth(arrow.widthPx320, w), arrow.color);
                DrawArrowHead(rgb, w, h, a, b, ScaleWidth(arrow.widthPx320, w) + 1f, arrow.color);
            }
            foreach (var c in m.circles)
            {
                Vector2 p = ToPx(c.c, w, h);
                float r = c.radiusNorm * w;
                if (c.filled) FillCircle(rgb, w, h, p, r, c.color);
                else DrawCircle(rgb, w, h, p, r, Mathf.Max(2f, w / 320f * 1.8f), c.color);
                if (c.cross)
                {
                    float d = r * 0.7f;
                    DrawThickLine(rgb, w, h, p + new Vector2(-d, -d), p + new Vector2(d, d), Mathf.Max(3f, w / 320f * 2.2f), c.color);
                    DrawThickLine(rgb, w, h, p + new Vector2(-d, d), p + new Vector2(d, -d), Mathf.Max(3f, w / 320f * 2.2f), c.color);
                }
            }
        }

        private static Vector2 ToPx(Vector2 n, int w, int h) { return new Vector2(n.x * w, n.y * h); }
        private static float ScaleWidth(float px320, int w) { return Mathf.Max(1.5f, px320 * w / 320f * 0.72f); }

        private static void Blend(byte[] rgb, int w, int h, int x, int y, Color32 c)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            int i = (y * w + x) * 3;
            float a = c.a / 255f;
            float ia = 1f - a;
            rgb[i] = (byte)Mathf.Clamp(rgb[i] * ia + c.r * a, 0f, 255f);
            rgb[i + 1] = (byte)Mathf.Clamp(rgb[i + 1] * ia + c.g * a, 0f, 255f);
            rgb[i + 2] = (byte)Mathf.Clamp(rgb[i + 2] * ia + c.b * a, 0f, 255f);
        }

        private static void DrawThickLine(byte[] rgb, int w, int h, Vector2 a, Vector2 b, float thickness, Color32 col)
        {
            float len = Vector2.Distance(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(len * 1.5f));
            float half = Mathf.Max(0.6f, thickness * 0.5f);
            int r = Mathf.CeilToInt(half + 0.5f);
            for (int s = 0; s <= steps; s++)
            {
                Vector2 p = Vector2.Lerp(a, b, s / (float)steps);
                int cx = Mathf.RoundToInt(p.x), cy = Mathf.RoundToInt(p.y);
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (dx * dx + dy * dy <= half * half + 0.3f) Blend(rgb, w, h, cx + dx, cy + dy, col);
                    }
                }
            }
        }

        private static void DrawDashed(byte[] rgb, int w, int h, OverlayLine line)
        {
            Vector2 a = ToPx(line.a, w, h), b = ToPx(line.b, w, h);
            float len = Vector2.Distance(a, b);
            if (len < 0.5f) return;
            float dashLen = Mathf.Max(4f, line.dash * w * 1.6f);
            float gap = dashLen * 0.65f;
            Vector2 dir = (b - a) / len;
            float pos = 0f;
            float thick = ScaleWidth(line.widthPx320, w);
            while (pos < len)
            {
                float e = Mathf.Min(len, pos + dashLen);
                DrawThickLine(rgb, w, h, a + dir * pos, a + dir * e, thick, line.color);
                pos = e + gap;
            }
        }

        private static void DrawArrowHead(byte[] rgb, int w, int h, Vector2 a, Vector2 b, float size, Color32 col)
        {
            Vector2 dir = (b - a);
            if (dir.sqrMagnitude < 1e-4f) return;
            dir.Normalize();
            Vector2 n = new Vector2(-dir.y, dir.x);
            Vector2 p1 = b - dir * (size * 3f) + n * (size * 1.8f);
            Vector2 p2 = b - dir * (size * 3f) - n * (size * 1.8f);
            DrawThickLine(rgb, w, h, b, p1, size, col);
            DrawThickLine(rgb, w, h, b, p2, size, col);
        }

        private static void DrawCircle(byte[] rgb, int w, int h, Vector2 c, float rad, float thick, Color32 col)
        {
            int steps = Mathf.Max(24, Mathf.CeilToInt(rad * 2.2f));
            Vector2 prev = c + new Vector2(rad, 0f);
            for (int i = 1; i <= steps; i++)
            {
                float ang = i * Mathf.PI * 2f / steps;
                Vector2 p = c + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rad;
                DrawThickLine(rgb, w, h, prev, p, thick, col);
                prev = p;
            }
        }

        private static void FillCircle(byte[] rgb, int w, int h, Vector2 c, float rad, Color32 col)
        {
            int r = Mathf.CeilToInt(rad);
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (dx * dx + dy * dy <= rad * rad) Blend(rgb, w, h, Mathf.RoundToInt(c.x) + dx, Mathf.RoundToInt(c.y) + dy, col);
                }
        }

        private static void FillPolygon(byte[] rgb, int w, int h, List<Vector2> pts, Color32 col)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            var px = new Vector2[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                px[i] = new Vector2(pts[i].x * w, pts[i].y * h);
                if (!IsFinite(px[i].x) || !IsFinite(px[i].y)) return;
                minX = Mathf.Min(minX, px[i].x); maxX = Mathf.Max(maxX, px[i].x);
                minY = Mathf.Min(minY, px[i].y); maxY = Mathf.Max(maxY, px[i].y);
            }
            int y0 = Mathf.Clamp(Mathf.FloorToInt(minY), 0, h - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(maxY), 0, h - 1);
            int x0 = Mathf.Clamp(Mathf.FloorToInt(minX), 0, w - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(maxX), 0, w - 1);
            if (x1 - x0 > w * 1.2f || y1 - y0 > h * 1.2f) return;
            var xs = new List<float>();
            for (int y = y0; y <= y1; y++)
            {
                xs.Clear();
                float fy = y + 0.5f;
                for (int i = 0; i < px.Length; i++)
                {
                    Vector2 a = px[i], b = px[(i + 1) % px.Length];
                    if ((a.y <= fy && b.y > fy) || (b.y <= fy && a.y > fy))
                    {
                        float t = (fy - a.y) / (b.y - a.y);
                        xs.Add(a.x + t * (b.x - a.x));
                    }
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    int sx = Mathf.Clamp(Mathf.CeilToInt(xs[k] - 0.5f), 0, w - 1);
                    int ex = Mathf.Clamp(Mathf.FloorToInt(xs[k + 1] - 0.5f), 0, w - 1);
                    for (int x = sx; x <= ex; x++) Blend(rgb, w, h, x, y, col);
                }
            }
        }

        private static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }
    }
}