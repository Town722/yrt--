using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace PatrolV2.EditorTools
{
    public static class PatrolVehicleFactory
    {
        // Submesh / material indices for body: paint, graphite, metal, rubber, glass, light, accent, tail
        private const int PAINT = 0, GRAPH = 1, METAL = 2, RUBBER = 3, GLASS = 4, LIGHT = 5, ACCENT = 6, TAIL = 7, WHITE = 8;
        private const float R = 0.127f, T = 0.595f, L = 0.525f;

        private static void Box(MB mb, int sub, float x, float y, float z, float sx, float sy, float sz, Quaternion? rot = null, float uv = 3f)
        {
            mb.AddBox(new Vector3(x, y, z), new Vector3(sx, sy, sz), Color.white, sub, rot, uv);
        }

        private static void Cyl(MB mb, int sub, Vector3 a, Vector3 b, float r0, float r1, int seg = 12, bool caps = true)
        {
            mb.AddCylinder(a, b, r0, r1, seg, Color.white, sub, caps, caps);
        }

        public static Mesh BuildWheelMesh(string assetPath)
        {
            var mb = new MB(4); // 0 rubber, 1 metal rim, 2 graphite hub/spoke, 3 paint accent
            // Tire carcass: unit radius=1, unit width along X (-0.5..0.5).
            mb.AddCylinder(new Vector3(-0.5f, 0, 0), new Vector3(0.5f, 0, 0), 1.0f, 1.0f, 28, Color.white, 0, false, false, 2f);
            // Tire side walls (ring from inner rim 0.58 to tread 0.96).
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * 0.5f;
                for (int i = 0; i < 28; i++)
                {
                    float a0 = i * Mathf.PI * 2f / 28f, a1 = (i + 1) * Mathf.PI * 2f / 28f;
                    Vector3 dir0 = new Vector3(0, Mathf.Cos(a0), Mathf.Sin(a0));
                    Vector3 dir1 = new Vector3(0, Mathf.Cos(a1), Mathf.Sin(a1));
                    Vector3 pInner0 = new Vector3(x, 0, 0) + dir0 * 0.58f, pInner1 = new Vector3(x, 0, 0) + dir1 * 0.58f;
                    Vector3 pOuter0 = new Vector3(x, 0, 0) + dir0 * 0.985f, pOuter1 = new Vector3(x, 0, 0) + dir1 * 0.985f;
                    mb.AddQuad(0, pInner0, pOuter0, pOuter1, pInner1, Color.white, new Vector3(side, 0, 0),
                        new Vector2(0.1f, i / 28f), new Vector2(0.22f, i / 28f), new Vector2(0.22f, (i + 1) / 28f), new Vector2(0.1f, (i + 1) / 28f));
                }
            }
            // Tread lugs around circumference.
            for (int i = 0; i < 20; i++)
            {
                float ang = i * Mathf.PI * 2f / 20f;
                Vector3 pos = new Vector3(i % 2 == 0 ? 0.0f : 0.04f, Mathf.Cos(ang), Mathf.Sin(ang)) * 0.985f;
                pos.x = 0f;
                Quaternion q = Quaternion.AngleAxis(ang * Mathf.Rad2Deg, Vector3.right);
                mb.AddBox(pos, new Vector3(0.96f, 0.05f, 0.10f), Color.white, 0, q, 2f);
                // shoulder lugs alternating offsets
                Vector3 p2 = new Vector3(0, Mathf.Cos(ang + 0.14f), Mathf.Sin(ang + 0.14f)) * 0.965f;
                p2.x = (i % 2 == 0) ? -0.4f : 0.4f;
                mb.AddBox(p2, new Vector3(0.16f, 0.045f, 0.08f), Color.white, 0, Quaternion.AngleAxis((ang + 0.14f) * Mathf.Rad2Deg, Vector3.right), 2f);
            }
            // Rim barrel & faces.
            mb.AddCylinder(new Vector3(-0.44f, 0, 0), new Vector3(0.44f, 0, 0), 0.60f, 0.60f, 24, Color.white, 1, false, false, 2f);
            mb.AddCylinder(new Vector3(0.40f, 0, 0), new Vector3(0.46f, 0, 0), 0.61f, 0.55f, 24, Color.white, 1, false, true, 2f);
            mb.AddCylinder(new Vector3(-0.46f, 0, 0), new Vector3(-0.40f, 0, 0), 0.55f, 0.61f, 24, Color.white, 1, true, false, 2f);
            // Spokes on both sides.
            for (int side = -1; side <= 1; side += 2)
            {
                float sx = side * 0.23f;
                for (int s = 0; s < 5; s++)
                {
                    float deg = s * 72f + (side > 0 ? 0f : 36f);
                    Vector3 radial = Quaternion.AngleAxis(deg, Vector3.right) * Vector3.up;
                    Quaternion q = Quaternion.AngleAxis(deg, Vector3.right);
                    mb.AddBox(new Vector3(sx, 0, 0) + radial * 0.39f, new Vector3(0.055f, 0.50f, 0.105f), Color.white, 2, q, 2f);
                }
                // Hub cap and bolts.
                mb.AddCylinder(new Vector3(side * 0.20f, 0, 0), new Vector3(side * 0.30f, 0, 0), 0.17f, 0.14f, 16, Color.white, 2, true, true, 2f);
                for (int b = 0; b < 5; b++)
                {
                    float deg = b * 72f;
                    Vector3 radial = Quaternion.AngleAxis(deg, Vector3.right) * Vector3.up;
                    mb.AddCylinder(new Vector3(side * 0.255f, 0, 0) + radial * 0.47f, new Vector3(side * 0.285f, 0, 0) + radial * 0.47f, 0.032f, 0.032f, 8, Color.white, 1, true, true, 2f);
                }
                // Orange rim accent ring (8 short segments).
                for (int k = 0; k < 8; k++)
                {
                    float deg = k * 45f;
                    Quaternion q = Quaternion.AngleAxis(deg, Vector3.right);
                    Vector3 radial = q * Vector3.up;
                    mb.AddBox(new Vector3(side * 0.265f, 0, 0) + radial * 0.68f, new Vector3(0.03f, 0.055f, 0.16f), Color.white, 3, q, 2f);
                }
            }
            return SaveMesh(mb.ToMesh("Wheel_V2_Unit"), assetPath);
        }

        private static Mesh SaveMesh(Mesh mesh, string assetPath)
        {
            PatrolTexLib.EnsureDir(System.IO.Path.GetDirectoryName(assetPath).Replace("\\", "/"));
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(mesh);
                return existing;
            }
            AssetDatabase.CreateAsset(mesh, assetPath);
            return mesh;
        }

        private static void AddFender(MB mb, float cx, float cz, float width, int sub, float arcDeg0 = 18f, float arcDeg1 = 162f, int seg = 7)
        {
            float rad = R + 0.055f;
            float x0 = cx - width * 0.5f, x1 = cx + width * 0.5f;
            for (int i = 0; i < seg; i++)
            {
                float d0 = Mathf.Lerp(arcDeg0, arcDeg1, i / (float)seg) * Mathf.Deg2Rad;
                float d1 = Mathf.Lerp(arcDeg0, arcDeg1, (i + 1) / (float)seg) * Mathf.Deg2Rad;
                Vector3 dir0 = new Vector3(0, Mathf.Sin(d0), Mathf.Cos(d0));
                Vector3 dir1 = new Vector3(0, Mathf.Sin(d1), Mathf.Cos(d1));
                Vector3 c = new Vector3(cx, R, cz);
                Vector3 a = c + dir0 * rad + new Vector3(-width * 0.5f, 0, 0);
                Vector3 b = c + dir0 * rad + new Vector3(width * 0.5f, 0, 0);
                Vector3 cc = c + dir1 * rad + new Vector3(width * 0.5f, 0, 0);
                Vector3 d = c + dir1 * rad + new Vector3(-width * 0.5f, 0, 0);
                Vector3 hint = (dir0 + dir1) * 0.5f;
                mb.AddQuad(sub, a, b, cc, d, Color.white, hint,
                    new Vector2(0, i / (float)seg), new Vector2(1, i / (float)seg), new Vector2(1, (i + 1) / (float)seg), new Vector2(0, (i + 1) / (float)seg));
                // side lip hanging down 0.025
                Vector3 lipA = a + dir0 * 0.022f, lipB = d + dir1 * 0.022f;
                mb.AddQuad(sub, a, lipA, lipB, d, Color.white, new Vector3(-1, 0, 0) + Vector3.down * 0.3f);
                Vector3 lipC = b + dir0 * 0.022f, lipD = cc + dir1 * 0.022f;
                mb.AddQuad(sub, b, cc, lipD, lipC, Color.white, new Vector3(1, 0, 0) + Vector3.down * 0.3f);
            }
            // fender bracket tubes to chassis
            Cyl(mb, GRAPH, new Vector3(Mathf.Sign(cx) * 0.18f, 0.26f, cz), new Vector3(cx - Mathf.Sign(cx) * 0.07f, R + 0.06f, cz), 0.012f, 0.012f, 8);
        }

        private static void BuildSuspensionLOD0(MB mb, float sx, float sz)
        {
            float hx = Mathf.Sign(sx);
            float xWheel = sx * (T * 0.5f), zWheel = sz * (L * 0.5f) * 1.0f;
            // Actually wheelbase L is total; half = 0.2625; use L*0.5.
            float halfL = L * 0.5f;
            zWheel = sz * halfL;
            // Lower A-arm tubes.
            Cyl(mb, GRAPH, new Vector3(hx * 0.16f, 0.14f, zWheel - 0.08f), new Vector3(sx * 0.25f, 0.115f, zWheel), 0.013f, 0.013f, 8);
            Cyl(mb, GRAPH, new Vector3(hx * 0.16f, 0.14f, zWheel + 0.08f), new Vector3(sx * 0.25f, 0.115f, zWheel), 0.013f, 0.013f, 8);
            // Upper arm.
            Cyl(mb, METAL, new Vector3(hx * 0.19f, 0.245f, zWheel - 0.05f), new Vector3(sx * 0.255f, 0.175f, zWheel), 0.011f, 0.011f, 8);
            Cyl(mb, METAL, new Vector3(hx * 0.19f, 0.245f, zWheel + 0.05f), new Vector3(sx * 0.255f, 0.175f, zWheel), 0.011f, 0.011f, 8);
            // Coilover: orange coil + metal damper.
            Vector3 top = new Vector3(hx * 0.215f, 0.31f, zWheel);
            Vector3 bot = new Vector3(sx * 0.255f, 0.135f, zWheel);
            Vector3 midHi = Vector3.Lerp(top, bot, 0.18f), midLo = Vector3.Lerp(top, bot, 0.72f);
            Cyl(mb, METAL, top, bot, 0.008f, 0.008f, 8);
            Cyl(mb, PAINT, midHi, midLo, 0.026f, 0.026f, 12, true);
            Cyl(mb, METAL, midHi + (midHi - midLo).normalized * 0.012f, midHi + (midHi - midLo).normalized * 0.028f, 0.034f, 0.034f, 12, true);
            Cyl(mb, GRAPH, midLo, midLo + (bot - top).normalized * 0.045f, 0.022f, 0.022f, 12, true);
            // Steering tie rod for front wheels.
            if (sz > 0)
            {
                Cyl(mb, METAL, new Vector3(hx * 0.175f, 0.175f, zWheel - 0.03f), new Vector3(sx * 0.245f, 0.155f, zWheel - 0.03f), 0.009f, 0.009f, 8);
                // hub carrier block
                mb.AddBox(new Vector3(sx * 0.262f, R, zWheel), new Vector3(0.045f, 0.11f, 0.065f), Color.white, GRAPH, null, 3f);
            }
            else
            {
                // drive shaft to rear hub
                Cyl(mb, METAL, new Vector3(hx * 0.16f, R, zWheel), new Vector3(sx * 0.252f, R, zWheel), 0.020f, 0.020f, 10);
                mb.AddCylinder(new Vector3(sx * 0.258f, R, zWheel), new Vector3(sx * 0.272f, R, zWheel), 0.036f, 0.036f, 12, Color.white, METAL, true, true, 3f);
            }
        }

        public static Mesh BuildBodyLOD0(string assetPath)
        {
            var mb = new MB(8);
            float halfT = T * 0.5f, halfL = L * 0.5f;
            // --- chassis frame ---
            Box(mb, GRAPH, -0.165f, 0.155f, -0.01f, 0.052f, 0.058f, 0.86f);
            Box(mb, GRAPH, 0.165f, 0.155f, -0.01f, 0.052f, 0.058f, 0.86f);
            for (int i = 0; i < 4; i++)
            {
                float z = -0.36f + i * 0.23f;
                Box(mb, GRAPH, 0, 0.155f, z, 0.38f, 0.045f, 0.055f);
            }
            // skid plate with ribs
            Box(mb, GRAPH, 0, 0.088f, 0.02f, 0.36f, 0.026f, 0.62f);
            Box(mb, METAL, -0.09f, 0.070f, 0.02f, 0.028f, 0.012f, 0.56f);
            Box(mb, METAL, 0.09f, 0.070f, 0.02f, 0.028f, 0.012f, 0.56f);
            Box(mb, GRAPH, 0, 0.105f, 0.41f, 0.34f, 0.028f, 0.14f, Quaternion.Euler(-18f, 0, 0));
            // side rock sliders
            Box(mb, GRAPH, -0.247f, 0.168f, -0.01f, 0.048f, 0.05f, 0.64f);
            Box(mb, GRAPH, 0.247f, 0.168f, -0.01f, 0.048f, 0.05f, 0.64f);
            Box(mb, METAL, -0.274f, 0.168f, -0.01f, 0.012f, 0.028f, 0.52f);
            Box(mb, METAL, 0.274f, 0.168f, -0.01f, 0.012f, 0.028f, 0.52f);

            // --- battery pack & straps ---
            Box(mb, GRAPH, 0, 0.252f, -0.045f, 0.34f, 0.145f, 0.40f);
            Box(mb, ACCENT, 0, 0.327f, 0.02f, 0.16f, 0.008f, 0.13f);
            Box(mb, PAINT, 0, 0.329f, 0.02f, 0.09f, 0.006f, 0.07f);
            Box(mb, METAL, -0.105f, 0.334f, -0.045f, 0.036f, 0.016f, 0.425f);
            Box(mb, METAL, 0.105f, 0.334f, -0.045f, 0.036f, 0.016f, 0.425f);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    mb.AddCylinder(new Vector3(sx * 0.15f, 0.330f, -0.045f + sz * 0.18f), new Vector3(sx * 0.15f, 0.342f, -0.045f + sz * 0.18f), 0.014f, 0.014f, 8, Color.white, METAL, true, true, 3f);
            // cooling fins / electronics under deck (rear)
            Box(mb, GRAPH, 0, 0.335f, -0.30f, 0.28f, 0.065f, 0.15f);
            for (int i = 0; i < 5; i++) Box(mb, METAL, -0.10f + i * 0.05f, 0.372f, -0.30f, 0.014f, 0.02f, 0.13f);
            // --- top deck ---
            Box(mb, GRAPH, 0, 0.347f, 0.02f, 0.455f, 0.026f, 0.59f);
            // orange side skirts with vents
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Box(mb, PAINT, sx * 0.235f, 0.288f, -0.02f, 0.042f, 0.11f, 0.50f);
                for (int i = 0; i < 4; i++)
                    Box(mb, GRAPH, sx * 0.258f, 0.292f, -0.20f + i * 0.115f, 0.008f, 0.045f, 0.062f);
                Box(mb, ACCENT, sx * 0.239f, 0.344f, -0.02f, 0.044f, 0.012f, 0.42f);
            }
            // front hood & rear cover panels (orange)
            Box(mb, PAINT, 0, 0.378f, 0.355f, 0.40f, 0.038f, 0.20f, Quaternion.Euler(-4f, 0, 0));
            Box(mb, GRAPH, 0, 0.360f, 0.232f, 0.40f, 0.02f, 0.06f);
            Box(mb, PAINT, 0, 0.372f, -0.315f, 0.41f, 0.038f, 0.15f);
            Box(mb, ACCENT, 0, 0.392f, 0.355f, 0.06f, 0.006f, 0.16f);
            Box(mb, GRAPH, -0.16f, 0.398f, 0.355f, 0.04f, 0.008f, 0.14f);
            Box(mb, GRAPH, 0.16f, 0.398f, 0.355f, 0.04f, 0.008f, 0.14f);
            // --- front & rear bumpers ---
            Box(mb, PAINT, 0, 0.205f, 0.475f, 0.47f, 0.065f, 0.085f);
            Box(mb, GRAPH, 0, 0.252f, 0.48f, 0.34f, 0.035f, 0.075f);
            Box(mb, PAINT, 0, 0.21f, -0.475f, 0.47f, 0.062f, 0.075f);
            Box(mb, GRAPH, 0, 0.165f, 0.435f, 0.36f, 0.06f, 0.12f, Quaternion.Euler(-25f, 0, 0));
            // front bull bar
            Cyl(mb, METAL, new Vector3(-0.24f, 0.285f, 0.528f), new Vector3(0.24f, 0.285f, 0.528f), 0.016f, 0.016f, 10);
            Cyl(mb, METAL, new Vector3(-0.20f, 0.19f, 0.528f), new Vector3(-0.20f, 0.285f, 0.528f), 0.014f, 0.014f, 10);
            Cyl(mb, METAL, new Vector3(0.20f, 0.19f, 0.528f), new Vector3(0.20f, 0.285f, 0.528f), 0.014f, 0.014f, 10);
            Cyl(mb, METAL, new Vector3(-0.20f, 0.19f, 0.528f), new Vector3(0, 0.19f, 0.528f), 0.014f, 0.014f, 10);
            Cyl(mb, METAL, new Vector3(0, 0.19f, 0.528f), new Vector3(0.20f, 0.19f, 0.528f), 0.014f, 0.014f, 10);
            // tow hook
            Box(mb, PAINT, 0, 0.19f, 0.535f, 0.055f, 0.036f, 0.045f);
            Cyl(mb, TAIL, new Vector3(-0.03f, 0.19f, 0.562f), new Vector3(0.03f, 0.19f, 0.562f), 0.011f, 0.011f, 8);
            // rear tow hook
            Box(mb, PAINT, 0, 0.185f, -0.525f, 0.05f, 0.032f, 0.035f);
            // --- fenders ---
            AddFender(mb, -halfT, halfL, 0.18f, PAINT);
            AddFender(mb, halfT, halfL, 0.18f, PAINT);
            AddFender(mb, -halfT, -halfL, 0.18f, PAINT);
            AddFender(mb, halfT, -halfL, 0.18f, PAINT);

            // --- camera mast & housing (camera optical center is root-local (0, 0.55, 0.70)) ---
            mb.AddCylinder(new Vector3(0, 0.365f, 0.30f), new Vector3(0, 0.405f, 0.30f), 0.052f, 0.042f, 16, Color.white, METAL, true, true, 3f);
            Cyl(mb, GRAPH, new Vector3(0, 0.405f, 0.30f), new Vector3(0, 0.70f, 0.30f), 0.018f, 0.016f, 12);
            Cyl(mb, METAL, new Vector3(0, 0.70f, 0.30f), new Vector3(0, 0.592f, 0.668f), 0.015f, 0.013f, 12);
            Cyl(mb, METAL, new Vector3(0, 0.70f, 0.30f), new Vector3(0, 0.67f, 0.24f), 0.011f, 0.011f, 8); // brace
            // camera housing (top slightly above optical center at y=0.55)
            Box(mb, GRAPH, 0, 0.552f, 0.70f, 0.086f, 0.064f, 0.072f);
            Box(mb, GRAPH, 0, 0.587f, 0.70f, 0.10f, 0.012f, 0.082f); // sun shield
            Box(mb, PAINT, 0, 0.552f, 0.662f, 0.09f, 0.044f, 0.012f); // orange rear cap
            Cyl(mb, GRAPH, new Vector3(0, 0.55f, 0.735f), new Vector3(0, 0.55f, 0.752f), 0.026f, 0.027f, 16);
            Cyl(mb, GLASS, new Vector3(0, 0.55f, 0.750f), new Vector3(0, 0.55f, 0.762f), 0.020f, 0.018f, 16);
            // LED ring / indicator
            Box(mb, LIGHT, 0.028f, 0.571f, 0.738f, 0.016f, 0.008f, 0.006f);
            Box(mb, LIGHT, -0.012f, 0.571f, 0.738f, 0.008f, 0.008f, 0.006f);
            // cable from mast to body
            mb.AddTube(new[] { new Vector3(0.028f, 0.43f, 0.30f), new Vector3(0.06f, 0.40f, 0.24f), new Vector3(0.08f, 0.355f, 0.12f) }, 0.007f, 6, Color.white, RUBBER);

            // --- headlights & taillights ---
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Cyl(mb, GRAPH, new Vector3(sx * 0.145f, 0.375f, 0.445f), new Vector3(sx * 0.145f, 0.375f, 0.468f), 0.036f, 0.033f, 16);
                Cyl(mb, LIGHT, new Vector3(sx * 0.145f, 0.375f, 0.466f), new Vector3(sx * 0.145f, 0.375f, 0.475f), 0.029f, 0.027f, 16);
                Cyl(mb, GRAPH, new Vector3(sx * 0.15f, 0.36f, -0.388f), new Vector3(sx * 0.15f, 0.36f, -0.406f), 0.03f, 0.028f, 14);
                Cyl(mb, TAIL, new Vector3(sx * 0.15f, 0.36f, -0.404f), new Vector3(sx * 0.15f, 0.36f, -0.412f), 0.023f, 0.021f, 14);
            }
            Box(mb, ACCENT, 0, 0.292f, -0.514f, 0.17f, 0.045f, 0.01f);
            Box(mb, GRAPH, 0, 0.292f, -0.521f, 0.13f, 0.028f, 0.006f);
            Box(mb, TAIL, 0, 0.31f, -0.393f, 0.26f, 0.012f, 0.01f);

            // --- suspension & drive for 4 corners ---
            BuildSuspensionLOD0(mb, -halfT, 1f);
            BuildSuspensionLOD0(mb, halfT, 1f);
            BuildSuspensionLOD0(mb, -halfT, -1f);
            BuildSuspensionLOD0(mb, halfT, -1f);
            // steering rack
            Cyl(mb, GRAPH, new Vector3(-0.17f, 0.175f, 0.225f), new Vector3(0.17f, 0.175f, 0.225f), 0.020f, 0.020f, 10);
            Box(mb, METAL, 0, 0.19f, 0.225f, 0.10f, 0.07f, 0.07f);
            // rear motors & gearboxes
            Cyl(mb, GRAPH, new Vector3(-0.21f, 0.19f, -0.21f), new Vector3(-0.08f, 0.19f, -0.21f), 0.048f, 0.048f, 16);
            Cyl(mb, METAL, new Vector3(-0.075f, 0.19f, -0.21f), new Vector3(-0.01f, 0.19f, -0.21f), 0.042f, 0.035f, 16);
            Cyl(mb, GRAPH, new Vector3(0.21f, 0.19f, -0.21f), new Vector3(0.08f, 0.19f, -0.21f), 0.048f, 0.048f, 16);
            Cyl(mb, METAL, new Vector3(0.075f, 0.19f, -0.21f), new Vector3(0.01f, 0.19f, -0.21f), 0.042f, 0.035f, 16);
            Box(mb, METAL, -0.155f, 0.172f, -0.24f, 0.075f, 0.115f, 0.125f);
            Box(mb, METAL, 0.155f, 0.172f, -0.24f, 0.075f, 0.115f, 0.125f);
            // cables
            mb.AddTube(new[] { new Vector3(-0.14f, 0.25f, 0.14f), new Vector3(-0.19f, 0.22f, -0.04f), new Vector3(-0.16f, 0.205f, -0.17f) }, 0.009f, 6, Color.white, RUBBER);
            mb.AddTube(new[] { new Vector3(0.14f, 0.25f, 0.14f), new Vector3(0.19f, 0.22f, -0.04f), new Vector3(0.16f, 0.205f, -0.17f) }, 0.009f, 6, Color.white, RUBBER);
            mb.AddTube(new[] { new Vector3(0.0f, 0.25f, 0.14f), new Vector3(0.0f, 0.30f, 0.20f), new Vector3(0.0f, 0.35f, 0.26f) }, 0.010f, 6, Color.white, RUBBER);

            // --- roof sensors ---
            // lidar
            Cyl(mb, METAL, new Vector3(0, 0.36f, -0.17f), new Vector3(0, 0.405f, -0.17f), 0.055f, 0.052f, 16);
            Cyl(mb, GRAPH, new Vector3(0, 0.405f, -0.17f), new Vector3(0, 0.458f, -0.17f), 0.058f, 0.056f, 20);
            Cyl(mb, PAINT, new Vector3(0, 0.458f, -0.17f), new Vector3(0, 0.468f, -0.17f), 0.058f, 0.052f, 20);
            Cyl(mb, GLASS, new Vector3(0, 0.424f, -0.17f), new Vector3(0, 0.444f, -0.17f), 0.060f, 0.060f, 20, false);
            // GPS dome
            Cyl(mb, GRAPH, new Vector3(-0.15f, 0.36f, -0.30f), new Vector3(-0.15f, 0.375f, -0.30f), 0.024f, 0.024f, 12);
            mb.AddSphere(new Vector3(-0.15f, 0.392f, -0.30f), new Vector3(0.038f, 0.024f, 0.038f), 6, 12, Color.white, ACCENT);
            // whip antenna
            Cyl(mb, GRAPH, new Vector3(0.165f, 0.36f, -0.30f), new Vector3(0.165f, 0.78f, -0.30f), 0.006f, 0.003f, 6);
            mb.AddSphere(new Vector3(0.165f, 0.785f, -0.30f), new Vector3(0.012f, 0.012f, 0.012f), 5, 8, Color.white, PAINT);
            // e-stop
            Cyl(mb, GRAPH, new Vector3(0.13f, 0.36f, -0.115f), new Vector3(0.13f, 0.378f, -0.115f), 0.030f, 0.028f, 14);
            Cyl(mb, PAINT, new Vector3(0.13f, 0.378f, -0.115f), new Vector3(0.13f, 0.392f, -0.115f), 0.036f, 0.032f, 14);
            Cyl(mb, TAIL, new Vector3(0.13f, 0.392f, -0.115f), new Vector3(0.13f, 0.402f, -0.115f), 0.022f, 0.020f, 14);
            // status beacon
            Cyl(mb, METAL, new Vector3(-0.13f, 0.36f, -0.115f), new Vector3(-0.13f, 0.395f, -0.115f), 0.018f, 0.018f, 10);
            Cyl(mb, LIGHT, new Vector3(-0.13f, 0.395f, -0.115f), new Vector3(-0.13f, 0.44f, -0.115f), 0.022f, 0.016f, 10);

            // --- bolts / rivets on panels ---
            for (int i = 0; i < 6; i++)
            {
                float x = (i % 2 == 0 ? -0.17f : 0.17f);
                float z = 0.275f + (i / 2) * 0.075f;
                mb.AddCylinder(new Vector3(x, 0.397f, z), new Vector3(x, 0.405f, z), 0.010f, 0.010f, 8, Color.white, METAL, true, true, 3f);
            }
            for (int i = 0; i < 4; i++)
            {
                float x = (i % 2 == 0 ? -0.145f : 0.145f);
                float z = -0.275f - (i / 2) * 0.075f;
                mb.AddCylinder(new Vector3(x, 0.391f, z), new Vector3(x, 0.399f, z), 0.010f, 0.010f, 8, Color.white, METAL, true, true, 3f);
            }
            return SaveMesh(mb.ToMesh("PatrolBody_V2_LOD0"), assetPath);
        }

        public static Mesh BuildBodyLOD1(string assetPath)
        {
            var mb = new MB(8);
            float halfL = L * 0.5f, halfT = T * 0.5f;
            Box(mb, GRAPH, 0, 0.155f, -0.01f, 0.40f, 0.06f, 0.84f);
            Box(mb, GRAPH, 0, 0.252f, -0.045f, 0.34f, 0.145f, 0.40f);
            Box(mb, GRAPH, 0, 0.347f, 0.02f, 0.455f, 0.03f, 0.59f);
            Box(mb, PAINT, 0, 0.378f, 0.355f, 0.40f, 0.04f, 0.20f, Quaternion.Euler(-4f, 0, 0));
            Box(mb, PAINT, 0, 0.372f, -0.315f, 0.41f, 0.04f, 0.15f);
            Box(mb, PAINT, -0.235f, 0.288f, -0.02f, 0.045f, 0.11f, 0.50f);
            Box(mb, PAINT, 0.235f, 0.288f, -0.02f, 0.045f, 0.11f, 0.50f);
            Box(mb, PAINT, 0, 0.205f, 0.475f, 0.47f, 0.065f, 0.085f);
            Box(mb, PAINT, 0, 0.21f, -0.475f, 0.47f, 0.062f, 0.075f);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    AddFender(mb, sx * halfT, sz * halfL, 0.18f, PAINT, 22f, 158f, 4);
            Cyl(mb, METAL, new Vector3(0, 0.40f, 0.30f), new Vector3(0, 0.70f, 0.30f), 0.017f, 0.016f, 8);
            Cyl(mb, METAL, new Vector3(0, 0.70f, 0.30f), new Vector3(0, 0.592f, 0.668f), 0.014f, 0.013f, 8);
            Box(mb, GRAPH, 0, 0.552f, 0.70f, 0.086f, 0.064f, 0.072f);
            Cyl(mb, GLASS, new Vector3(0, 0.55f, 0.745f), new Vector3(0, 0.55f, 0.760f), 0.022f, 0.020f, 10);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Cyl(mb, LIGHT, new Vector3(sx * 0.145f, 0.375f, 0.462f), new Vector3(sx * 0.145f, 0.375f, 0.475f), 0.030f, 0.028f, 10);
                Cyl(mb, TAIL, new Vector3(sx * 0.15f, 0.36f, -0.400f), new Vector3(sx * 0.15f, 0.36f, -0.412f), 0.025f, 0.023f, 10);
            }
            Cyl(mb, GRAPH, new Vector3(0, 0.36f, -0.17f), new Vector3(0, 0.45f, -0.17f), 0.056f, 0.056f, 12);
            return SaveMesh(mb.ToMesh("PatrolBody_V2_LOD1"), assetPath);
        }

        public static Mesh BuildBodyLOD2(string assetPath)
        {
            var mb = new MB(8);
            Box(mb, GRAPH, 0, 0.20f, 0f, 0.44f, 0.17f, 0.84f);
            Box(mb, PAINT, 0, 0.36f, 0.06f, 0.42f, 0.15f, 0.58f);
            Box(mb, PAINT, 0, 0.24f, 0.47f, 0.47f, 0.10f, 0.10f);
            Box(mb, GRAPH, 0, 0.56f, 0.70f, 0.09f, 0.07f, 0.07f);
            return SaveMesh(mb.ToMesh("PatrolBody_V2_LOD2"), assetPath);
        }

        // V2.3 real vehicle visual (FIELD_AKM_12_8KG): 1:1 dimensions in metres, root origin on ground at rear-axle midpoint.
        // Reference photos: open silver aluminium frame, black battery/compute boxes, 4 corner posts, white GPS dome,
        // front mast with black Orbbec-style stereo camera, rear antennas, small silver-rim wheels with black tyres.
        public static Mesh BuildFieldBodyMesh(string assetPath)
        {
            const float L = 0.4447f, W = 0.3645f, H = 0.2785f;
            const float TR = 0.3212f, WB = 0.3187f, WR = 0.0625f, TW = 0.0408f;
            var mb = new MB(8);
            // --- lower aluminium tray + side rails + end plates ---
            Box(mb, METAL, 0f, 0.072f, 0f, 0.320f, 0.006f, 0.420f);
            Box(mb, METAL, -W * 0.5f + 0.003f, 0.078f, 0f, 0.006f, 0.018f, L);
            Box(mb, METAL, W * 0.5f - 0.003f, 0.078f, 0f, 0.006f, 0.018f, L);
            Box(mb, METAL, 0f, 0.078f, L * 0.5f - 0.003f, W, 0.018f, 0.006f);
            Box(mb, METAL, 0f, 0.078f, -L * 0.5f + 0.003f, W, 0.018f, 0.006f);
            // centre structural plate with weight-reduction slots suggested by graphite insets
            Box(mb, METAL, 0f, 0.083f, 0f, 0.285f, 0.008f, 0.372f);
            for (int i = 0; i < 3; i++) Box(mb, GRAPH, 0f, 0.0875f, -0.11f + i * 0.11f, 0.19f, 0.0015f, 0.028f);
            // standoffs
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Cyl(mb, METAL, new Vector3(sx * 0.135f, 0.087f, sz * 0.165f), new Vector3(sx * 0.135f, 0.232f, sz * 0.165f), 0.006f, 0.006f, 8);
                    Cyl(mb, GRAPH, new Vector3(sx * 0.135f, 0.226f, sz * 0.165f), new Vector3(sx * 0.135f, 0.232f, sz * 0.165f), 0.009f, 0.009f, 8);
                }
            // --- battery / power box (black, central-rear) ---
            Box(mb, GRAPH, 0f, 0.132f, -0.045f, 0.226f, 0.092f, 0.278f);
            Box(mb, GRAPH, 0f, 0.184f, -0.045f, 0.238f, 0.010f, 0.292f);
            Box(mb, METAL, -0.094f, 0.108f, -0.045f, 0.012f, 0.046f, 0.29f);
            Box(mb, METAL, 0.094f, 0.108f, -0.045f, 0.012f, 0.046f, 0.29f);
            Box(mb, ACCENT, 0f, 0.1905f, -0.045f, 0.095f, 0.002f, 0.065f);
            // --- compute box (black, front-centre) with cooling fins ---
            Box(mb, GRAPH, 0f, 0.158f, 0.112f, 0.155f, 0.050f, 0.105f);
            for (int i = 0; i < 6; i++) Box(mb, GRAPH, -0.060f + i * 0.024f, 0.1855f, 0.112f, 0.008f, 0.010f, 0.095f);
            Box(mb, LIGHT, 0.055f, 0.160f, 0.1655f, 0.008f, 0.006f, 0.004f);
            // --- top deck plate ---
            Box(mb, METAL, 0f, 0.232f, 0f, 0.300f, 0.006f, 0.360f);
            for (int i = 0; i < 4; i++)
            {
                Box(mb, GRAPH, -0.10f + (i % 2) * 0.20f, 0.2355f, (i < 2 ? 0.13f : -0.13f), 0.025f, 0.002f, 0.018f);
            }
            // --- 4 corner aluminium extrusion posts ---
            float hx = 0.145f, hz = 0.172f;
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Box(mb, METAL, sx * hx, 0.155f, sz * hz, 0.016f, 0.160f, 0.016f);
                    Box(mb, GRAPH, sx * hx, 0.079f, sz * hz, 0.024f, 0.006f, 0.024f);
                    Box(mb, GRAPH, sx * hx, 0.238f, sz * hz, 0.024f, 0.004f, 0.024f);
                }
            // front & rear cross tubes
            Cyl(mb, METAL, new Vector3(-hx, 0.225f, hz), new Vector3(hx, 0.225f, hz), 0.005f, 0.005f, 8);
            Cyl(mb, METAL, new Vector3(-hx, 0.225f, -hz), new Vector3(hx, 0.225f, -hz), 0.005f, 0.005f, 8);
            for (int sx = -1; sx <= 1; sx += 2)
                Cyl(mb, METAL, new Vector3(sx * hx, 0.225f, -hz), new Vector3(sx * hx, 0.225f, hz), 0.005f, 0.005f, 8);
            // --- white bridge/AP unit: 215 wide x 205 long x 100 high, bottom ~220, top ~320 mm (centre ~270 mm) ---
            Box(mb, GRAPH, 0f, 0.226f, -0.025f, 0.170f, 0.012f, 0.160f);
            Box(mb, LIGHT, 0f, 0.235f, -0.025f, 0.200f, 0.018f, 0.192f);
            Box(mb, LIGHT, 0f, 0.274f, -0.025f, 0.205f, 0.072f, 0.196f);
            Box(mb, LIGHT, 0f, 0.310f, -0.025f, 0.211f, 0.010f, 0.200f);
            Box(mb, LIGHT, 0f, 0.316f, -0.025f, 0.215f, 0.008f, 0.205f);
            Box(mb, GRAPH, 0f, 0.272f, 0.074f, 0.120f, 0.030f, 0.004f);
            Box(mb, LIGHT, 0.0f, 0.278f, 0.076f, 0.012f, 0.006f, 0.003f);
            // --- front mast + horizontal arm + Orbbec-style camera (optical centre z=0.3537, y=0.240) ---
            Box(mb, METAL, 0f, 0.160f, 0.205f, 0.016f, 0.120f, 0.016f);
            Box(mb, METAL, 0f, 0.232f, 0.275f, 0.016f, 0.012f, 0.150f);
            Box(mb, GRAPH, 0f, 0.240f, 0.348f, 0.165f, 0.030f, 0.040f);
            Box(mb, GRAPH, 0f, 0.254f, 0.334f, 0.060f, 0.018f, 0.012f);
            Box(mb, GRAPH, 0f, 0.220f, 0.334f, 0.060f, 0.014f, 0.012f);
            // RGB lens (left as seen from front => +x? choose -x), IR projector and stereo IR lenses
            Cyl(mb, GLASS, new Vector3(-0.048f, 0.240f, 0.361f), new Vector3(-0.048f, 0.240f, 0.3655f), 0.010f, 0.010f, 16);
            Cyl(mb, GRAPH, new Vector3(-0.048f, 0.240f, 0.3655f), new Vector3(-0.048f, 0.240f, 0.3662f), 0.007f, 0.007f, 16);
            Cyl(mb, GLASS, new Vector3(0.048f, 0.240f, 0.361f), new Vector3(0.048f, 0.240f, 0.3655f), 0.010f, 0.010f, 16);
            Cyl(mb, GRAPH, new Vector3(0.048f, 0.240f, 0.3655f), new Vector3(0.048f, 0.240f, 0.3662f), 0.007f, 0.007f, 16);
            Cyl(mb, GRAPH, new Vector3(0.0f, 0.240f, 0.361f), new Vector3(0.0f, 0.240f, 0.3640f), 0.007f, 0.007f, 12);
            Box(mb, METAL, 0f, 0.259f, 0.350f, 0.120f, 0.004f, 0.024f);
            // --- rear antennas: top heights ~570 mm (left) / ~500 mm (right) above ground ---
            for (int sx = -1; sx <= 1; sx += 2)
            {
                float topY = sx < 0 ? 0.570f : 0.500f;
                Cyl(mb, GRAPH, new Vector3(sx * 0.120f, 0.235f, -0.150f), new Vector3(sx * 0.120f, 0.260f, -0.150f), 0.009f, 0.007f, 10);
                Cyl(mb, GRAPH, new Vector3(sx * 0.120f, 0.260f, -0.150f), new Vector3(sx * 0.126f, topY, -0.168f), 0.005f, 0.0035f, 8);
                Cyl(mb, RUBBER, new Vector3(sx * 0.095f, 0.243f, -0.188f), new Vector3(sx * 0.095f, 0.286f, -0.188f), 0.006f, 0.005f, 10);
            }
            // small black GPS receiver puck + cables on deck
            Cyl(mb, GRAPH, new Vector3(0.085f, 0.235f, 0.105f), new Vector3(0.085f, 0.246f, 0.105f), 0.018f, 0.016f, 16);
            Cyl(mb, PAINT, new Vector3(-0.105f, 0.236f, -0.095f), new Vector3(-0.060f, 0.236f, -0.030f), 0.003f, 0.003f, 6);
            Cyl(mb, GRAPH, new Vector3(-0.100f, 0.236f, -0.090f), new Vector3(-0.035f, 0.236f, 0.020f), 0.003f, 0.003f, 6);
            // --- corner suspension arms, hub motors and steering cups ---
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    float wx = sx * (TR * 0.5f), wz = sz * (WB * 0.5f);
                    Vector3 hub = new Vector3(wx, WR, wz);
                    // lower/upper A-arms from chassis plate to hub carrier
                    Cyl(mb, GRAPH, new Vector3(sx * 0.115f, 0.080f, wz - 0.035f), new Vector3(wx - sx * 0.028f, 0.086f, wz), 0.0055f, 0.0055f, 8);
                    Cyl(mb, GRAPH, new Vector3(sx * 0.115f, 0.080f, wz + 0.035f), new Vector3(wx - sx * 0.028f, 0.086f, wz), 0.0055f, 0.0055f, 8);
                    Cyl(mb, GRAPH, new Vector3(sx * 0.125f, 0.118f, wz + 0.018f), new Vector3(wx - sx * 0.022f, 0.100f, wz), 0.005f, 0.005f, 8);
                    // vertical kingpin / hub carrier
                    Box(mb, GRAPH, wx - sx * 0.018f, WR + 0.016f, wz, 0.014f, 0.070f, 0.040f);
                    // shock absorber (silver body + black spring)
                    Vector3 top = new Vector3(sx * 0.128f, 0.165f, wz - sz * 0.012f);
                    Vector3 bot = new Vector3(wx - sx * 0.026f, 0.085f, wz);
                    Cyl(mb, METAL, top, bot, 0.007f, 0.007f, 8);
                    Cyl(mb, GRAPH, Vector3.Lerp(top, bot, 0.30f), Vector3.Lerp(top, bot, 0.78f), 0.011f, 0.011f, 10);
                    // drive motor cylinder (axis X) and hub disc
                    Cyl(mb, GRAPH, new Vector3(wx - sx * 0.050f, WR, wz), new Vector3(wx - sx * 0.024f, WR, wz), 0.026f, 0.026f, 16);
                    Cyl(mb, METAL, new Vector3(wx - sx * 0.022f, WR, wz), new Vector3(wx - sx * 0.010f, WR, wz), 0.034f, 0.032f, 18);
                    Cyl(mb, METAL, new Vector3(wx - sx * 0.010f, WR, wz), new Vector3(wx + sx * 0.006f, WR, wz), 0.012f, 0.010f, 12);
                }
            // rear/side cable bundle
            Cyl(mb, RUBBER, new Vector3(0.095f, 0.090f, -0.155f), new Vector3(0.070f, 0.100f, 0.070f), 0.0045f, 0.0045f, 6);
            Cyl(mb, RUBBER, new Vector3(-0.085f, 0.090f, -0.155f), new Vector3(-0.055f, 0.100f, 0.100f), 0.0045f, 0.0045f, 6);
            return SaveMesh(mb.ToMesh("FieldBody_V23_LOD0"), assetPath);
        }

        // V2.5 field wheel: black knobby tyre + silver 6-spoke split rim, no legacy orange ring.
        // Unit radius 1, unit width along X (-0.5..0.5). Submesh: 0 rubber, 1 silver rim, 2 graphite, 3 spare metal.
        public static Mesh BuildFieldWheelMesh(string assetPath)
        {
            var mb = new MB(4);
            // Open-centre tyre carcass (no full rubber disc covering the rim).
            mb.AddCylinder(new Vector3(-0.47f, 0, 0), new Vector3(0.47f, 0, 0), 0.955f, 0.955f, 32, Color.white, 0, false, false, 2f);
            for (int side = -1; side <= 1; side += 2)
            {
                mb.AddCylinder(new Vector3(side * 0.47f, 0, 0), new Vector3(side * 0.50f, 0, 0), 0.955f, 0.895f, 32, Color.white, 0, false, false, 2f);
                // Annular sidewall from inner rim bead (0.635) out to tyre shoulder (0.895); leaves the silver rim visible.
                int swSeg = 32;
                for (int j = 0; j < swSeg; j++)
                {
                    float a0 = 2f * Mathf.PI * j / swSeg, a1 = 2f * Mathf.PI * (j + 1) / swSeg;
                    Vector3 rIn0 = new Vector3(side * 0.473f, Mathf.Cos(a0) * 0.635f, Mathf.Sin(a0) * 0.635f);
                    Vector3 rIn1 = new Vector3(side * 0.473f, Mathf.Cos(a1) * 0.635f, Mathf.Sin(a1) * 0.635f);
                    Vector3 rOut0 = new Vector3(side * 0.498f, Mathf.Cos(a0) * 0.895f, Mathf.Sin(a0) * 0.895f);
                    Vector3 rOut1 = new Vector3(side * 0.498f, Mathf.Cos(a1) * 0.895f, Mathf.Sin(a1) * 0.895f);
                    mb.AddQuad(0, rIn0, rIn1, rOut1, rOut0, Color.white, new Vector3(side, 0, 0),
                        new Vector2(0.76f, j / 32f), new Vector2(0.76f, (j + 1) / 32f), new Vector2(1f, (j + 1) / 32f), new Vector2(1f, j / 32f));
                }
                // sidewall bead ring
                mb.AddCylinder(new Vector3(side * 0.495f, 0, 0), new Vector3(side * 0.505f, 0, 0), 0.88f, 0.86f, 28, Color.white, 0, false, false, 2f);
                // Chunky shoulder blocks: two staggered rows of knobby lugs.
                for (int i = 0; i < 22; i++)
                {
                    float ang = (i * 360f / 22f + (side > 0 ? 8f : 0f)) * Mathf.Deg2Rad;
                    Vector3 dir = new Vector3(0, Mathf.Cos(ang), Mathf.Sin(ang));
                    Vector3 c = dir * 0.96f + new Vector3(side * 0.415f, 0, 0);
                    Quaternion rot = Quaternion.AngleAxis(ang * Mathf.Rad2Deg, Vector3.right) * Quaternion.Euler(0, 0, side * 16f);
                    mb.AddBox(c, new Vector3(0.20f, 0.075f, 0.070f), Color.white, 0, rot, 2f);
                }
                // centre chevron lugs (full width, alternating slight skew)
                for (int i = 0; i < 18; i++)
                {
                    float ang = (i * 360f / 18f + 5f) * Mathf.Deg2Rad;
                    Vector3 dir = new Vector3(0, Mathf.Cos(ang), Mathf.Sin(ang));
                    Vector3 c = dir * 0.995f;
                    Quaternion rot = Quaternion.AngleAxis(ang * Mathf.Rad2Deg, Vector3.right) * Quaternion.Euler(0, 0, (i % 2 == 0 ? 1 : -1) * 22f);
                    mb.AddBox(c, new Vector3(0.50f, 0.050f, 0.075f), Color.white, 0, rot, 2f);
                }
            }
            // Silver rim barrel + inner dark cut-out backing.
            mb.AddCylinder(new Vector3(-0.42f, 0, 0), new Vector3(0.42f, 0, 0), 0.635f, 0.635f, 32, Color.white, 1, false, false, 2f);
            mb.AddCylinder(new Vector3(-0.40f, 0, 0), new Vector3(0.40f, 0, 0), 0.585f, 0.585f, 28, Color.white, 2, false, false, 2f);
            for (int side = -1; side <= 1; side += 2)
            {
                // outer lip flange: open tube + narrow annular face (never a solid disc over the spokes)
                mb.AddCylinder(new Vector3(side * 0.42f, 0, 0), new Vector3(side * 0.492f, 0, 0), 0.665f, 0.665f, 32, Color.white, 1, false, false, 2f);
                for (int j = 0; j < 32; j++)
                {
                    float a0 = 2f * Mathf.PI * j / 32f, a1 = 2f * Mathf.PI * (j + 1) / 32f;
                    Vector3 li0 = new Vector3(side * 0.492f, Mathf.Cos(a0) * 0.635f, Mathf.Sin(a0) * 0.635f);
                    Vector3 li1 = new Vector3(side * 0.492f, Mathf.Cos(a1) * 0.635f, Mathf.Sin(a1) * 0.635f);
                    Vector3 lo0 = new Vector3(side * 0.492f, Mathf.Cos(a0) * 0.665f, Mathf.Sin(a0) * 0.665f);
                    Vector3 lo1 = new Vector3(side * 0.492f, Mathf.Cos(a1) * 0.665f, Mathf.Sin(a1) * 0.665f);
                    mb.AddQuad(1, li0, li1, lo1, lo0, Color.white, new Vector3(side, 0, 0));
                }
                // split six-spoke pattern (main spoke + small Y-branch near rim)
                for (int k = 0; k < 6; k++)
                {
                    float a = (k * 60f + 30f) * Mathf.Deg2Rad;
                    Vector3 radial = new Vector3(0, Mathf.Cos(a), Mathf.Sin(a));
                    Vector3 tangent = new Vector3(0, -Mathf.Sin(a), Mathf.Cos(a));
                    Vector3 c = radial * 0.355f + new Vector3(side * 0.458f, 0, 0);
                    Quaternion rot = Quaternion.AngleAxis(a * Mathf.Rad2Deg, Vector3.right);
                    mb.AddBox(c, new Vector3(0.036f, 0.405f, 0.092f), Color.white, 1, rot, 2f);
                    for (int br = -1; br <= 1; br += 2)
                    {
                        float ba = a + br * 13f * Mathf.Deg2Rad;
                        Vector3 brad = new Vector3(0, Mathf.Cos(ba), Mathf.Sin(ba));
                        Vector3 bc = brad * 0.525f + new Vector3(side * 0.450f, 0, 0);
                        Quaternion brot = Quaternion.AngleAxis(ba * Mathf.Rad2Deg, Vector3.right);
                        mb.AddBox(bc, new Vector3(0.030f, 0.145f, 0.060f), Color.white, 1, brot, 2f);
                    }
                    // dark recess between spokes + bolt
                    Vector3 bpos = radial * 0.525f + new Vector3(side * 0.478f, 0, 0);
                    mb.AddBox(bpos, new Vector3(0.012f, 0.022f, 0.022f), Color.white, 2, rot, 2f);
                }
                // hub and centre cap
                mb.AddCylinder(new Vector3(side * 0.42f, 0, 0), new Vector3(side * 0.482f, 0, 0), 0.185f, 0.165f, 20, Color.white, 1, true, true, 2f);
                mb.AddCylinder(new Vector3(side * 0.482f, 0, 0), new Vector3(side * 0.492f, 0, 0), 0.065f, 0.052f, 16, Color.white, 2, true, true, 2f);
            }
            return SaveMesh(mb.ToMesh("FieldWheel_V25_LOD0"), assetPath);
        }

        // V2.5 field body, rebuilt from the 2026-12-17 real-vehicle photos:
        // open silver aluminium frame with perforated-look top deck, rounded white elliptical GPS/AP dome on a pedestal
        // (215 x 205 x 100 mm, y=0.220..0.320), front black stereo camera bar at optical centre z=0.3537/y=0.240,
        // black electronics + visible labels, red/black power cables + yellow XT60, dual motors, front antenna pair.
        // NOTE: bodyVisual is shifted +wheelbase/2 (0.15935 m) at runtime, so every z below is authored relative to
        // the chassis midpoint while the logical z comment is referenced to the rear-axle origin.
        public static Mesh BuildFieldBodyMeshV25(string assetPath)
        {
            const float WB = 0.3187f, TR = 0.3212f, WR = 0.0625f;
            const float zShift = -WB * 0.5f;
            float Z(float rearAxleZ) => rearAxleZ + zShift;
            float HX = 0.1385f; // frame half width (0.277 m deck; 0.362 m is wheel outer width)
            var mb = new MB(9);
            void Cbl(int sub, Vector3[] pts, float r)
            {
                for (int i = 0; i < pts.Length - 1; i++) Cyl(mb, sub, pts[i], pts[i + 1], r, r, 8);
            }

            // ---------------- lower aluminium tray + side extrusion rails ----------------
            Box(mb, METAL, 0f, 0.074f, Z(0.159f), 0.286f, 0.007f, 0.426f);
            for (int sx = -1; sx <= 1; sx += 2)
                Box(mb, METAL, sx * (HX - 0.004f), 0.083f, Z(0.159f), 0.010f, 0.024f, 0.438f);
            for (int sz = 0; sz < 2; sz++)
            {
                float wz = sz == 0 ? -0.060f : 0.378f;
                Box(mb, METAL, 0f, 0.083f, Z(wz), 0.284f, 0.024f, 0.010f);
                // dark end-cap extrusion slots
                for (int i = -1; i <= 1; i++) Box(mb, GRAPH, i * 0.075f, 0.083f, Z(wz + (sz == 0 ? -0.006f : 0.006f)), 0.040f, 0.010f, 0.002f);
            }
            // lower floor lightening slots (subtle graphite insets)
            for (int i = 0; i < 4; i++) Box(mb, GRAPH, 0f, 0.0782f, Z(0.045f + i * 0.075f), 0.185f, 0.0015f, 0.030f);

            // ---------------- silver corner extrusion posts + cross rails ----------------
            float postRearZ = -0.042f, postFrontZ = 0.352f;
            for (int sx = -1; sx <= 1; sx += 2)
                for (int iz = 0; iz < 2; iz++)
                {
                    float wz = iz == 0 ? postRearZ : postFrontZ;
                    Box(mb, METAL, sx * HX, 0.156f, Z(wz), 0.014f, 0.156f, 0.014f);
                    Box(mb, GRAPH, sx * HX, 0.0805f, Z(wz), 0.024f, 0.007f, 0.024f);
                    Box(mb, GRAPH, sx * HX, 0.2315f, Z(wz), 0.024f, 0.005f, 0.024f);
                    // longitudinal extrusion slot lines on posts
                    Box(mb, GRAPH, sx * (HX + 0.0072f), 0.156f, Z(wz), 0.0012f, 0.130f, 0.004f);
                }
            for (int sx = -1; sx <= 1; sx += 2)
                Box(mb, METAL, sx * HX, 0.220f, Z(0.155f), 0.012f, 0.012f, 0.396f);
            for (int iz = 0; iz < 2; iz++)
            {
                float wz = iz == 0 ? postRearZ : postFrontZ;
                Box(mb, METAL, 0f, 0.220f, Z(wz), 0.286f, 0.012f, 0.012f);
            }

            // ---------------- top aluminium deck (silver, perforated look) ----------------
            Box(mb, METAL, 0f, 0.2305f, Z(0.156f), 0.286f, 0.006f, 0.404f);
            // rounded dark holes / connector cut-outs visible on the top deck around the dome
            float[,] holes = { {-0.112f,0.030f},{-0.112f,0.105f},{-0.110f,0.280f},{-0.108f,0.338f},{0.112f,0.030f},{0.112f,0.100f},{0.110f,0.278f},{0.108f,0.340f},{0.0f,0.338f},{0.0f,0.012f} };
            for (int i = 0; i < holes.GetLength(0); i++)
                Cyl(mb, GRAPH, new Vector3(holes[i, 0], 0.2325f, Z(holes[i, 1])), new Vector3(holes[i, 0], 0.2350f, Z(holes[i, 1])), 0.0075f, 0.0075f, 12);
            // deck edge screws
            for (int sx = -1; sx <= 1; sx += 2)
                for (int i = 0; i < 6; i++)
                    Cyl(mb, METAL, new Vector3(sx * 0.128f, 0.2335f, Z(0.008f + i * 0.060f)), new Vector3(sx * 0.128f, 0.2362f, Z(0.008f + i * 0.060f)), 0.004f, 0.004f, 8);

            // ---------------- under-deck black electronics ----------------
            // rear battery / power box with silver straps and off-white rating label
            Box(mb, GRAPH, 0f, 0.132f, Z(0.070f), 0.180f, 0.088f, 0.120f);
            for (int sx = -1; sx <= 1; sx += 2) Box(mb, METAL, sx * 0.088f, 0.132f, Z(0.070f), 0.006f, 0.094f, 0.096f);
            Box(mb, WHITE, 0f, 0.143f, Z(0.0085f), 0.078f, 0.030f, 0.002f);
            Box(mb, WHITE, 0.0908f, 0.151f, Z(0.070f), 0.002f, 0.022f, 0.060f);
            // front compute box with cooling fins and silver front label strip
            Box(mb, GRAPH, 0f, 0.171f, Z(0.262f), 0.176f, 0.056f, 0.108f);
            for (int i = 0; i < 5; i++) Box(mb, GRAPH, -0.060f + i * 0.030f, 0.201f, Z(0.262f), 0.010f, 0.008f, 0.090f);
            Box(mb, METAL, 0.040f, 0.171f, Z(0.3165f), 0.060f, 0.016f, 0.002f);
            Box(mb, LIGHT, -0.064f, 0.171f, Z(0.3165f), 0.006f, 0.006f, 0.003f);
            // centre power distribution module
            Box(mb, GRAPH, 0f, 0.148f, Z(0.166f), 0.108f, 0.050f, 0.088f);
            Box(mb, METAL, 0f, 0.175f, Z(0.166f), 0.086f, 0.004f, 0.058f);
            // low-slung battery pack visible between the motors
            Box(mb, GRAPH, 0f, 0.104f, Z(0.158f), 0.176f, 0.048f, 0.236f);
            Box(mb, WHITE, 0f, 0.104f, Z(0.277f), 0.070f, 0.020f, 0.002f);

            // top-deck black modules: rear-left NUC + front-right receiver/connector block
            Box(mb, GRAPH, -0.058f, 0.249f, Z(-0.012f), 0.104f, 0.032f, 0.070f);
            Box(mb, METAL, -0.058f, 0.252f, Z(0.0238f), 0.060f, 0.010f, 0.002f);
            for (int i = 0; i < 5; i++) Box(mb, GRAPH, -0.095f + i * 0.015f, 0.244f, Z(0.0242f), 0.006f, 0.012f, 0.002f);
            Box(mb, GRAPH, 0.088f, 0.247f, Z(0.288f), 0.052f, 0.028f, 0.060f);
            Cyl(mb, METAL, new Vector3(0.088f, 0.261f, Z(0.298f)), new Vector3(0.088f, 0.276f, Z(0.298f)), 0.006f, 0.006f, 10);
            // small GPS puck on right-rear deck
            Cyl(mb, GRAPH, new Vector3(0.090f, 0.2335f, Z(0.035f)), new Vector3(0.090f, 0.247f, Z(0.035f)), 0.019f, 0.017f, 16);
            Cyl(mb, WHITE, new Vector3(0.090f, 0.247f, Z(0.035f)), new Vector3(0.090f, 0.2495f, Z(0.035f)), 0.010f, 0.008f, 12);

            // ---------------- white rounded elliptical GPS/AP dome (215 x 205 x 100 mm) ----------------
            // bottom 0.220, top 0.320, centre ~0.270; sits slightly rear of midpoint.
            float domeCX = 0f, domeCZ = 0.112f, domeRX = 0.1075f, domeRZ = 0.1025f;
            float[] dY = { 0.220f, 0.224f, 0.232f, 0.244f, 0.258f, 0.274f, 0.290f, 0.304f, 0.314f, 0.320f };
            float[] dS = { 0.76f, 0.88f, 0.955f, 1.00f, 1.00f, 0.985f, 0.955f, 0.900f, 0.820f, 0.690f };
            int seg = 32;
            Vector3 DomePt(int ring, int j)
            {
                float a = 2f * Mathf.PI * j / seg;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                const float e = 2.6f;
                float px = Mathf.Sign(ca) * Mathf.Pow(Mathf.Abs(ca), 2f / e) * domeRX * dS[ring];
                float pz = Mathf.Sign(sa) * Mathf.Pow(Mathf.Abs(sa), 2f / e) * domeRZ * dS[ring];
                return new Vector3(domeCX + px, dY[ring], Z(domeCZ + pz));
            }
            for (int r = 0; r < dY.Length - 1; r++)
                for (int j = 0; j < seg; j++)
                {
                    int j2 = (j + 1) % seg;
                    Vector3 a = DomePt(r, j), b = DomePt(r, j2), c = DomePt(r + 1, j2), d = DomePt(r + 1, j);
                    Vector3 outHint = new Vector3(a.x - domeCX, 0.08f, (a.z - Z(domeCZ))) + (c - a) * 0.05f;
                    mb.AddQuad(WHITE, a, b, c, d, Color.white, outHint,
                        new Vector2(j / (float)seg, r / (float)dY.Length), new Vector2((j + 1) / (float)seg, r / (float)dY.Length),
                        new Vector2((j + 1) / (float)seg, (r + 1) / (float)dY.Length), new Vector2(j / (float)seg, (r + 1) / (float)dY.Length));
                }
            Vector3 topC = new Vector3(domeCX, 0.320f, Z(domeCZ));
            Vector3 botC = new Vector3(domeCX, 0.220f, Z(domeCZ));
            for (int j = 0; j < seg; j++)
            {
                int j2 = (j + 1) % seg;
                mb.AddTri(WHITE, topC, DomePt(dY.Length - 1, j), DomePt(dY.Length - 1, j2), Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 1f), new Vector2(1f, 1f), Vector3.up);
                mb.AddTri(WHITE, botC, DomePt(0, j), DomePt(0, j2), Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 1f), new Vector2(1f, 1f), Vector3.down);
            }
            // subtle white pedestal and top detailing/indicator LEDs on front face
            Cyl(mb, WHITE, new Vector3(0f, 0.230f, Z(domeCZ)), new Vector3(0f, 0.241f, Z(domeCZ)), 0.060f, 0.052f, 24);
            Box(mb, GRAPH, -0.010f, 0.283f, Z(domeCZ + 0.091f), 0.0045f, 0.0045f, 0.0030f);
            Box(mb, LIGHT, 0.004f, 0.283f, Z(domeCZ + 0.091f), 0.0035f, 0.0035f, 0.0030f);
            Box(mb, WHITE, 0f, 0.3212f, Z(domeCZ - 0.006f), 0.060f, 0.0022f, 0.012f);

            // ---------------- front camera bar aligned with real optical centre (0, 0.240, 0.3537) ----------------
            // silver gantry arms from deck front edge to camera
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Box(mb, METAL, sx * 0.072f, 0.183f, Z(0.336f), 0.010f, 0.110f, 0.010f, Quaternion.Euler(-10f, 0f, 0f));
                Box(mb, METAL, sx * 0.072f, 0.228f, Z(0.343f), 0.010f, 0.010f, 0.060f);
            }
            Box(mb, METAL, 0f, 0.2595f, Z(0.346f), 0.150f, 0.005f, 0.036f);
            // black 165 x 30 x 40 mm stereo-camera bar; shell centre just behind optical plane
            Box(mb, GRAPH, 0f, 0.240f, Z(0.343f), 0.165f, 0.030f, 0.040f);
            for (int sx = -1; sx <= 1; sx += 2) Box(mb, GRAPH, sx * 0.084f, 0.240f, Z(0.343f), 0.008f, 0.034f, 0.044f);
            Box(mb, GLASS, 0f, 0.240f, Z(0.3638f), 0.158f, 0.026f, 0.0025f);
            // RGB lens, IR projector and stereo IR lenses (front face at logical z ~0.369)
            Cyl(mb, GLASS, new Vector3(-0.048f, 0.240f, Z(0.3640f)), new Vector3(-0.048f, 0.240f, Z(0.3680f)), 0.0105f, 0.0105f, 18);
            Cyl(mb, GRAPH, new Vector3(-0.048f, 0.240f, Z(0.3680f)), new Vector3(-0.048f, 0.240f, Z(0.3692f)), 0.0075f, 0.0075f, 16);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Cyl(mb, GRAPH, new Vector3(sx * 0.020f, 0.240f, Z(0.3640f)), new Vector3(sx * 0.020f, 0.240f, Z(0.3678f)), 0.0085f, 0.0085f, 16);
                Cyl(mb, GLASS, new Vector3(sx * 0.020f, 0.240f, Z(0.3678f)), new Vector3(sx * 0.020f, 0.240f, Z(0.3686f)), 0.0060f, 0.0060f, 14);
                Cyl(mb, GRAPH, new Vector3(sx * 0.060f, 0.240f, Z(0.3638f)), new Vector3(sx * 0.060f, 0.240f, Z(0.3650f)), 0.0045f, 0.0045f, 12);
            }

            // ---------------- front antenna pair (2026-12-17 photos): left tip 0.570 m, right tip 0.500 m ----------------
            // Coordinates are rear-axle ground frame. The bases sit on the front top plate behind the
            // stereo-camera bar; the two magnetic mounts are slightly staggered longitudinally as in
            // the upright side photo. Antennas are visual-only and have no collider.
            var antennaMounts = new[]
            {
                new { sx = -1, x = -0.104f, z = 0.274f, topY = 0.570f }, // driving-direction left (+X is right)
                new { sx =  1, x =  0.104f, z = 0.298f, topY = 0.500f }  // driving-direction right
            };
            foreach (var ant in antennaMounts)
            {
                float mx = ant.x, mz = ant.z, topY = ant.topY;
                // magnetic puck / flared base and short strain relief
                Cyl(mb, GRAPH, new Vector3(mx, 0.2330f, Z(mz)), new Vector3(mx, 0.2385f, Z(mz)), 0.0180f, 0.0160f, 18);
                Cyl(mb, GRAPH, new Vector3(mx, 0.2385f, Z(mz)), new Vector3(mx, 0.2520f, Z(mz)), 0.0100f, 0.0055f, 14);
                Cyl(mb, RUBBER, new Vector3(mx, 0.2520f, Z(mz)), new Vector3(mx, 0.2700f, Z(mz)), 0.0048f, 0.0040f, 10);
                // lower whip; spring/coil sleeve is scaled to each antenna length, tip ends exactly at topY.
                float coil0 = Mathf.Min(0.318f, topY - 0.145f);
                float coil1 = coil0 + 0.034f;
                Cyl(mb, GRAPH, new Vector3(mx, 0.270f, Z(mz)), new Vector3(mx, coil0, Z(mz)), 0.0034f, 0.0030f, 8);
                for (int c = 0; c < 6; c++)
                {
                    float cy = Mathf.Lerp(coil0, coil1, c / 5f);
                    Cyl(mb, GRAPH, new Vector3(mx, cy - 0.0022f, Z(mz)), new Vector3(mx, cy + 0.0022f, Z(mz)), 0.0052f, 0.0052f, 10);
                }
                Cyl(mb, GRAPH, new Vector3(mx, coil1, Z(mz)), new Vector3(mx, topY - 0.018f, Z(mz)), 0.0030f, 0.0024f, 8);
                Cyl(mb, GRAPH, new Vector3(mx, topY - 0.018f, Z(mz)), new Vector3(mx, topY, Z(mz)), 0.0038f, 0.0018f, 8);
                // coax lead from magnetic base to the front camera/USB hub area
                Cbl(RUBBER, new[]
                {
                    new Vector3(mx, 0.239f, Z(mz)),
                    new Vector3(mx * 0.92f, 0.237f, Z(mz + 0.018f)),
                    new Vector3(ant.sx * 0.070f, 0.238f, Z(0.322f)),
                    new Vector3(ant.sx * 0.052f, 0.244f, Z(0.337f))
                }, 0.0026f);
            }

            // ---------------- visible power wiring, XT60 plugs and cable bundles ----------------
            Cbl(TAIL, new[] { new Vector3(0.030f, 0.105f, Z(0.010f)), new Vector3(0.046f, 0.092f, Z(-0.030f)), new Vector3(0.064f, 0.076f, Z(-0.052f)) }, 0.0042f);
            Cbl(RUBBER, new[] { new Vector3(0.014f, 0.105f, Z(0.010f)), new Vector3(0.032f, 0.086f, Z(-0.034f)), new Vector3(0.050f, 0.070f, Z(-0.056f)) }, 0.0042f);
            Box(mb, ACCENT, 0.057f, 0.073f, Z(-0.054f), 0.020f, 0.012f, 0.026f, Quaternion.Euler(12f, 0f, 0f));
            Cbl(TAIL, new[] { new Vector3(-0.030f, 0.105f, Z(0.010f)), new Vector3(-0.050f, 0.090f, Z(-0.032f)), new Vector3(-0.070f, 0.074f, Z(-0.050f)) }, 0.0042f);
            Cbl(RUBBER, new[] { new Vector3(-0.016f, 0.105f, Z(0.010f)), new Vector3(-0.034f, 0.088f, Z(-0.034f)), new Vector3(-0.056f, 0.070f, Z(-0.055f)) }, 0.0042f);
            Box(mb, ACCENT, -0.063f, 0.072f, Z(-0.052f), 0.020f, 0.012f, 0.026f, Quaternion.Euler(-10f, 0f, 8f));
            // right-side harness from front compute box to rear battery box
            for (int k = 0; k < 3; k++)
            {
                float ox = 0.118f + k * 0.0055f, oy = 0.158f + k * 0.006f;
                Cbl(k == 1 ? TAIL : RUBBER, new[] { new Vector3(ox, oy, Z(0.305f)), new Vector3(ox + 0.004f, oy - 0.006f, Z(0.20f)), new Vector3(ox, oy, Z(0.115f)) }, 0.0034f);
            }
            Cbl(RUBBER, new[] { new Vector3(-0.115f, 0.172f, Z(0.300f)), new Vector3(-0.124f, 0.165f, Z(0.195f)), new Vector3(-0.116f, 0.155f, Z(0.095f)) }, 0.0036f);
            Cbl(TAIL, new[] { new Vector3(-0.108f, 0.160f, Z(0.295f)), new Vector3(-0.118f, 0.152f, Z(0.190f)), new Vector3(-0.108f, 0.144f, Z(0.095f)) }, 0.0032f);

            // ---------------- motors, gearboxes, steering linkage, suspension arms ----------------
            for (int ix = -1; ix <= 1; ix += 2)
                for (int iz = 0; iz < 2; iz++)
                {
                    float wz = iz == 0 ? 0.035f : 0.285f;
                    Cyl(mb, GRAPH, new Vector3(ix * 0.020f, 0.059f, Z(wz)), new Vector3(ix * 0.085f, 0.059f, Z(wz)), 0.0255f, 0.0255f, 16);
                    Cyl(mb, METAL, new Vector3(ix * 0.085f, 0.059f, Z(wz)), new Vector3(ix * 0.098f, 0.059f, Z(wz)), 0.0275f, 0.0255f, 16);
                    Box(mb, METAL, ix * 0.104f, 0.064f, Z(wz), 0.022f, 0.040f, 0.048f);
                }
            // front steering tie rods + rear axle guard
            Cyl(mb, GRAPH, new Vector3(-0.120f, 0.071f, Z(0.3187f)), new Vector3(0.120f, 0.071f, Z(0.3187f)), 0.0035f, 0.0035f, 8);
            Cyl(mb, METAL, new Vector3(-0.100f, 0.078f, Z(-0.006f)), new Vector3(0.100f, 0.078f, Z(-0.006f)), 0.0045f, 0.0045f, 8);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int iz = 0; iz < 2; iz++)
                {
                    float wz = iz == 0 ? 0f : 0.3187f;
                    float wx = sx * TR * 0.5f;
                    Vector3 hub = new Vector3(wx, WR, Z(wz));
                    // lower/upper A-arms
                    Cyl(mb, GRAPH, new Vector3(sx * 0.116f, 0.082f, Z(wz - 0.032f)), new Vector3(wx - sx * 0.026f, 0.086f, Z(wz)), 0.0052f, 0.0052f, 8);
                    Cyl(mb, GRAPH, new Vector3(sx * 0.116f, 0.082f, Z(wz + 0.032f)), new Vector3(wx - sx * 0.026f, 0.086f, Z(wz)), 0.0052f, 0.0052f, 8);
                    Cyl(mb, GRAPH, new Vector3(sx * 0.122f, 0.118f, Z(wz + 0.016f)), new Vector3(wx - sx * 0.022f, 0.100f, Z(wz)), 0.0048f, 0.0048f, 8);
                    // kingpin / hub carrier + silver brake/hub disc
                    Box(mb, GRAPH, wx - sx * 0.019f, WR + 0.016f, Z(wz), 0.014f, 0.072f, 0.038f);
                    Cyl(mb, METAL, new Vector3(wx - sx * 0.030f, WR, Z(wz)), new Vector3(wx - sx * 0.012f, WR, Z(wz)), 0.033f, 0.031f, 18);
                    // coil-over shock
                    Vector3 top = new Vector3(sx * 0.128f, 0.166f, Z(wz - (iz == 0 ? -0.010f : 0.010f)));
                    Vector3 bot = new Vector3(wx - sx * 0.027f, 0.086f, Z(wz));
                    Cyl(mb, METAL, top, bot, 0.006f, 0.006f, 8);
                    for (int s = 0; s < 4; s++)
                    {
                        Vector3 a = Vector3.Lerp(top, bot, 0.38f + s * 0.10f);
                        Vector3 b = Vector3.Lerp(top, bot, 0.46f + s * 0.10f);
                        Cyl(mb, GRAPH, a, b, 0.010f, 0.010f, 10);
                    }
                }
            return SaveMesh(mb.ToMesh("FieldBody_V25_LOD0"), assetPath);
        }

        public static GameObject BuildPrefab(PatrolMatLib mats, string prefabPath)
        {
            string fieldProfile = System.Environment.GetEnvironmentVariable("PATROL_VEHICLE_PROFILE") ?? "";
            // V2.5: field vehicle is the default build. Only an explicit legacy switch rebuilds the old orange V2 body.
            bool fieldBuild = !(fieldProfile == "V2_LEGACY" || fieldProfile == "LEGACY" || fieldProfile == "0");
            string meshDir = "Assets/Generated/Meshes";
            var wheelUnit = fieldBuild ? BuildFieldWheelMesh(meshDir + "/FieldWheel_V25_LOD0.asset") : BuildWheelMesh(meshDir + "/Wheel_V2_Unit.asset");
            Mesh lod0, lod1, lod2;
            if (fieldBuild)
            {
                lod0 = BuildFieldBodyMeshV25(meshDir + "/FieldBody_V25_LOD0.asset");
                lod1 = lod0;
                lod2 = lod0;
            }
            else
            {
                lod0 = BuildBodyLOD0(meshDir + "/PatrolBody_V2_LOD0.asset");
                lod1 = BuildBodyLOD1(meshDir + "/PatrolBody_V2_LOD1.asset");
                lod2 = BuildBodyLOD2(meshDir + "/PatrolBody_V2_LOD2.asset");
            }

            Material[] bodyMats = { mats.carPaint, mats.carGraphite, mats.carMetal, mats.carRubber, mats.carGlass, mats.carLight, mats.carAccent, mats.carTail, mats.carWhite };
            Material[] wheelMats = { mats.carRubber, mats.carMetal, mats.carGraphite, mats.carMetal };
            int vehicleLayer = LayerMask.NameToLayer("Vehicle");
            if (vehicleLayer < 0) vehicleLayer = 8;

            var root = new GameObject("PatrolRobot_V2");
            root.layer = vehicleLayer;

            var rb = root.AddComponent<Rigidbody>();
            rb.mass = 24f;
            rb.drag = 0.06f;
            rb.angularDrag = 0.7f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

            var ctrl = root.AddComponent<VehiclePhysicsController>();
            if (fieldBuild)
            {
                ctrl.useDefaultDL = false;
                ctrl.profileIndex = 3;
                ctrl.profileOverrideId = "FIELD_AKM_12_8KG";
            }
            var vis = root.AddComponent<VisionPerception>();

            var proxy = new GameObject("CollisionProxy");
            proxy.transform.SetParent(root.transform, false);
            proxy.layer = vehicleLayer;
            var box = proxy.AddComponent<BoxCollider>();
            box.size = new Vector3(T - 0.04f, 0.30f, 0.92f);
            box.center = new Vector3(0f, 0.25f, 0.02f);
            ctrl.collisionProxy = proxy.transform;

            // ---- Body visual with LODGroup ----
            var bodyVisual = new GameObject("BodyVisual");
            bodyVisual.transform.SetParent(root.transform, false);
            bodyVisual.layer = vehicleLayer;
            var lodGroup = bodyVisual.AddComponent<LODGroup>();
            var lodRenderersList = new List<Renderer>[3];
            for (int li = 0; li < 3; li++)
            {
                var lodGo = new GameObject("LOD" + li);
                lodGo.transform.SetParent(bodyVisual.transform, false);
                lodGo.layer = vehicleLayer;
                var mf = lodGo.AddComponent<MeshFilter>();
                mf.sharedMesh = li == 0 ? lod0 : (li == 1 ? lod1 : lod2);
                var mr = lodGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = matsArrayFor(li, bodyMats);
                mr.shadowCastingMode = li < 2 ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                lodRenderersList[li] = new List<Renderer> { mr };
            }
            LOD[] lods = new LOD[3];
            lods[0] = new LOD(0.55f, lodRenderersList[0].ToArray());
            lods[1] = new LOD(0.16f, lodRenderersList[1].ToArray());
            lods[2] = new LOD(0.045f, lodRenderersList[2].ToArray());
            lodGroup.SetLODs(lods);
            lodGroup.RecalculateBounds();
            lodGroup.fadeMode = LODFadeMode.None;
            ctrl.bodyVisual = bodyVisual.transform;
            ctrl.lodGroup = lodGroup;

            // ---- Cameras ----
            float fov = 2f * Mathf.Atan(120f / 210f) * Mathf.Rad2Deg;
            int mask = ~(1 << vehicleLayer);
            var algGo = new GameObject("AlgCamera");
            algGo.transform.SetParent(root.transform, false);
            algGo.transform.localPosition = new Vector3(0f, 0.55f, 0.70f);
            algGo.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
            var algCam = algGo.AddComponent<Camera>();
            algCam.fieldOfView = fov;
            algCam.nearClipPlane = 0.05f;
            algCam.farClipPlane = 80f;
            algCam.cullingMask = mask;
            algCam.clearFlags = CameraClearFlags.Skybox;
            algCam.allowHDR = false;
            algCam.allowMSAA = false;
            algCam.enabled = false;
            algCam.depth = -5;

            var dispGo = new GameObject("DisplayCamera");
            dispGo.transform.SetParent(root.transform, false);
            dispGo.transform.localPosition = new Vector3(0f, 0.55f, 0.70f);
            dispGo.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
            var dispCam = dispGo.AddComponent<Camera>();
            dispCam.fieldOfView = fov;
            dispCam.nearClipPlane = 0.05f;
            dispCam.farClipPlane = 160f;
            dispCam.cullingMask = mask;
            dispCam.clearFlags = CameraClearFlags.Skybox;
            dispCam.allowHDR = false;
            dispCam.allowMSAA = false;
            dispCam.aspect = 4f / 3f;
            dispCam.depth = -4;
            dispCam.enabled = false;

            vis.algorithmCamera = algCam;
            vis.displayCamera = dispCam;
            vis.vehicle = ctrl;

            // ---- Wheel visuals ----
            string[] tags = { "FL", "FR", "RL", "RR" };
            float[] sxArr = { -1f, 1f, -1f, 1f };
            float[] szArr = { 1f, 1f, -1f, -1f };
            ctrl.knuckles = new Transform[4];
            ctrl.wheelVisuals = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                var knuckle = new GameObject("Wheel_" + tags[i] + "_Knuckle");
                knuckle.transform.SetParent(root.transform, false);
                knuckle.transform.localPosition = new Vector3(sxArr[i] * T * 0.5f, R, szArr[i] * L * 0.5f);
                knuckle.layer = vehicleLayer;
                var wv = new GameObject("Wheel_" + tags[i] + "_Visual");
                wv.transform.SetParent(knuckle.transform, false);
                wv.transform.localPosition = Vector3.zero;
                wv.transform.localRotation = Quaternion.identity;
                wv.transform.localScale = new Vector3(0.115f, R, R);
                wv.layer = vehicleLayer;
                var wmf = wv.AddComponent<MeshFilter>();
                wmf.sharedMesh = wheelUnit;
                var wmr = wv.AddComponent<MeshRenderer>();
                wmr.sharedMaterials = wheelMats;
                wmr.receiveShadows = true;
                wmr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                ctrl.knuckles[i] = knuckle.transform;
                ctrl.wheelVisuals[i] = wv.transform;

                var wcGo = new GameObject("WheelCollider_" + tags[i]);
                wcGo.transform.SetParent(root.transform, false);
                wcGo.transform.localPosition = new Vector3(sxArr[i] * T * 0.5f, R, szArr[i] * L * 0.5f);
                wcGo.layer = vehicleLayer;
                var wc = wcGo.AddComponent<WheelCollider>();
                wc.radius = R;
                wc.suspensionDistance = 0.06f;
                wc.mass = 0.8f;
                wc.wheelDampingRate = 0.15f;
                wc.center = Vector3.zero;
                wc.suspensionSpring = new JointSpring { spring = 38000f, damper = 2300f, targetPosition = 0.5f };
                wc.forwardFriction = new WheelFrictionCurve { extremumSlip = 0.35f, extremumValue = 1.0f, asymptoteSlip = 0.85f, asymptoteValue = 0.78f, stiffness = 1.35f };
                wc.sidewaysFriction = new WheelFrictionCurve { extremumSlip = 0.18f, extremumValue = 1.0f, asymptoteSlip = 0.55f, asymptoteValue = 0.86f, stiffness = 1.7f };
            }
            var wcs = root.GetComponentsInChildren<WheelCollider>(true);
            // Deterministic order FL, FR, RL, RR
            ctrl.wheelColliders = new WheelCollider[4];
            for (int i = 0; i < 4; i++)
            {
                foreach (var w in wcs) if (w.gameObject.name == "WheelCollider_" + tags[i]) ctrl.wheelColliders[i] = w;
            }

            PatrolTexLib.EnsureDir("Assets/Prefabs");
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            Object.DestroyImmediate(root);
            return prefab;
        }

        private static Material[] matsArrayFor(int lod, Material[] bodyMats)
        {
            return bodyMats;
        }
    }
}