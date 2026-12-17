using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEditor;

namespace PatrolV2.EditorTools
{
    /// <summary>多子网格网格构建器：所有车辆、道路、地形、植被模型都由代码生成并可复现。</summary>
    public class MB
    {
        public List<Vector3> verts = new List<Vector3>();
        public List<Vector3> normals = new List<Vector3>();
        public List<Vector2> uvs = new List<Vector2>();
        public List<Color> colors = new List<Color>();
        public List<List<int>> tris;
        public int defaultSub = 0;

        public MB(int submeshCount)
        {
            tris = new List<List<int>>();
            for (int i = 0; i < submeshCount; i++) tris.Add(new List<int>());
        }

        public int AddVert(Vector3 p, Vector3 n, Vector2 uv, Color c)
        {
            verts.Add(p); normals.Add(n); uvs.Add(uv); colors.Add(c);
            return verts.Count - 1;
        }

        public void AddTri(int sub, Vector3 a, Vector3 b, Vector3 c, Color col, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 normalHint)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-12f) return;
            if (Vector3.Dot(n, normalHint) < 0f)
            {
                Vector3 tmp = b; b = c; c = tmp;
                Vector2 tu = ub; ub = uc; uc = tu;
                n = Vector3.Cross(b - a, c - a);
            }
            n.Normalize();
            int i0 = AddVert(a, n, ua, col);
            int i1 = AddVert(b, n, ub, col);
            int i2 = AddVert(c, n, uc, col);
            var list = tris[Mathf.Clamp(sub, 0, tris.Count - 1)];
            list.Add(i0); list.Add(i1); list.Add(i2);
        }

        public void AddQuad(int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, Vector3 normalHint,
            Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(n, normalHint) < 0f)
            {
                Vector3 tb = b; b = d; d = tb;
                Vector2 tu = ub; ub = ud; ud = tu;
                n = Vector3.Cross(b - a, c - a);
            }
            if (n.sqrMagnitude < 1e-12f) return;
            n.Normalize();
            int i0 = AddVert(a, n, ua, col);
            int i1 = AddVert(b, n, ub, col);
            int i2 = AddVert(c, n, uc, col);
            int i3 = AddVert(d, n, ud, col);
            var list = tris[Mathf.Clamp(sub, 0, tris.Count - 1)];
            list.Add(i0); list.Add(i1); list.Add(i2); list.Add(i0); list.Add(i2); list.Add(i3);
        }

        public void AddQuad(int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, Vector3 normalHint)
        {
            AddQuad(sub, a, b, c, d, col, normalHint, new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0));
        }

        public void AddBox(Vector3 center, Vector3 size, Color col, int sub, Quaternion? rot = null, float uvScale = 1f)
        {
            Quaternion q = rot ?? Quaternion.identity;
            Vector3 h = size * 0.5f;
            Vector3[] p = new Vector3[8];
            int idx = 0;
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                        p[idx++] = center + q * new Vector3(sx * h.x, sy * h.y, sz * h.z);
            // index layout: bit0=x, bit1=y, bit2=z (0/1) -> idx = xb + 2*yb + 4*zb
            int V(int xb, int yb, int zb) { return xb + 2 * yb + 4 * zb; }
            float ux = size.x * uvScale, uy = size.y * uvScale, uz = size.z * uvScale;
            // +Z
            AddQuad(sub, p[V(0, 0, 1)], p[V(1, 0, 1)], p[V(1, 1, 1)], p[V(0, 1, 1)], col, q * Vector3.forward,
                new Vector2(0, 0), new Vector2(ux, 0), new Vector2(ux, uy), new Vector2(0, uy));
            // -Z
            AddQuad(sub, p[V(1, 0, 0)], p[V(0, 0, 0)], p[V(0, 1, 0)], p[V(1, 1, 0)], col, q * Vector3.back,
                new Vector2(0, 0), new Vector2(ux, 0), new Vector2(ux, uy), new Vector2(0, uy));
            // +X
            AddQuad(sub, p[V(1, 0, 1)], p[V(1, 0, 0)], p[V(1, 1, 0)], p[V(1, 1, 1)], col, q * Vector3.right,
                new Vector2(0, 0), new Vector2(uz, 0), new Vector2(uz, uy), new Vector2(0, uy));
            // -X
            AddQuad(sub, p[V(0, 0, 0)], p[V(0, 0, 1)], p[V(0, 1, 1)], p[V(0, 1, 0)], col, q * Vector3.left,
                new Vector2(0, 0), new Vector2(uz, 0), new Vector2(uz, uy), new Vector2(0, uy));
            // +Y
            AddQuad(sub, p[V(0, 1, 1)], p[V(1, 1, 1)], p[V(1, 1, 0)], p[V(0, 1, 0)], col, q * Vector3.up,
                new Vector2(0, 0), new Vector2(ux, 0), new Vector2(ux, uz), new Vector2(0, uz));
            // -Y
            AddQuad(sub, p[V(0, 0, 0)], p[V(1, 0, 0)], p[V(1, 0, 1)], p[V(0, 0, 1)], col, q * Vector3.down,
                new Vector2(0, 0), new Vector2(ux, 0), new Vector2(ux, uz), new Vector2(0, uz));
        }

        public void AddCylinder(Vector3 p0, Vector3 p1, float r0, float r1, int seg, Color col, int sub,
            bool cap0 = true, bool cap1 = true, float uvScale = 1f)
        {
            Vector3 axis = p1 - p0;
            float len = axis.magnitude;
            if (len < 1e-6f) return;
            Vector3 dir = axis / len;
            Vector3 u = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 v = Vector3.Cross(dir, u).normalized;
            for (int i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.PI * 2f / seg;
                float a1 = (i + 1) * Mathf.PI * 2f / seg;
                Vector3 n0 = (u * Mathf.Cos(a0) + v * Mathf.Sin(a0));
                Vector3 n1 = (u * Mathf.Cos(a1) + v * Mathf.Sin(a1));
                Vector3 a = p0 + n0 * r0, b = p0 + n1 * r0;
                Vector3 c = p1 + n1 * r1, d = p1 + n0 * r1;
                Vector3 hint = ((n0 + n1) * 0.5f).normalized;
                float u0 = i / (float)seg * uvScale, u1 = (i + 1) / (float)seg * uvScale;
                float v0 = 0f, v1 = len * uvScale;
                AddQuad(sub, a, b, c, d, col, hint,
                    new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u1, v1), new Vector2(u0, v1));
            }
            if (cap0 && r0 > 1e-5f)
            {
                for (int i = 0; i < seg; i++)
                {
                    float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                    Vector3 n0 = (u * Mathf.Cos(a0) + v * Mathf.Sin(a0));
                    Vector3 n1 = (u * Mathf.Cos(a1) + v * Mathf.Sin(a1));
                    AddTri(sub, p0, p0 + n0 * r0, p0 + n1 * r0, col, new Vector2(0.5f, 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a0) * 0.5f, 0.5f + Mathf.Sin(a0) * 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a1) * 0.5f, 0.5f + Mathf.Sin(a1) * 0.5f), -dir);
                }
            }
            if (cap1 && r1 > 1e-5f)
            {
                for (int i = 0; i < seg; i++)
                {
                    float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
                    Vector3 n0 = (u * Mathf.Cos(a0) + v * Mathf.Sin(a0));
                    Vector3 n1 = (u * Mathf.Cos(a1) + v * Mathf.Sin(a1));
                    AddTri(sub, p1, p1 + n0 * r1, p1 + n1 * r1, col, new Vector2(0.5f, 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a0) * 0.5f, 0.5f + Mathf.Sin(a0) * 0.5f),
                        new Vector2(0.5f + Mathf.Cos(a1) * 0.5f, 0.5f + Mathf.Sin(a1) * 0.5f), dir);
                }
            }
        }

        public void AddTube(Vector3[] pts, float radius, int seg, Color col, int sub, bool caps = true)
        {
            for (int i = 0; i < pts.Length - 1; i++)
                AddCylinder(pts[i], pts[i + 1], radius, radius, seg, col, sub, caps && i == 0, caps && i == pts.Length - 2);
        }

        public void AddSphere(Vector3 center, Vector3 radii, int lat, int lon, Color col, int sub, float noiseAmp = 0f, int seed = 0)
        {
            for (int y = 0; y < lat; y++)
            {
                float v0 = (float)y / lat * Mathf.PI;
                float v1 = (float)(y + 1) / lat * Mathf.PI;
                for (int x = 0; x < lon; x++)
                {
                    float u0 = (float)x / lon * Mathf.PI * 2f;
                    float u1 = (float)(x + 1) / lon * Mathf.PI * 2f;
                    Vector3 n00 = new Vector3(Mathf.Sin(v0) * Mathf.Cos(u0), Mathf.Cos(v0), Mathf.Sin(v0) * Mathf.Sin(u0));
                    Vector3 n01 = new Vector3(Mathf.Sin(v0) * Mathf.Cos(u1), Mathf.Cos(v0), Mathf.Sin(v0) * Mathf.Sin(u1));
                    Vector3 n10 = new Vector3(Mathf.Sin(v1) * Mathf.Cos(u0), Mathf.Cos(v1), Mathf.Sin(v1) * Mathf.Sin(u0));
                    Vector3 n11 = new Vector3(Mathf.Sin(v1) * Mathf.Cos(u1), Mathf.Cos(v1), Mathf.Sin(v1) * Mathf.Sin(u1));
                    float s00 = 1f, s01 = 1f, s10 = 1f, s11 = 1f;
                    if (noiseAmp > 0f)
                    {
                        Vector3 seedOff = new Vector3(seed * 0.37f, seed * 0.73f, seed * 0.19f);
                        s00 = 1f + noiseAmp * Noise3(n00 * 2.3f + seedOff);
                        s01 = 1f + noiseAmp * Noise3(n01 * 2.3f + seedOff);
                        s10 = 1f + noiseAmp * Noise3(n10 * 2.3f + seedOff);
                        s11 = 1f + noiseAmp * Noise3(n11 * 2.3f + seedOff);
                    }
                    Vector3 a = center + Vector3.Scale(n00 * s00, radii);
                    Vector3 b = center + Vector3.Scale(n01 * s01, radii);
                    Vector3 c = center + Vector3.Scale(n11 * s11, radii);
                    Vector3 d = center + Vector3.Scale(n10 * s10, radii);
                    Vector3 hint = n00 + n01 + n10 + n11;
                    Color cc = col;
                    if (y == 0)
                    {
                        Vector3 pole = center + Vector3.Scale(Vector3.up, radii);
                        AddTri(sub, pole, c, d, cc, new Vector2((u0 + u1) * 0.5f, 0f),
                            new Vector2(u1, v1 / Mathf.PI), new Vector2(u0, v1 / Mathf.PI), Vector3.up);
                    }
                    else if (y == lat - 1)
                    {
                        Vector3 pole = center - Vector3.Scale(Vector3.up, radii);
                        AddTri(sub, a, pole, b, cc, new Vector2(u0, v0 / Mathf.PI),
                            new Vector2((u0 + u1) * 0.5f, 1f), new Vector2(u1, v0 / Mathf.PI), Vector3.down);
                    }
                    else AddQuad(sub, a, b, c, d, cc, hint,
                        new Vector2(u0, v0 / Mathf.PI), new Vector2(u1, v0 / Mathf.PI), new Vector2(u1, v1 / Mathf.PI), new Vector2(u0, v1 / Mathf.PI));
                }
            }
        }

        public static float Noise3(Vector3 p)
        {
            float n = Mathf.Sin(p.x * 1.31f + p.y * 2.17f + 1.7f) * 0.5f
                    + Mathf.Sin(p.y * 1.73f + p.z * 1.91f + 0.3f) * 0.3f
                    + Mathf.Sin(p.z * 2.41f + p.x * 1.13f + 2.9f) * 0.2f;
            return Mathf.Clamp(n, -1f, 1f);
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh();
            m.name = name;
            if (verts.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            m.SetVertices(verts);
            m.SetNormals(normals);
            m.SetUVs(0, uvs);
            m.SetColors(colors);
            m.subMeshCount = tris.Count;
            for (int i = 0; i < tris.Count; i++) m.SetTriangles(tris[i], i);
            m.RecalculateBounds();
            return m;
        }
    }

    public static class PatrolTexLib
    {
        private static float Hash(float x, float y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393f + y * 668265263f + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xffffff) / 16777215f;
            }
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float a = Hash(xi, yi, seed), b = Hash(xi + 1, yi, seed);
            float c = Hash(xi, yi + 1, seed), d = Hash(xi + 1, yi + 1, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        public static float Fbm(float x, float y, int octaves, int seed)
        {
            float s = 0f, amp = 0.5f, freq = 1f;
            for (int i = 0; i < octaves; i++)
            {
                s += amp * ValueNoise(x * freq, y * freq, seed + i * 17);
                freq *= 2.03f; amp *= 0.5f;
            }
            return s;
        }

        public static void EnsureDir(string assetDir)
        {
            if (!AssetDatabase.IsValidFolder(assetDir))
            {
                string parent = Path.GetDirectoryName(assetDir).Replace("\\", "/");
                string leaf = Path.GetFileName(assetDir);
                EnsureDir(parent);
                AssetDatabase.CreateFolder(parent, leaf);
            }
        }

        public static Texture2D SaveTexture(Texture2D tex, string assetPath, bool normalMap = false, bool repeat = true, int maxSize = 512)
        {
            EnsureDir(Path.GetDirectoryName(assetPath).Replace("\\", "/"));
            byte[] png = tex.EncodeToPNG();
            File.WriteAllBytes(assetPath, png);
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp != null)
            {
                imp.textureType = normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
                imp.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                imp.filterMode = FilterMode.Bilinear;
                imp.mipmapEnabled = true;
                imp.anisoLevel = 4;
                imp.maxTextureSize = maxSize;
                imp.textureCompression = TextureImporterCompression.Compressed;
                imp.sRGBTexture = !normalMap;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        public static Texture2D MakeTexture(string path, int size, Func<float, float, Color> func, bool normal = false)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                    px[y * size + x] = func(u, v);
                }
            tex.SetPixels(px);
            tex.Apply();
            return SaveTexture(tex, path, normal, true, size);
        }

        public static Texture2D MakeNormalMap(string path, int size, Func<float, float, float> heightFunc, float strength = 2.5f)
        {
            float[,] h = new float[size, size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    h[y, x] = heightFunc((x + 0.5f) / size, (y + 0.5f) / size);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float hl = h[y, (x - 1 + size) % size], hr = h[y, (x + 1) % size];
                    float hd = h[(y - 1 + size) % size, x], hu = h[(y + 1) % size, x];
                    float dx = (hl - hr) * strength;
                    float dy = (hd - hu) * strength;
                    Vector3 n = new Vector3(dx, dy, 1f).normalized;
                    px[y * size + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return SaveTexture(tex, path, true, true, size);
        }
    }
}