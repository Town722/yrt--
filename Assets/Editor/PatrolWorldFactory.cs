using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace PatrolV2.EditorTools
{
    public class TerrainGrid
    {
        public float xMin, zMin, cell;
        public int nx, nz;
        public float[,] h;
        public float Height(float x, float z)
        {
            float fx = Mathf.Clamp((x - xMin) / cell, 0f, nx - 1.001f);
            float fz = Mathf.Clamp((z - zMin) / cell, 0f, nz - 1.001f);
            int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz);
            float tx = fx - ix, tz = fz - iz;
            float a = h[ix, iz], b = h[ix + 1, iz], c = h[ix, iz + 1], d = h[ix + 1, iz + 1];
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
        }
    }

    public struct RouteSample
    {
        public Vector3 pos;
        public float halfWidth;
        public Vector3 tangent;
    }

    public static class PatrolWorldFactory
    {
        public const float TerrainXMin = -72f, TerrainXMax = 82f, TerrainZMin = -42f, TerrainZMax = 392f;
        private static RouteSample[] samples;

        private static Mesh SaveMeshAsset(Mesh mesh, string path)
        {
            PatrolTexLib.EnsureDir(System.IO.Path.GetDirectoryName(path).Replace("\\", "/"));
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(mesh);
                return existing;
            }
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        // ------------------------------------------------------------------
        // Route sampling helpers
        // ------------------------------------------------------------------
        public static RouteSample[] BuildSamples(SceneRoute route)
        {
            var list = new List<RouteSample>();
            Vector3[] pts = route.points;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector3 t;
                if (i == 0) t = pts[1] - pts[0];
                else if (i == pts.Length - 1) t = pts[i] - pts[i - 1];
                else t = pts[i + 1] - pts[i - 1];
                t.y = 0f; t.Normalize();
                list.Add(new RouteSample { pos = pts[i], halfWidth = route.widths[i] * 0.5f, tangent = t });
            }
            if (route.branches != null)
            {
                foreach (var br in route.branches)
                {
                    for (int i = 0; i < br.points.Length; i++)
                    {
                        Vector3 t;
                        if (i == 0) t = br.points[1] - br.points[0];
                        else if (i == br.points.Length - 1) t = br.points[i] - br.points[i - 1];
                        else t = br.points[i + 1] - br.points[i - 1];
                        t.y = 0f; t.Normalize();
                        list.Add(new RouteSample { pos = br.points[i], halfWidth = br.widths[i] * 0.5f, tangent = t });
                    }
                }
            }
            return list.ToArray();
        }

        public static void Nearest(float x, float z, out float centerDist, out float edgeDist, out float y, out Vector3 tangent, out RouteSample nearest)
        {
            float best = float.MaxValue;
            RouteSample bestS = samples[0];
            for (int i = 0; i < samples.Length; i++)
            {
                float dx = x - samples[i].pos.x, dz = z - samples[i].pos.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < best) { best = d2; bestS = samples[i]; }
            }
            nearest = bestS;
            centerDist = Mathf.Sqrt(best);
            edgeDist = centerDist - bestS.halfWidth;
            y = bestS.pos.y;
            tangent = bestS.tangent;
        }

        // ------------------------------------------------------------------
        // V2.2 Terminal marker (perceivable blue overhead board; vision detects it from raw pixels)
        // ------------------------------------------------------------------
        public static GameObject BuildTerminalMarker(SceneRoute route, Transform parent)
        {
            PatrolTexLib.EnsureDir("Assets/Generated/Materials");
            string matPath = "Assets/Generated/Materials/Mat_TerminalBlue.mat";
            Material blue = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (blue == null)
            {
                blue = new Material(Shader.Find("Standard"));
                blue.color = new Color(0.02f, 0.14f, 0.95f, 1f);
                blue.SetFloat("_Glossiness", 0.15f);
                blue.EnableKeyword("_EMISSION");
                blue.SetColor("_EmissionColor", new Color(0.02f, 0.16f, 0.85f, 1f));
                blue.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                AssetDatabase.CreateAsset(blue, matPath);
            }
            Material postMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Generated/Materials/Mat_TerminalPost.mat");
            if (postMat == null)
            {
                postMat = new Material(Shader.Find("Standard"));
                postMat.color = new Color(0.32f, 0.33f, 0.34f, 1f);
                postMat.SetFloat("_Glossiness", 0.2f);
                AssetDatabase.CreateAsset(postMat, "Assets/Generated/Materials/Mat_TerminalPost.mat");
            }

            float sTarget = route.totalLength - 18.0f;
            Vector3 p = route.SamplePosition(sTarget);
            Vector3 t = route.SampleTangent(sTarget); t.y = 0f; t.Normalize();
            var root = new GameObject("TerminalMarker");
            root.transform.SetParent(parent, false);
            root.transform.position = p;
            root.transform.rotation = Quaternion.LookRotation(t, Vector3.up);

            var board = GameObject.CreatePrimitive(PrimitiveType.Cube);
            board.name = "TerminalBoard";
            UnityEngine.Object.DestroyImmediate(board.GetComponent<Collider>());
            board.transform.SetParent(root.transform, false);
            board.transform.localPosition = new Vector3(0f, 0.62f, 0f);
            board.transform.localScale = new Vector3(0.75f, 0.44f, 0.04f);
            var br = board.GetComponent<MeshRenderer>();
            br.sharedMaterial = blue;
            br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
                post.name = "TerminalPost" + (sgn < 0 ? "L" : "R");
                UnityEngine.Object.DestroyImmediate(post.GetComponent<Collider>());
                post.transform.SetParent(root.transform, false);
                post.transform.localPosition = new Vector3(0.44f * sgn, 0.42f, 0.02f);
                post.transform.localScale = new Vector3(0.06f, 0.84f, 0.06f);
                post.GetComponent<MeshRenderer>().sharedMaterial = postMat;
            }
            return root;
        }

        // ------------------------------------------------------------------
        // Terrain
        // ------------------------------------------------------------------
        public static TerrainGrid BuildTerrain(SceneRoute route, PatrolMatLib mats, Transform parent, out GameObject terrainGo)
        {
            samples = BuildSamples(route);
            float cell = 2.0f;
            int nx = Mathf.CeilToInt((TerrainXMax - TerrainXMin) / cell) + 1;
            int nz = Mathf.CeilToInt((TerrainZMax - TerrainZMin) / cell) + 1;
            var grid = new TerrainGrid { xMin = TerrainXMin, zMin = TerrainZMin, cell = cell, nx = nx, nz = nz, h = new float[nx, nz] };
            var verts = new Vector3[nx * nz];
            var normals = new Vector3[nx * nz];
            var colors = new Color[nx * nz];
            var uvs = new Vector2[nx * nz];

            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    float x = TerrainXMin + ix * cell, z = TerrainZMin + iz * cell;
                    float cd, ed, ry, y;
                    Vector3 tan; RouteSample near;
                    Nearest(x, z, out cd, out ed, out ry, out tan, out near);
                    float n1 = PatrolTexLib.Fbm(x * 0.028f + 120f, z * 0.024f + 50f, 4, 301);
                    float n2 = PatrolTexLib.Fbm(x * 0.11f, z * 0.10f, 3, 409);
                    float n3 = PatrolTexLib.Fbm(x * 0.38f, z * 0.36f, 2, 71);
                    float blend = S01(0.25f, 10.5f, ed);
                    float hills = (n1 * 1.9f + n2 * 0.65f) * 2.4f + Mathf.Max(0f, cd - 14f) * 0.095f;
                    // Slight rise on left side of route toward mountain wall; right side falls gently.
                    Vector3 right = new Vector3(tan.z, 0f, -tan.x);
                    float side = Vector3.Dot(new Vector3(x - near.pos.x, 0f, z - near.pos.z), right);
                    hills += side * 0.022f * S01(6f, 28f, ed);
                    y = ry - 0.075f + blend * hills;
                    grid.h[ix, iz] = y;

                    // Keep the forest floor predominantly green (moss) so the V1.1 colour-based road
                    // segmenter does not leak from the dirt road into sunlit brown soil patches.
                    float mossAmt = Mathf.Clamp01(0.86f + (n2 - 0.5f) * 0.30f + S01(0.8f, 7f, ed) * 0.10f + (n3 - 0.5f) * 0.10f);
                    float bright = 0.86f + (n3 - 0.5f) * 0.24f + (n2 - 0.5f) * 0.14f;
                    float warm = 0.96f + (n1 - 0.5f) * 0.10f;
                    colors[ix * nz + iz] = new Color(bright * warm, bright, bright * 0.92f, mossAmt);
                    uvs[ix * nz + iz] = new Vector2(x * 0.1f, z * 0.1f);
                }
            }
            // Smooth vertex normals from height differences.
            for (int iz = 0; iz < nz; iz++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    int ix0 = Mathf.Max(0, ix - 1), ix1 = Mathf.Min(nx - 1, ix + 1);
                    int iz0 = Mathf.Max(0, iz - 1), iz1 = Mathf.Min(nz - 1, iz + 1);
                    float dx = (grid.h[ix1, iz] - grid.h[ix0, iz]) / (cell * (ix1 - ix0));
                    float dz = (grid.h[ix, iz1] - grid.h[ix, iz0]) / (cell * (iz1 - iz0));
                    Vector3 n = new Vector3(-dx, 1f, -dz).normalized;
                    verts[ix * nz + iz] = new Vector3(TerrainXMin + ix * cell, grid.h[ix, iz], TerrainZMin + iz * cell);
                    normals[ix * nz + iz] = n;
                }
            }
            var tris = new int[(nx - 1) * (nz - 1) * 6];
            int ti = 0;
            for (int iz = 0; iz < nz - 1; iz++)
            {
                for (int ix = 0; ix < nx - 1; ix++)
                {
                    int a = ix * nz + (iz + 1);
                    int b = (ix + 1) * nz + (iz + 1);
                    int c = (ix + 1) * nz + iz;
                    int d = ix * nz + iz;
                    tris[ti++] = a; tris[ti++] = b; tris[ti++] = c;
                    tris[ti++] = a; tris[ti++] = c; tris[ti++] = d;
                }
            }
            var mesh = new Mesh { name = "Terrain_V2", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.colors = colors;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            mesh = SaveMeshAsset(mesh, "Assets/Generated/Meshes/Terrain_V2.asset");

            terrainGo = new GameObject("Terrain");
            terrainGo.transform.SetParent(parent, false);
            int terrainLayer = LayerMask.NameToLayer("Terrain");
            if (terrainLayer < 0) terrainLayer = 10;
            terrainGo.layer = terrainLayer;
            var mf = terrainGo.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = terrainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mats.ground;
            // Hills must not throw large hard shadows across the road (keeps vision segmentation stable).
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
            var mc = terrainGo.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            return grid;
        }

        // ------------------------------------------------------------------
        // Roads
        // ------------------------------------------------------------------
        private static void AddRoadStrip(MB mb, Vector3[] pts, float[] widths, float yOffset, bool addShoulders, float shoulderWidth, float texLen)
        {
            int n = pts.Length;
            if (n < 2) return;
            var cum = new float[n];
            for (int i = 1; i < n; i++) cum[i] = cum[i - 1] + Vector3.Distance(pts[i - 1], pts[i]);
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 t0, t1;
                if (i == 0) t0 = pts[1] - pts[0]; else t0 = pts[i] - pts[i - 1];
                if (i + 1 == n - 1) t1 = pts[i + 1] - pts[i]; else t1 = pts[i + 2] - pts[i + 1];
                t0.y = 0f; t1.y = 0f; t0.Normalize(); t1.Normalize();
                Vector3 r0 = new Vector3(t0.z, 0f, -t0.x), r1 = new Vector3(t1.z, 0f, -t1.x);
                float hw0 = widths[i] * 0.5f, hw1 = widths[i + 1] * 0.5f;
                Vector3 p0 = pts[i] + Vector3.up * yOffset;
                Vector3 p1 = pts[i + 1] + Vector3.up * yOffset;
                Vector3 a = p0 - r0 * hw0, b = p0 + r0 * hw0, c = p1 + r1 * hw1, d = p1 - r1 * hw1;
                float v0 = cum[i] / texLen, v1 = cum[i + 1] / texLen;
                mb.AddQuad(0, a, b, c, d, Color.white, Vector3.up,
                    new Vector2(0, v0), new Vector2(1, v0), new Vector2(1, v1), new Vector2(0, v1));
                if (addShoulders)
                {
                    float sw = shoulderWidth * (0.62f + 0.38f * (0.5f + 0.5f * Mathf.Sin(cum[i] * 0.63f + 1.7f)));
                    float sw1 = shoulderWidth * (0.62f + 0.38f * (0.5f + 0.5f * Mathf.Sin(cum[i + 1] * 0.63f + 1.7f)));
                    // V2.5-fix: real-PBR build uses low blend alpha so shoulders sample the dirt
                    // layer without a baked brown vertex multiply. PATROL_REAL_PBR=0 restores the
                    // exact V2.5 procedural vertex color for planner-only ablation builds.
                    bool realPbrShoulder = Environment.GetEnvironmentVariable("PATROL_REAL_PBR") != "0";
                    Color sc = realPbrShoulder
                        ? new Color(1f, 1f, 1f, 0.06f)
                        : new Color(0.56f, 0.54f, 0.44f, 1f);
                    // left shoulder (irregular width, dirt/gravel material, blended into terrain)
                    Vector3 sa = p0 - r0 * (hw0 + sw) + Vector3.down * 0.038f;
                    Vector3 sb = p0 - r0 * (hw0 - 0.02f) + Vector3.down * 0.022f;
                    Vector3 sc2 = p1 - r1 * (hw1 - 0.02f) + Vector3.down * 0.022f;
                    Vector3 sd = p1 - r1 * (hw1 + sw1) + Vector3.down * 0.038f;
                    mb.AddQuad(1, sa, sb, sc2, sd, sc, Vector3.up,
                        new Vector2(0, v0), new Vector2(1, v0), new Vector2(1, v1), new Vector2(0, v1));
                    // right shoulder
                    Vector3 ea = p0 + r0 * (hw0 - 0.02f) + Vector3.down * 0.022f;
                    Vector3 eb = p0 + r0 * (hw0 + sw) + Vector3.down * 0.038f;
                    Vector3 ec = p1 + r1 * (hw1 + sw1) + Vector3.down * 0.038f;
                    Vector3 ed = p1 + r1 * (hw1 - 0.02f) + Vector3.down * 0.022f;
                    mb.AddQuad(1, ea, eb, ec, ed, sc, Vector3.up,
                        new Vector2(0, v0), new Vector2(1, v0), new Vector2(1, v1), new Vector2(0, v1));
                }
            }
        }

        public static void BuildRoads(SceneRoute route, PatrolMatLib mats, Transform parent, out GameObject roadsGo)
        {
            roadsGo = new GameObject("Roads");
            roadsGo.transform.SetParent(parent, false);
            int roadLayer = LayerMask.NameToLayer("Road");
            if (roadLayer < 0) roadLayer = 9;
            roadsGo.layer = roadLayer;

            var mb = new MB(2);
            AddRoadStrip(mb, route.points, route.widths, 0.022f, true, 0.40f, 10.0f);
            if (route.branches != null)
            {
                foreach (var br in route.branches)
                {
                    AddRoadStrip(mb, br.points, br.widths, 0.030f, true, 0.30f, 8.0f);
                }
            }
            var mesh = SaveMeshAsset(mb.ToMesh("RoadNetwork_V2"), "Assets/Generated/Meshes/RoadNetwork_V2.asset");

            var go = new GameObject("RoadSurface");
            go.transform.SetParent(roadsGo.transform, false);
            go.layer = roadLayer;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mats.road, mats.ground };
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;

            // Puddles
            var pmb = new MB(1);
            float[] puddleS = { }; // puddles removed: dark low-albedo patches were segmented as road obstacles by the vision model
            foreach (float f in puddleS)
            {
                float s = route.totalLength * f;
                Vector3 p = route.SamplePosition(s) + Vector3.up * 0.031f;
                Vector3 t = route.SampleTangent(s); t.y = 0f; t.Normalize();
                Vector3 r = new Vector3(t.z, 0f, -t.x);
                float rx = 0.30f + 0.12f * Mathf.Sin(f * 40f);
                float rz = 0.62f + 0.20f * Mathf.Cos(f * 23f);
                float lat = 0.35f * Mathf.Sin(f * 71f) * route.HalfWidthAtS(s) * 0.5f;
                Vector3 c = p + r * lat;
                int seg = 16;
                for (int i = 0; i < seg; i++)
                {
                    float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                    Vector3 d0 = r * (Mathf.Cos(a0) * rx) + t * (Mathf.Sin(a0) * rz);
                    Vector3 d1 = r * (Mathf.Cos(a1) * rx) + t * (Mathf.Sin(a1) * rz);
                    pmb.AddTri(0, c, c + d0, c + d1, Color.white, new Vector2(0.5f, 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a0) * 0.5f, 0.5f + Mathf.Sin(a0) * 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a1) * 0.5f, 0.5f + Mathf.Sin(a1) * 0.5f), Vector3.up);
                }
            }
            var pMesh = SaveMeshAsset(pmb.ToMesh("Puddles_V2"), "Assets/Generated/Meshes/Puddles_V2.asset");
            var pgo = new GameObject("Puddles");
            pgo.transform.SetParent(roadsGo.transform, false);
            pgo.layer = roadLayer;
            pgo.AddComponent<MeshFilter>().sharedMesh = pMesh;
            var pmr = pgo.AddComponent<MeshRenderer>();
            pmr.sharedMaterial = mats.water;
            pmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // ------------------------------------------------------------------
        // Tree / nature mesh builders
        // ------------------------------------------------------------------
        private static void AddConiferMesh(MB mb, float height, float baseR, int tiers, int seg, bool sideSprigs, int detail, System.Random rnd)
        {
            // sub 0 bark, sub 1 foliage (vertex color luminance)
            float trunkTop = height * 0.70f;
            float tr0 = Mathf.Max(0.10f, baseR * 0.095f);
            mb.AddCylinder(new Vector3(0, -0.25f, 0), new Vector3(0, 0.9f, 0), tr0 * 1.55f, tr0 * 1.05f, Mathf.Max(5, seg - 2), Color.white, 0, false, false, 1.5f);
            mb.AddCylinder(new Vector3(0, 0.9f, 0), new Vector3(0, trunkTop, 0), tr0 * 1.05f, tr0 * 0.32f, Mathf.Max(5, seg - 2), Color.white, 0, false, true, 1.5f);
            for (int i = 0; i < tiers; i++)
            {
                float t = tiers > 1 ? i / (float)(tiers - 1) : 0f;
                float baseY = Mathf.Lerp(height * 0.235f, height * 0.78f, t);
                float tierH = Mathf.Lerp(height * 0.31f, height * 0.21f, t);
                float radius = Mathf.Lerp(baseR, baseR * 0.24f, Mathf.Pow(t, 0.85f));
                float jitter = 0.90f + (float)rnd.NextDouble() * 0.20f;
                float shade = Mathf.Lerp(0.60f, 1.03f, t) * (0.88f + (float)rnd.NextDouble() * 0.22f);
                Color col = new Color(shade, shade, shade, 1f);
                float rot = (float)rnd.NextDouble() * Mathf.PI * 2f;
                Vector3 baseCenter = new Vector3((float)(rnd.NextDouble() - 0.5) * 0.10f, baseY, (float)(rnd.NextDouble() - 0.5) * 0.10f);
                Vector3 tip = new Vector3(baseCenter.x, baseY + tierH, baseCenter.z);
                mb.AddCylinder(baseCenter, tip, radius * jitter, 0.025f, seg, col, 1, true, false, 1.2f);
                if (sideSprigs)
                {
                    int nSpr = 4;
                    for (int k = 0; k < nSpr; k++)
                    {
                        float ang = rot + k * Mathf.PI * 2f / nSpr;
                        Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                        Vector3 b = baseCenter + dir * radius * 0.48f + Vector3.up * tierH * 0.10f;
                        Vector3 tip2 = baseCenter + dir * radius * (1.18f + 0.10f * (float)rnd.NextDouble()) + Vector3.up * (tierH * 0.16f + 0.25f);
                        float sh2 = shade * 0.92f;
                        mb.AddCylinder(b, tip2, radius * 0.46f, 0.02f, Mathf.Max(5, seg - 2), new Color(sh2, sh2, sh2, 1f), 1, true, false, 1f);
                    }
                }
            }
            if (detail <= 0)
            {
                // extra top spire for silhouette
                float topY = height * 0.99f;
                mb.AddCylinder(new Vector3(0, height * 0.78f, 0), new Vector3(0, topY, 0), baseR * 0.14f, 0.015f, 5, Color.white * 1.05f, 1, false, false, 1f);
            }
        }

        private static void AddBroadleafMesh(MB mb, float height, float spread, int blobs, int lat, int lon, float noiseAmp, int detail, System.Random rnd)
        {
            float trunkTop = height * 0.56f;
            mb.AddCylinder(new Vector3(0, -0.25f, 0), new Vector3(0, 0.8f, 0), 0.20f, 0.15f, 7, Color.white, 0, false, false, 1.5f);
            mb.AddCylinder(new Vector3(0, 0.8f, 0), new Vector3(0.1f, trunkTop, 0.06f), 0.15f, 0.085f, 7, Color.white, 0, false, true, 1.5f);
            Vector3 crown = new Vector3(0.1f, trunkTop + height * 0.20f, 0.06f);
            if (detail >= 0)
            {
                for (int b = 0; b < 3; b++)
                {
                    float ang = b * Mathf.PI * 2f / 3f + 0.5f;
                    Vector3 end = crown + new Vector3(Mathf.Cos(ang) * spread * 0.55f, -0.1f + (float)rnd.NextDouble() * 0.4f, Mathf.Sin(ang) * spread * 0.55f);
                    mb.AddCylinder(new Vector3(0.1f, trunkTop - 0.1f, 0.06f), end, 0.065f, 0.025f, 5, Color.white, 0, false, false, 1.2f);
                }
            }
            int count = Mathf.Max(1, blobs);
            for (int i = 0; i < count; i++)
            {
                float a = i * 2.399f + (float)rnd.NextDouble() * 0.6f;
                float rr = (i == 0) ? 0f : spread * (0.42f + 0.20f * (float)rnd.NextDouble());
                Vector3 c = crown + new Vector3(Mathf.Cos(a) * rr, ((float)rnd.NextDouble() - 0.35f) * height * 0.16f + (i == 0 ? height * 0.06f : 0f), Mathf.Sin(a) * rr);
                float rad = spread * (0.62f + 0.20f * (float)rnd.NextDouble()) * (i == 0 ? 1.1f : 0.88f);
                float shade = 0.72f + 0.35f * (float)rnd.NextDouble();
                // brighter on top/outer blobs
                shade += Mathf.Clamp01((c.y - crown.y) / (height * 0.2f)) * 0.12f;
                mb.AddSphere(c, new Vector3(rad, rad * 0.78f, rad), lat, lon, new Color(shade, shade, shade, 1f), 1, noiseAmp, i * 7 + 3);
            }
        }

        private static void AddShrubMesh(MB mb, float radius, int lat, int lon, System.Random rnd)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = i * 2.1f + (float)rnd.NextDouble();
                float rr = i == 0 ? 0f : radius * 0.55f;
                Vector3 c = new Vector3(Mathf.Cos(a) * rr, radius * (i == 0 ? 0.55f : 0.38f), Mathf.Sin(a) * rr);
                float rad = radius * (i == 0 ? 0.85f : 0.62f);
                float shade = 0.75f + 0.30f * (float)rnd.NextDouble();
                mb.AddSphere(c, new Vector3(rad, rad * 0.72f, rad), lat, lon, new Color(shade, shade, shade, 1f), 0, 0.22f, i * 11 + 2);
            }
        }

        private static void AddRockMesh(MB mb, float rx, float ry, float rz, int lat, int lon, float noiseAmp, System.Random rnd)
        {
            Vector3 c = new Vector3(0f, ry * 0.55f, 0f);
            float s = 0.85f + 0.32f * (float)rnd.NextDouble();
            mb.AddSphere(c, new Vector3(rx * s, ry * s, rz * s), lat, lon, Color.white, 0, noiseAmp, 5);
        }

        private static void AddLogMesh(MB mb)
        {
            Color barkC = Color.white;
            mb.AddCylinder(new Vector3(-1.7f, 0.24f, 0f), new Vector3(1.7f, 0.24f, 0.08f), 0.24f, 0.20f, 10, barkC, 0, true, true, 1.5f);
            mb.AddCylinder(new Vector3(0.45f, 0.3f, 0.02f), new Vector3(1.25f, 0.95f, 0.05f), 0.085f, 0.03f, 6, barkC, 0, true, true, 1.5f);
            mb.AddCylinder(new Vector3(-0.65f, 0.3f, 0.03f), new Vector3(-1.35f, 0.85f, 0.12f), 0.07f, 0.025f, 6, barkC, 0, true, true, 1.5f);
            // moss patches as second submesh? keep bark only; add cut ring surfaces on ends
            mb.AddCylinder(new Vector3(-1.72f, 0.24f, 0f), new Vector3(-1.70f, 0.24f, 0f), 0.205f, 0.205f, 10, Color.white, 1, true, true, 1f);
            mb.AddCylinder(new Vector3(1.70f, 0.24f, 0.08f), new Vector3(1.72f, 0.24f, 0.08f), 0.18f, 0.18f, 10, Color.white, 1, true, true, 1f);
        }

        private static void AddSignMesh(MB mb, int dir) // 0 straight, 1 left, 2 right
        {
            // sub0 wood post, sub1 white board, sub2 orange arrow, sub3 graphite frame
            mb.AddCylinder(new Vector3(0, -0.15f, 0f), new Vector3(0, 1.48f, 0f), 0.050f, 0.042f, 8, Color.white, 0, true, true, 1.5f);
            mb.AddBox(new Vector3(0, 1.24f, 0.015f), new Vector3(0.68f, 0.42f, 0.035f), Color.white, 3, null, 1f);
            mb.AddBox(new Vector3(0, 1.24f, 0.040f), new Vector3(0.62f, 0.36f, 0.028f), Color.white, 1, null, 1f);
            float z = 0.062f;
            if (dir == 0)
            {
                mb.AddBox(new Vector3(0, 1.20f, z), new Vector3(0.078f, 0.25f, 0.018f), Color.white, 2, null, 1f);
                mb.AddBox(new Vector3(-0.062f, 1.285f, z), new Vector3(0.17f, 0.065f, 0.018f), Color.white, 2, Quaternion.Euler(0, 0, 45f), 1f);
                mb.AddBox(new Vector3(0.062f, 1.285f, z), new Vector3(0.17f, 0.065f, 0.018f), Color.white, 2, Quaternion.Euler(0, 0, -45f), 1f);
            }
            else
            {
                float sgn = dir == 1 ? -1f : 1f;
                mb.AddBox(new Vector3(-sgn * 0.045f, 1.235f, z), new Vector3(0.24f, 0.078f, 0.018f), Color.white, 2, null, 1f);
                mb.AddBox(new Vector3(sgn * 0.080f, 1.305f, z), new Vector3(0.19f, 0.065f, 0.018f), Color.white, 2, Quaternion.Euler(0, 0, sgn * 45f), 1f);
                mb.AddBox(new Vector3(sgn * 0.080f, 1.165f, z), new Vector3(0.19f, 0.065f, 0.018f), Color.white, 2, Quaternion.Euler(0, 0, -sgn * 45f), 1f);
            }
        }

        // GLSL-style smoothstep(edge0, edge1, x) -> 0..1 (Unity Mathf.SmoothStep lerps between from/to!).
        private static float S01(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static GameObject InstantiatePrefabIn(GameObject prefab, Transform parent)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            if (go == null) { Debug.LogError("Prefab instantiate failed: " + (prefab != null ? prefab.name : "null")); return new GameObject("MissingPrefab"); }
            go.transform.SetParent(parent, false);
            return go;
        }

        private static GameObject MakeNaturePrefab(string name, Mesh l0, Material[] m0, Mesh l1, Material[] m1, Mesh l2, Material[] m2, float lod0H, float lod1H, float lod2H, float colRadius, float colHeight, Transform parent, bool addCollider)
        {
            var root = new GameObject(name);
            int vegLayer = LayerMask.NameToLayer("Vegetation");
            if (vegLayer < 0) vegLayer = 11;
            int obsLayer = LayerMask.NameToLayer("Obstacle");
            if (obsLayer < 0) obsLayer = 12;
            root.layer = vegLayer;
            var lg = root.AddComponent<LODGroup>();
            Mesh[] ms = { l0, l1, l2 };
            Material[][] mats = { m0, m1, m2 };
            float[] hs = { lod0H, lod1H, lod2H };
            var lods = new LOD[3];
            for (int i = 0; i < 3; i++)
            {
                if (ms[i] == null) continue;
                var go = new GameObject("LOD" + i);
                go.transform.SetParent(root.transform, false);
                go.layer = vegLayer;
                go.AddComponent<MeshFilter>().sharedMesh = ms[i];
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats[i];
                // No canopy shadow cast: keeps the dirt road evenly lit for deterministic vision segmentation.
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                lods[i] = new LOD(hs[i], new Renderer[] { mr });
            }
            lg.SetLODs(lods);
            lg.RecalculateBounds();
            lg.fadeMode = LODFadeMode.None;
            if (addCollider)
            {
                var cc = root.AddComponent<CapsuleCollider>();
                cc.radius = colRadius;
                cc.height = colHeight;
                cc.center = new Vector3(0, colHeight * 0.5f, 0);
                // Collider layer handled by root layer; fine.
            }
            PatrolTexLib.EnsureDir("Assets/Prefabs/Nature");
            string path = "Assets/Prefabs/Nature/" + name + ".prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        private static GameObject MakeSimplePrefab(string name, Mesh mesh, Material[] mats, float colRadius, float colHeight, bool addCollider)
        {
            var root = new GameObject(name);
            int veg = LayerMask.NameToLayer("Obstacle");
            if (veg < 0) veg = 12;
            root.layer = veg;
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.receiveShadows = true;
            if (addCollider)
            {
                var bc = root.AddComponent<BoxCollider>();
                bc.size = new Vector3(colRadius * 2f, colHeight, colRadius * 1.2f);
                bc.center = new Vector3(0, colHeight * 0.5f, 0);
            }
            PatrolTexLib.EnsureDir("Assets/Prefabs/Nature");
            string path = "Assets/Prefabs/Nature/" + name + ".prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        // ------------------------------------------------------------------
        // Forest / grass / rocks / signs
        // ------------------------------------------------------------------
        public static void BuildForest(SceneRoute route, PatrolMatLib mats, TerrainGrid terrain, Transform parent)
        {
            string md = "Assets/Generated/Meshes/Nature";
            var rnd = new System.Random(20261217);

            // ---- Prefab mesh assets ----
            var mb = new MB(2); AddConiferMesh(mb, 7.2f, 1.12f, 6, 9, true, 1, rnd);
            var conA0 = SaveMeshAsset(mb.ToMesh("Conifer_A_LOD0"), md + "/Conifer_A_LOD0.asset");
            mb = new MB(2); AddConiferMesh(mb, 6.6f, 1.02f, 4, 6, false, 0, rnd);
            var conA1 = SaveMeshAsset(mb.ToMesh("Conifer_A_LOD1"), md + "/Conifer_A_LOD1.asset");
            mb = new MB(2); AddConiferMesh(mb, 7.2f, 1.08f, 2, 5, false, -1, rnd);
            var conA2 = SaveMeshAsset(mb.ToMesh("Conifer_A_LOD2"), md + "/Conifer_A_LOD2.asset");
            var conMats = new[] { mats.bark, mats.conifer };
            var conA = MakeNaturePrefab("Conifer_A", conA0, conMats, conA1, conMats, conA2, conMats, 0.40f, 0.12f, 0.035f, 0.25f, 2.6f, parent, true);

            mb = new MB(2); AddConiferMesh(mb, 8.3f, 1.04f, 7, 9, true, 1, rnd);
            var conB0 = SaveMeshAsset(mb.ToMesh("Conifer_B_LOD0"), md + "/Conifer_B_LOD0.asset");
            mb = new MB(2); AddConiferMesh(mb, 7.4f, 0.96f, 4, 6, false, 0, rnd);
            var conB1 = SaveMeshAsset(mb.ToMesh("Conifer_B_LOD1"), md + "/Conifer_B_LOD1.asset");
            mb = new MB(2); AddConiferMesh(mb, 8.3f, 1.00f, 2, 5, false, -1, rnd);
            var conB2 = SaveMeshAsset(mb.ToMesh("Conifer_B_LOD2"), md + "/Conifer_B_LOD2.asset");
            var conB = MakeNaturePrefab("Conifer_B", conB0, conMats, conB1, conMats, conB2, conMats, 0.40f, 0.12f, 0.035f, 0.23f, 2.6f, parent, true);

            mb = new MB(2); AddBroadleafMesh(mb, 5.9f, 1.48f, 6, 7, 9, 0.16f, 1, rnd);
            var brdA0 = SaveMeshAsset(mb.ToMesh("Broadleaf_A_LOD0"), md + "/Broadleaf_A_LOD0.asset");
            mb = new MB(2); AddBroadleafMesh(mb, 5.6f, 1.35f, 2, 5, 7, 0.13f, 0, rnd);
            var brdA1 = SaveMeshAsset(mb.ToMesh("Broadleaf_A_LOD1"), md + "/Broadleaf_A_LOD1.asset");
            mb = new MB(2); AddBroadleafMesh(mb, 5.9f, 1.48f, 1, 4, 6, 0.10f, -1, rnd);
            var brdA2 = SaveMeshAsset(mb.ToMesh("Broadleaf_A_LOD2"), md + "/Broadleaf_A_LOD2.asset");
            var brdMats = new[] { mats.bark, mats.broadleaf };
            var brdA = MakeNaturePrefab("Broadleaf_A", brdA0, brdMats, brdA1, brdMats, brdA2, brdMats, 0.38f, 0.11f, 0.032f, 0.22f, 2.3f, parent, true);

            mb = new MB(2); AddBroadleafMesh(mb, 5.1f, 1.28f, 5, 7, 9, 0.18f, 1, rnd);
            var brdB0 = SaveMeshAsset(mb.ToMesh("Broadleaf_B_LOD0"), md + "/Broadleaf_B_LOD0.asset");
            mb = new MB(2); AddBroadleafMesh(mb, 4.9f, 1.18f, 2, 5, 7, 0.12f, 0, rnd);
            var brdB1 = SaveMeshAsset(mb.ToMesh("Broadleaf_B_LOD1"), md + "/Broadleaf_B_LOD1.asset");
            mb = new MB(2); AddBroadleafMesh(mb, 5.1f, 1.28f, 1, 4, 6, 0.10f, -1, rnd);
            var brdB2 = SaveMeshAsset(mb.ToMesh("Broadleaf_B_LOD2"), md + "/Broadleaf_B_LOD2.asset");
            var brdB = MakeNaturePrefab("Broadleaf_B", brdB0, brdMats, brdB1, brdMats, brdB2, brdMats, 0.38f, 0.11f, 0.032f, 0.20f, 2.2f, parent, true);

            mb = new MB(1); AddShrubMesh(mb, 0.72f, 5, 7, rnd);
            var shr0 = SaveMeshAsset(mb.ToMesh("Shrub_A_LOD0"), md + "/Shrub_A_LOD0.asset");
            mb = new MB(1); AddShrubMesh(mb, 0.80f, 3, 5, rnd);
            var shr1 = SaveMeshAsset(mb.ToMesh("Shrub_A_LOD1"), md + "/Shrub_A_LOD1.asset");
            var shrubPrefab = MakeNaturePrefab("Shrub_A", shr0, new[] { mats.shrub }, shr1, new[] { mats.shrub }, null, null, 0.22f, 0.05f, 0.01f, 0.5f, 1.1f, parent, false);

            mb = new MB(1); AddRockMesh(mb, 1.25f, 0.85f, 1.05f, 11, 14, 0.24f, rnd);
            var rockA0 = SaveMeshAsset(mb.ToMesh("Rock_A_LOD0"), md + "/Rock_A_LOD0.asset");
            mb = new MB(1); AddRockMesh(mb, 1.2f, 0.82f, 1.0f, 7, 9, 0.22f, rnd);
            var rockA1 = SaveMeshAsset(mb.ToMesh("Rock_A_LOD1"), md + "/Rock_A_LOD1.asset");
            mb = new MB(1); AddRockMesh(mb, 1.2f, 0.8f, 0.95f, 4, 6, 0.18f, rnd);
            var rockA2 = SaveMeshAsset(mb.ToMesh("Rock_A_LOD2"), md + "/Rock_A_LOD2.asset");
            var rockPrefab = MakeNaturePrefab("Rock_A", rockA0, new[] { mats.rock }, rockA1, new[] { mats.rock }, rockA2, new[] { mats.rock }, 0.28f, 0.09f, 0.025f, 1.0f, 0.9f, parent, true);
            mb = new MB(1); AddRockMesh(mb, 2.1f, 1.25f, 1.4f, 12, 15, 0.26f, rnd);
            var rockB0 = SaveMeshAsset(mb.ToMesh("Rock_B_LOD0"), md + "/Rock_B_LOD0.asset");
            mb = new MB(1); AddRockMesh(mb, 2.0f, 1.2f, 1.35f, 7, 9, 0.22f, rnd);
            var rockB1 = SaveMeshAsset(mb.ToMesh("Rock_B_LOD1"), md + "/Rock_B_LOD1.asset");
            var rockPrefabB = MakeNaturePrefab("Rock_B", rockB0, new[] { mats.rock }, rockB1, new[] { mats.rock }, rockA2, new[] { mats.rock }, 0.30f, 0.10f, 0.025f, 1.6f, 1.3f, parent, true);

            mb = new MB(2); AddLogMesh(mb);
            var logMesh = SaveMeshAsset(mb.ToMesh("Log_A"), md + "/Log_A.asset");
            var logMats = new Material[] { mats.bark, mats.carAccent };
            var logPrefab = MakeSimplePrefab("Log_A", logMesh, logMats, 0.3f, 0.45f, true);

            // ---- Signs ----
            for (int dir = 0; dir < 3; dir++)
            {
                mb = new MB(4); AddSignMesh(mb, dir);
                var signMesh = SaveMeshAsset(mb.ToMesh("Sign_" + dir), md + "/Sign_" + dir + ".asset");
                var signMats = new Material[] { mats.marker, mats.carAccent, mats.carPaint, mats.carGraphite };
                var sp = MakeSimplePrefab("Sign_" + (dir == 0 ? "Straight" : (dir == 1 ? "Left" : "Right")), signMesh, signMats, 0.06f, 1.5f, true);
            }

            // ---- Near-field prefab instances ----
            var nearRoot = new GameObject("Forest_Near");
            nearRoot.transform.SetParent(parent, false);
            var farRoot = new GameObject("Forest_Far");
            farRoot.transform.SetParent(parent, false);
            var grassRoot = new GameObject("Grass");
            grassRoot.transform.SetParent(parent, false);

            GameObject conAP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Conifer_A.prefab");
            GameObject conBP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Conifer_B.prefab");
            GameObject brdAP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Broadleaf_A.prefab");
            GameObject brdBP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Broadleaf_B.prefab");
            GameObject shrP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Shrub_A.prefab");
            GameObject rockAP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Rock_A.prefab");
            GameObject rockBP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Rock_B.prefab");
            GameObject logP = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Log_A.prefab");

            int spawnArea = 0;
            int countCon = 0, countBrd = 0, countShr = 0, countRock = 0, countLog = 0;
            for (int attempt = 0; attempt < 14000 && (countCon < 82 || countBrd < 48 || countShr < 75 || countRock < 42 || countLog < 6); attempt++)
            {
                float x = Mathf.Lerp(TerrainXMin + 6f, TerrainXMax - 6f, (float)rnd.NextDouble());
                float z = Mathf.Lerp(TerrainZMin + 8f, TerrainZMax - 8f, (float)rnd.NextDouble());
                float cd, ed, ry, _; Vector3 tan; RouteSample near;
                Nearest(x, z, out cd, out ed, out ry, out tan, out near);
                if (ed < 0.85f) continue;
                if (cd > 58f) continue;
                if (z < 9f && Mathf.Abs(x) < 4.5f) continue; // keep spawn clearing open
                float y = terrain.Height(x, z) - 0.06f;
                int pick = rnd.Next(100);
                if (pick < 34 && countCon < 82 && ed > 6.2f && ed < 17f && cd < 40f)
                {
                    var prefab = rnd.Next(2) == 0 ? conAP : conBP;
                    var go = InstantiatePrefabIn(prefab, nearRoot.transform);
                    float sc = 0.72f + (float)rnd.NextDouble() * 0.32f;
                    go.transform.position = new Vector3(x, y, z);
                    go.transform.rotation = Quaternion.Euler(0f, (float)rnd.NextDouble() * 360f, 0f);
                    go.transform.localScale = Vector3.one * sc;
                    // Child LOD renderers inherit prefab layer; collider root layer Obstacle for wheel blocking.
                    countCon++;
                }
                else if (pick < 52 && countBrd < 48 && ed > 6.8f && ed < 16f && cd < 34f)
                {
                    var prefab = rnd.Next(2) == 0 ? brdAP : brdBP;
                    var go = InstantiatePrefabIn(prefab, nearRoot.transform);
                    float sc = 0.74f + (float)rnd.NextDouble() * 0.32f;
                    go.transform.position = new Vector3(x, y, z);
                    go.transform.rotation = Quaternion.Euler(0f, (float)rnd.NextDouble() * 360f, 0f);
                    go.transform.localScale = Vector3.one * sc;
                    countBrd++;
                }
                else if (pick < 70 && countShr < 75 && ed > 1.9f && ed < 10f)
                {
                    var go = InstantiatePrefabIn(shrP, nearRoot.transform);
                    go.transform.position = new Vector3(x, y + 0.02f, z);
                    go.transform.rotation = Quaternion.Euler(0f, (float)rnd.NextDouble() * 360f, 0f);
                    go.transform.localScale = Vector3.one * (0.68f + (float)rnd.NextDouble() * 0.65f);
                    countShr++;
                }
                else if (pick < 84 && countRock < 42 && ed > 3.6f && cd < 24f)
                {
                    var prefab = rnd.Next(3) == 0 ? rockBP : rockAP;
                    var go = InstantiatePrefabIn(prefab, nearRoot.transform);
                    go.transform.position = new Vector3(x, y + 0.02f, z);
                    go.transform.rotation = Quaternion.Euler((float)(rnd.NextDouble() - 0.5) * 12f, (float)rnd.NextDouble() * 360f, (float)(rnd.NextDouble() - 0.5) * 12f);
                    go.transform.localScale = Vector3.one * (0.48f + (float)rnd.NextDouble() * 0.55f);
                    countRock++;
                }
                else if (countLog < 6 && ed > 2.9f && ed < 6.5f)
                {
                    var go = InstantiatePrefabIn(logP, nearRoot.transform);
                    Vector3 r = new Vector3(tan.z, 0, -tan.x);
                    go.transform.position = new Vector3(x, terrain.Height(x, z) + 0.02f, z);
                    float yaw = Mathf.Atan2(tan.x, tan.z) * Mathf.Rad2Deg + (float)(rnd.NextDouble() - 0.5) * 40f;
                    go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    go.transform.localScale = Vector3.one * (0.80f + (float)rnd.NextDouble() * 0.30f);
                    countLog++;
                }
            }

            // ---- Far forest combined chunks ----
            int chunkX = 4, chunkZ = 5;
            float bxMin = TerrainXMin - 10f, bxMax = TerrainXMax + 10f, bzMin = TerrainZMin - 10f, bzMax = TerrainZMax + 10f;
            var chunkMB = new MB[chunkX * chunkZ];
            var chunkCount = new int[chunkX * chunkZ];
            for (int i = 0; i < chunkMB.Length; i++) chunkMB[i] = new MB(3); // 0 bark, 1 conifer, 2 broadleaf
            int farTrees = 0;
            for (int attempt = 0; attempt < 2600 && farTrees < 520; attempt++)
            {
                float x = Mathf.Lerp(bxMin, bxMax, (float)rnd.NextDouble());
                float z = Mathf.Lerp(bzMin, bzMax, (float)rnd.NextDouble());
                float cd, ed, ry, _; Vector3 tan; RouteSample near;
                Nearest(x, z, out cd, out ed, out ry, out tan, out near);
                if (ed < 9.5f) continue;
                float y = terrain.Height(x, z) - 0.15f;
                int cx = Mathf.Clamp((int)((x - bxMin) / (bxMax - bxMin) * chunkX), 0, chunkX - 1);
                int cz = Mathf.Clamp((int)((z - bzMin) / (bzMax - bzMin) * chunkZ), 0, chunkZ - 1);
                var cmb = chunkMB[cz * chunkX + cx];
                if (chunkCount[cz * chunkX + cx] > 55) continue;
                bool conifer = rnd.Next(100) < 72;
                Vector3 basePos = new Vector3(x, y, z);
                float height = conifer ? 5.6f + (float)rnd.NextDouble() * 3.4f : 4.2f + (float)rnd.NextDouble() * 2.4f;
                float radius = conifer ? height * 0.155f : height * 0.24f;
                // trunk
                cmb.AddCylinder(basePos, basePos + Vector3.up * height * 0.55f, 0.13f, 0.05f, 5, Color.white, 0, false, false, 1f);
                if (conifer)
                {
                    int tiers = 4;
                    for (int ti = 0; ti < tiers; ti++)
                    {
                        float t = ti / (float)(tiers - 1);
                        float by = height * (0.22f + t * 0.58f);
                        float rr = Mathf.Lerp(radius, radius * 0.22f, t) * (0.88f + (float)rnd.NextDouble() * 0.25f);
                        float th = height * Mathf.Lerp(0.30f, 0.22f, t);
                        float sh = Mathf.Lerp(0.62f, 1.0f, t) * (0.86f + (float)rnd.NextDouble() * 0.26f);
                        cmb.AddCylinder(basePos + Vector3.up * by, basePos + Vector3.up * (by + th), rr, 0.02f, 6, new Color(sh, sh, sh, 1f), 1, false, false, 1f);
                    }
                }
                else
                {
                    Vector3 cc = basePos + Vector3.up * (height * 0.72f);
                    int nb = 2;
                    for (int b = 0; b < nb; b++)
                    {
                        Vector3 off = b == 0 ? Vector3.zero : new Vector3((float)(rnd.NextDouble() - 0.5) * radius * 0.9f, -0.2f, (float)(rnd.NextDouble() - 0.5) * radius * 0.9f);
                        float rad = radius * (b == 0 ? 0.95f : 0.7f);
                        float sh = 0.78f + (float)rnd.NextDouble() * 0.28f;
                        cmb.AddSphere(cc + off, new Vector3(rad, rad * 0.8f, rad), 4, 6, new Color(sh, sh, sh, 1f), 2, 0.12f, farTrees + b);
                    }
                }
                chunkCount[cz * chunkX + cx]++;
                farTrees++;
            }
            var chunkMats = new[] { mats.bark, mats.conifer, mats.broadleaf };
            for (int i = 0; i < chunkMB.Length; i++)
            {
                if (chunkMB[i].verts.Count == 0) continue;
                var m = SaveMeshAsset(chunkMB[i].ToMesh("ForestChunk_" + i), md + "/ForestChunk_" + i + ".asset");
                var go = new GameObject("ForestChunk_" + i);
                go.transform.SetParent(farRoot.transform, false);
                int vegLayer = LayerMask.NameToLayer("Vegetation"); if (vegLayer < 0) vegLayer = 11;
                go.layer = vegLayer;
                go.AddComponent<MeshFilter>().sharedMesh = m;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = chunkMats;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }

            // ---- Grass combined chunks ----
            int gx = 4, gz = 5;
            var grassMB = new MB[gx * gz];
            for (int i = 0; i < grassMB.Length; i++) grassMB[i] = new MB(1);
            for (int attempt = 0; attempt < 36000; attempt++)
            {
                float x = Mathf.Lerp(TerrainXMin + 1f, TerrainXMax - 1f, (float)rnd.NextDouble());
                float z = Mathf.Lerp(TerrainZMin + 1f, TerrainZMax - 1f, (float)rnd.NextDouble());
                float cd, ed, ry, _; Vector3 tan; RouteSample near;
                Nearest(x, z, out cd, out ed, out _, out tan, out near);
                if (ed < 0.55f || ed > 4.2f) continue;
                // density falls with distance from road edge
                if (rnd.NextDouble() > Mathf.Lerp(0.88f, 0.10f, Mathf.Clamp01((ed - 0.55f) / 3.65f))) continue;
                int cx = Mathf.Clamp((int)((x - TerrainXMin) / (TerrainXMax - TerrainXMin) * gx), 0, gx - 1);
                int cz = Mathf.Clamp((int)((z - TerrainZMin) / (TerrainZMax - TerrainZMin) * gz), 0, gz - 1);
                var gmb = grassMB[cz * gx + cx];
                float y = terrain.Height(x, z) - 0.012f;
                float yaw0 = (float)rnd.NextDouble() * Mathf.PI;
                Color baseC = new Color(0.52f, 0.60f, 0.40f, 1f);
                Color tipC = new Color(0.93f, 1.0f, 0.74f, 1f);
                // Tapered blades, not rectangular paper cards.
                for (int q = 0; q < 4; q++)
                {
                    float a = yaw0 + q * Mathf.PI / 4f + ((float)rnd.NextDouble() - 0.5f) * 0.4f;
                    float h = 0.055f + (float)rnd.NextDouble() * 0.13f;
                    float w = 0.012f + (float)rnd.NextDouble() * 0.020f;
                    Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    Vector3 off = new Vector3(-dir.z, 0f, dir.x) * ((float)rnd.NextDouble() - 0.5f) * 0.10f;
                    Vector3 b0 = new Vector3(x, y, z) + off - dir * w, b1 = new Vector3(x, y, z) + off + dir * w;
                    Vector3 bend = dir * (((float)rnd.NextDouble() - 0.3f) * 0.055f);
                    Vector3 mid0 = Vector3.Lerp(b0, b1, 0.28f) + Vector3.up * h * 0.55f + bend * 0.45f;
                    Vector3 mid1 = Vector3.Lerp(b0, b1, 0.72f) + Vector3.up * h * 0.55f + bend * 0.45f;
                    Vector3 tip = new Vector3(x, y, z) + off + Vector3.up * h + bend;
                    float u0 = (float)rnd.NextDouble(), v0 = (float)rnd.NextDouble();
                    float u1 = Mathf.Min(0.98f, u0 + 0.10f), v1 = Mathf.Min(0.98f, v0 + 0.24f);
                    gmb.AddQuad(0, b0, b1, mid1, mid0, Color.white, Vector3.up,
                        new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u1, Mathf.Lerp(v0, v1, 0.55f)), new Vector2(u0, Mathf.Lerp(v0, v1, 0.55f)));
                    int vi = gmb.verts.Count - 4;
                    gmb.colors[vi] = baseC; gmb.colors[vi + 1] = baseC; gmb.colors[vi + 2] = Color.Lerp(baseC, tipC, 0.6f); gmb.colors[vi + 3] = Color.Lerp(baseC, tipC, 0.6f);
                    gmb.AddTri(0, mid0, mid1, tip, Color.white, Vector3.up,
                        new Vector2(u0, Mathf.Lerp(v0, v1, 0.55f)), new Vector2(u1, Mathf.Lerp(v0, v1, 0.55f)), new Vector2((u0 + u1) * 0.5f, v1));
                    int ti2 = gmb.verts.Count - 3;
                    gmb.colors[ti2] = Color.Lerp(baseC, tipC, 0.6f); gmb.colors[ti2 + 1] = Color.Lerp(baseC, tipC, 0.6f); gmb.colors[ti2 + 2] = tipC;
                }
            }
            for (int i = 0; i < grassMB.Length; i++)
            {
                if (grassMB[i].verts.Count == 0) continue;
                var m = SaveMeshAsset(grassMB[i].ToMesh("GrassChunk_" + i), md + "/GrassChunk_" + i + ".asset");
                var go = new GameObject("GrassChunk_" + i);
                go.transform.SetParent(grassRoot.transform, false);
                int vegLayer = LayerMask.NameToLayer("Vegetation"); if (vegLayer < 0) vegLayer = 11;
                go.layer = vegLayer;
                go.AddComponent<MeshFilter>().sharedMesh = m;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mats.grass;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
            }

            // ---- Signposts at start / before junctions ----
            PlaceSigns(route, terrain, parent, mats);
        }

        private static void PlaceSigns(SceneRoute route, TerrainGrid terrain, Transform parent, PatrolMatLib mats)
        {
            var root = new GameObject("Signs");
            root.transform.SetParent(parent, false);
            GameObject signS = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Sign_Straight.prefab");
            GameObject signL = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Sign_Left.prefab");
            GameObject signR = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Nature/Sign_Right.prefab");

            var defs = new List<Tuple<float, int>>();
            defs.Add(Tuple.Create(7f, 0));
            defs.Add(Tuple.Create(route.totalLength * 0.285f - 9f, 2));
            defs.Add(Tuple.Create(route.totalLength * 0.435f - 9f, 1));
            defs.Add(Tuple.Create(route.totalLength * 0.585f - 9f, 1));
            defs.Add(Tuple.Create(route.totalLength * 0.74f, 0));
            defs.Add(Tuple.Create(route.totalLength - 10f, 0));
            foreach (var d in defs)
            {
                float s = Mathf.Clamp(d.Item1, 2f, route.totalLength - 2f);
                Vector3 p = route.SamplePosition(s);
                Vector3 t = route.SampleTangent(s); t.y = 0f; t.Normalize();
                Vector3 right = new Vector3(t.z, 0f, -t.x);
                float hw = route.HalfWidthAtS(s);
                Vector3 pos = p + right * (hw + 0.58f);
                float gy = terrain != null ? terrain.Height(pos.x, pos.z) : p.y;
                pos.y = Mathf.Max(gy, p.y - 0.05f);
                GameObject prefab = d.Item2 == 0 ? signS : (d.Item2 == 1 ? signL : signR);
                var go = InstantiatePrefabIn(prefab, root.transform);
                go.transform.position = pos;
                // Sign front (+Z) faces approaching driver: opposite of tangent.
                Vector3 facing = new Vector3(-t.x, 0f, -t.z);
                go.transform.rotation = Quaternion.LookRotation(facing, Vector3.up) * Quaternion.Euler(0f, -18f, 0f);
                go.transform.localScale = Vector3.one * 1.05f;
            }
        }

        // ------------------------------------------------------------------
        // Mountains
        // ------------------------------------------------------------------
        public static void BuildMountains(PatrolMatLib mats, Transform parent)
        {
            var mb = new MB(1);
            Vector3 center = new Vector3(5f, 0f, 155f);
            int angSeg = 96;
            float[] radii = { 270f, 310f, 355f, 405f, 455f };
            var grid = new Vector3[angSeg + 1, radii.Length];
            for (int a = 0; a <= angSeg; a++)
            {
                float ang = a / (float)angSeg * Mathf.PI * 2f;
                Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                for (int r = 0; r < radii.Length; r++)
                {
                    float rad = radii[r];
                    float n = PatrolTexLib.Fbm(ang * 4.2f + 10f, r * 1.7f + 3f, 4, 811);
                    float n2 = PatrolTexLib.Fbm(ang * 9.5f + 30f, r * 4.0f + 7f, 3, 929);
                    float baseRise = Mathf.Max(0f, rad - 262f) * 0.18f;
                    float h = baseRise + (n * 17f + n2 * 6.5f) * S01(0f, 1f, (rad - 262f) / 120f) - 1.2f;
                    if (r == 0) h = 0.4f;
                    if (r == radii.Length - 1) h = Mathf.Max(h, 36f);
                    grid[a, r] = center + dir * rad + Vector3.up * h;
                }
            }
            for (int a = 0; a < angSeg; a++)
            {
                for (int r = 0; r < radii.Length - 1; r++)
                {
                    Vector3 p00 = grid[a, r], p01 = grid[a, r + 1], p10 = grid[a + 1, r], p11 = grid[a + 1, r + 1];
                    Vector3 mid = (p00 + p01 + p10 + p11) * 0.25f;
                    Vector3 hint = (Vector3.up * 0.5f + (center - mid).normalized * 0.5f).normalized;
                    mb.AddQuad(0, p00, p01, p11, p10, Color.white, hint,
                        new Vector2(a / (float)angSeg * 8f, r / 5f), new Vector2(a / (float)angSeg * 8f, (r + 1) / 5f),
                        new Vector2((a + 1) / (float)angSeg * 8f, (r + 1) / 5f), new Vector2((a + 1) / (float)angSeg * 8f, r / 5f));
                }
            }
            var mesh = SaveMeshAsset(mb.ToMesh("Mountains_V2"), "Assets/Generated/Meshes/Mountains_V2.asset");
            var go = new GameObject("Mountains");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mats.mountain;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }
    }
}





