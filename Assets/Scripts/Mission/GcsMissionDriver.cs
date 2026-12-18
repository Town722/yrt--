using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace PatrolV2
{
    [Serializable]
    public class GcsWaypointDto
    {
        public float e;
        public float n;
        public float x;
        public float z;
    }

    [Serializable]
    public class GcsMissionDto
    {
        public string schema;
        public string frame;
        public string coord;
        public float origin_e;
        public float origin_n;
        public float yaw_deg;
        public float scale = 1f;
        public float speed_mps = 0.55f;
        public float acceptance_m = 0.90f;
        public bool loop;
        public List<GcsWaypointDto> waypoints = new List<GcsWaypointDto>();
    }

    /// <summary>
    /// Ground-station waypoint mission source. This is intentionally a separate navigation mode:
    /// it consumes a planned polyline and simulator/localization pose, not the vision lane model.
    /// It must not be used to claim that the vision algorithm passed the same route.
    /// </summary>
    public class GcsMissionDriver
    {
        public bool Enabled = true;

        private GcsMissionDto mission;
        private string loadedPath = "";
        private DateTime loadedWriteTime = DateTime.MinValue;
        private float pollTimer;
        private int targetIndex;
        private bool arrived;
        private string status = "未收到航点任务";
        private float lastDistance = float.NaN;

        public bool HasMission { get { return mission != null && mission.waypoints != null && mission.waypoints.Count >= 2; } }
        public bool IsActive { get { return Enabled && HasMission && !arrived; } }
        public bool Arrived { get { return arrived; } }
        public int Count { get { return HasMission ? mission.waypoints.Count : 0; } }
        public int TargetIndex { get { return targetIndex; } }
        public float SpeedMps { get { return mission != null ? Mathf.Clamp(mission.speed_mps, 0.20f, 1.20f) : 0f; } }
        public string Status { get { return status; } }
        public string LoadedPath { get { return loadedPath; } }

        public void ResetProgress()
        {
            targetIndex = 0;
            arrived = false;
            lastDistance = float.NaN;
            if (HasMission) status = "航点任务就绪 0/" + mission.waypoints.Count;
        }

        public void Poll(float dt)
        {
            pollTimer -= dt;
            if (pollTimer > 0f) return;
            pollTimer = 0.5f;
            try
            {
                string path = FindMissionFile();
                if (string.IsNullOrEmpty(path))
                {
                    if (mission != null && !string.IsNullOrEmpty(loadedPath))
                    {
                        mission = null;
                        loadedPath = "";
                        status = "航点文件已移除";
                    }
                    return;
                }

                DateTime writeTime = File.GetLastWriteTimeUtc(path);
                if (mission != null && path == loadedPath && writeTime == loadedWriteTime) return;

                string text = File.ReadAllText(path);
                var dto = JsonUtility.FromJson<GcsMissionDto>(text);
                if (dto == null || dto.waypoints == null || dto.waypoints.Count < 2)
                {
                    status = "航点文件无效：至少需要 2 个点";
                    return;
                }
                if (dto.scale <= 0.01f) dto.scale = 1f;
                mission = dto;
                loadedPath = path;
                loadedWriteTime = writeTime;
                ResetProgress();
                status = "已加载地面站航点 " + dto.waypoints.Count + " 个";
                Debug.Log("[GcsMission] loaded " + path + " points=" + dto.waypoints.Count);
            }
            catch (Exception e)
            {
                status = "航点读取失败: " + e.Message;
            }
        }

        private static string FindMissionFile()
        {
            string[] candidates =
            {
                Path.Combine(Application.dataPath, "..", "patrol_mission.json"),
                Path.Combine(Application.persistentDataPath, "patrol_mission.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PatrolForestV25", "patrol_mission.json")
            };
            string found = null;
            DateTime newest = DateTime.MinValue;
            foreach (string raw in candidates)
            {
                string path = Path.GetFullPath(raw);
                if (!File.Exists(path)) continue;
                DateTime t = File.GetLastWriteTimeUtc(path);
                if (found == null || t > newest)
                {
                    found = path;
                    newest = t;
                }
            }
            return found;
        }

        public Vector3 WorldPoint(int index)
        {
            var w = mission.waypoints[Mathf.Clamp(index, 0, mission.waypoints.Count - 1)];
            if (!string.IsNullOrEmpty(mission.frame) && mission.frame.Equals("UNITY_XZ", StringComparison.OrdinalIgnoreCase))
                return new Vector3(w.x, 0f, w.z);

            // Default map-station ENU identity used by the generated Patrol V2.5 map: e -> Unity X, n -> Unity Z.
            float de = (w.e - mission.origin_e) * mission.scale;
            float dn = (w.n - mission.origin_n) * mission.scale;
            float yaw = mission.yaw_deg * Mathf.Deg2Rad;
            float x = de * Mathf.Cos(yaw) + dn * Mathf.Sin(yaw);
            float z = -de * Mathf.Sin(yaw) + dn * Mathf.Cos(yaw);
            return new Vector3(x, 0f, z);
        }

        public PlannerResult Build(Vector3 vehiclePosition, Vector3 forward, float currentSpeed)
        {
            if (!HasMission) return null;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 left = new Vector3(-forward.z, 0f, forward.x);

            int n = mission.waypoints.Count;
            float acceptance = Mathf.Max(0.45f, mission.acceptance_m);

            // Advance through dense polyline points. A short look-ahead skip prevents a slow car from
            // orbiting a waypoint that lies just inside the acceptance radius.
            int guard = 0;
            while (targetIndex < n && guard++ < n)
            {
                Vector3 p = WorldPoint(targetIndex);
                float d = HorizontalDistance(vehiclePosition, p);
                lastDistance = d;
                bool final = targetIndex == n - 1;
                if (d <= acceptance || (!final && d < acceptance * 1.6f && Vector3.Dot(p - vehiclePosition, forward) < -0.35f))
                {
                    targetIndex++;
                    continue;
                }
                break;
            }

            if (targetIndex >= n)
            {
                if (mission.loop)
                {
                    targetIndex = 0;
                }
                else
                {
                    arrived = true;
                    status = "航点任务完成";
                    return new PlannerResult
                    {
                        valid = true,
                        stop = true,
                        targetSpeed = 0f,
                        stopReason = "地面站航点到达",
                        branchNote = status,
                        path = new List<Vector2> { Vector2.zero, new Vector2(0.5f, 0f) }
                    };
                }
            }

            var path = new List<Vector2> { Vector2.zero };
            Vector2 lastEgo = Vector2.zero;
            int added = 0;
            for (int i = targetIndex; i < n && added < 18; i++)
            {
                Vector3 delta = WorldPoint(i) - vehiclePosition;
                delta.y = 0f;
                var ego = new Vector2(Vector3.Dot(delta, forward), Vector3.Dot(delta, left));
                if (i == targetIndex || Vector2.Distance(lastEgo, ego) >= 0.20f)
                {
                    path.Add(ego);
                    lastEgo = ego;
                    added++;
                }
            }
            if (path.Count < 2)
            {
                Vector3 delta = WorldPoint(targetIndex) - vehiclePosition;
                path.Add(new Vector2(Vector3.Dot(delta, forward), Vector3.Dot(delta, left)));
            }

            float targetAngle = Mathf.Atan2(Mathf.Abs(path[path.Count - 1].y), Mathf.Max(0.1f, path[path.Count - 1].x));
            float speed = SpeedMps;
            if (targetAngle > 0.70f) speed = Mathf.Min(speed, 0.34f);
            else if (targetAngle > 0.38f) speed = Mathf.Min(speed, 0.48f);

            status = string.Format(CultureInfo.InvariantCulture,
                "地面站航点 {0}/{1} · 剩余 {2:F1}m", targetIndex + 1, n, float.IsNaN(lastDistance) ? 0f : lastDistance);

            return new PlannerResult
            {
                valid = true,
                stop = false,
                targetSpeed = speed,
                confidence = 1f,
                branchTarget = 0,
                junctionInRange = false,
                targetBranchAvailable = true,
                branchNote = status,
                path = path,
                pathLength = Mathf.Max(0f, lastDistance)
            };
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
