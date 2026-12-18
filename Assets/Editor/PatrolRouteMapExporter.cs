using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace PatrolV2.EditorTools
{
    /// <summary>
    /// Exports the generated Unity route graph as the local ENU JSON consumed by
    /// map-review-a84c6c0/patrol-map-sim. Coordinates are identity mapped e=X, n=Z.
    /// This is a planning/debug bridge; the vision planner does not read this graph.
    /// </summary>
    public static class PatrolRouteMapExporter
    {
        public static void Export(SceneRoute route)
        {
            if (route == null || route.points == null || route.points.Length < 2)
            {
                Debug.LogWarning("[RouteMapExport] skipped: route is empty");
                return;
            }

            var cuts = new List<float> { 0f, route.totalLength };
            if (route.branches != null)
            {
                foreach (var b in route.branches)
                {
                    cuts.Add(b.startS);
                    if (b.role == "return_merge") cuts.Add(b.mergeS);
                }
            }
            cuts.Sort();
            var uniqueCuts = new List<float>();
            foreach (float s in cuts)
            {
                float clamped = Mathf.Clamp(s, 0f, route.totalLength);
                if (uniqueCuts.Count == 0 || Mathf.Abs(clamped - uniqueCuts[uniqueCuts.Count - 1]) > 0.08f)
                    uniqueCuts.Add(clamped);
            }
            if (Mathf.Abs(uniqueCuts[uniqueCuts.Count - 1] - route.totalLength) > 0.08f)
                uniqueCuts[uniqueCuts.Count - 1] = route.totalLength;

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"schema_version\":\"1.0\",\n");
            sb.Append("  \"source\":\"patrol-v25-generated\",\n");
            sb.Append("  \"map_id\":\"patrol-v25-asphalt\",\n");
            sb.Append("  \"crs\":\"LOCAL_ENU_M\",\n");
            sb.Append("  \"start\":\"C0\",\n");
            sb.Append("  \"nodes\":[\n");
            for (int i = 0; i < uniqueCuts.Count; i++)
            {
                Vector3 p = route.SamplePosition(uniqueCuts[i]);
                if (i > 0) sb.Append(",\n");
                AppendNode(sb, "C" + i, p);
            }

            var outerNodes = new HashSet<string>();
            if (route.branches != null)
            {
                foreach (var b in route.branches)
                {
                    if (b.role == "return_merge" || b.points == null || b.points.Length == 0) continue;
                    string id = OuterNodeId(b.name);
                    if (!outerNodes.Add(id)) continue;
                    Vector3 p = b.points[b.points.Length - 1];
                    sb.Append(",\n");
                    AppendNode(sb, id, p);
                }
            }
            sb.Append("\n  ],\n");

            sb.Append("  \"edges\":[\n");
            bool firstEdge = true;
            for (int i = 0; i < uniqueCuts.Count - 1; i++)
            {
                var geom = new List<Vector3> { route.SamplePosition(uniqueCuts[i]) };
                float step = 0.5f;
                for (float s = uniqueCuts[i] + step; s < uniqueCuts[i + 1] - 0.05f; s += step)
                    geom.Add(route.SamplePosition(s));
                geom.Add(route.SamplePosition(uniqueCuts[i + 1]));
                AppendEdge(sb, ref firstEdge, "M" + i, "C" + i, "C" + (i + 1), geom, false);
            }

            if (route.branches != null)
            {
                foreach (var b in route.branches)
                {
                    if (b.points == null || b.points.Length < 2) continue;
                    if (b.role == "return_merge")
                    {
                        string outboundName = b.name;
                        const string suffix = "_RETURN";
                        if (outboundName.EndsWith(suffix, System.StringComparison.OrdinalIgnoreCase))
                            outboundName = outboundName.Substring(0, outboundName.Length - suffix.Length);
                        AppendEdge(sb, ref firstEdge, b.name, OuterNodeId(outboundName), NodeAtS(uniqueCuts, b.mergeS),
                            new List<Vector3>(b.points), false);
                    }
                    else
                    {
                        AppendEdge(sb, ref firstEdge, b.name, NodeAtS(uniqueCuts, b.startS), OuterNodeId(b.name),
                            new List<Vector3>(b.points), false);
                    }
                }
            }
            sb.Append("\n  ]\n}\n");

            string json = sb.ToString();
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            File.WriteAllText(Path.Combine(projectRoot, "patrol_route_map_v25.json"), json, new UTF8Encoding(false));

            string mapWeb = Path.GetFullPath(Path.Combine(projectRoot,
                "..", "map-review-a84c6c0", "deploy", "patrol-map-sim", "web", "v25_forest.json"));
            string mapDir = Path.GetDirectoryName(mapWeb);
            if (Directory.Exists(mapDir))
            {
                File.WriteAllText(mapWeb, json, new UTF8Encoding(false));
                Debug.Log("[RouteMapExport] " + mapWeb);
            }
            else
            {
                Debug.LogWarning("[RouteMapExport] map station web directory not found: " + mapDir);
            }
            Debug.Log("[RouteMapExport] nodes=" + uniqueCuts.Count + " branches=" + (route.branches == null ? 0 : route.branches.Length));
        }

        private static void AppendNode(StringBuilder sb, string id, Vector3 p)
        {
            sb.Append("{\"id\":\"").Append(Escape(id)).Append("\",\"e\":")
              .Append(p.x.ToString("F3", CultureInfo.InvariantCulture))
              .Append(",\"n\":")
              .Append(p.z.ToString("F3", CultureInfo.InvariantCulture))
              .Append('}');
        }

        private static string NodeAtS(List<float> cuts, float s)
        {
            int best = 0;
            float bestD = Mathf.Abs(cuts[0] - s);
            for (int i = 1; i < cuts.Count; i++)
            {
                float d = Mathf.Abs(cuts[i] - s);
                if (d < bestD) { bestD = d; best = i; }
            }
            return "C" + best;
        }

        private static string OuterNodeId(string branchName)
        {
            return "B_" + branchName + "_END";
        }

        private static void AppendEdge(StringBuilder sb, ref bool first, string id, string u, string v,
            List<Vector3> points, bool turnaroundRequired)
        {
            if (!first) sb.Append(",\n");
            first = false;
            sb.Append("    {\"id\":\"").Append(Escape(id)).Append("\",\"u\":\"").Append(Escape(u))
              .Append("\",\"v\":\"").Append(Escape(v)).Append("\",\"confirmed\":true");
            if (turnaroundRequired) sb.Append(",\"turnaround_required\":true");
            sb.Append(",\"geometry\":[");
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0) sb.Append(",");
                Vector3 p = points[i];
                sb.AppendFormat(CultureInfo.InvariantCulture, "[{0:F3},{1:F3}]", p.x, p.z);
            }
            sb.Append("]}");
        }

        private static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
