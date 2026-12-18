using System.Collections.Generic;
using UnityEngine;

namespace PatrolV2
{
    [DefaultExecutionOrder(50)]
    public class PatrolHud : MonoBehaviour
    {
        public PatrolGame game;

        private Font font;
        private Texture2D roundedTex;
        private GUIStyle panelStyle;
        private GUIStyle buttonStyle;
        private GUIStyle buttonActiveStyle;
        private readonly Dictionary<string, GUIStyle> styleCache = new Dictionary<string, GUIStyle>();
        private float s = 1f;
        private int lastOverlaySeq = -1;
        private int lastOverlayBranch = -1;
        private int lastOverlayJuncHash = 0;
        private OverlayModel cachedOverlay;
        private List<Vector2> cachedPredicted;

        private static readonly Color ColPanel = new Color(0.055f, 0.068f, 0.075f, 0.88f);
        private static readonly Color ColPanelLight = new Color(0.09f, 0.11f, 0.12f, 0.90f);
        private static readonly Color ColText = new Color(0.93f, 0.95f, 0.94f, 1f);
        private static readonly Color ColDim = new Color(0.62f, 0.68f, 0.66f, 1f);
        private static readonly Color ColCyan = new Color(0.20f, 0.88f, 0.95f, 1f);
        private static readonly Color ColOrange = new Color(1.0f, 0.61f, 0.20f, 1f);
        private static readonly Color ColRed = new Color(1.0f, 0.32f, 0.30f, 1f);
        private static readonly Color ColGreen = new Color(0.40f, 0.90f, 0.48f, 1f);
        private static readonly Color ColYellow = new Color(1.0f, 0.86f, 0.26f, 1f);

        private void Awake()
        {
            if (game == null) game = FindObjectOfType<PatrolGame>();
            LoadFont();
            MakeTextures();
        }

        private void LoadFont()
        {
            font = Resources.Load<Font>("Fonts/NotoSansSC-Regular");
            if (font == null)
            {
                try { font = Font.CreateDynamicFontFromOSFont(new[] { "Noto Sans SC", "Microsoft YaHei", "SimHei", "Arial" }, 20); } catch { }
            }
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        private void MakeTextures()
        {
            int size = 48, r = 12;
            roundedTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = 0f, dy = 0f;
                    int cx = x < r ? r : (x >= size - r ? size - r - 1 : x);
                    int cy = y < r ? r : (y >= size - r ? size - r - 1 : y);
                    dx = x - cx; dy = y - cy;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(r - d + 0.5f);
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            roundedTex.SetPixels(px);
            roundedTex.Apply();
            roundedTex.wrapMode = TextureWrapMode.Clamp;
            roundedTex.filterMode = FilterMode.Bilinear;
            panelStyle = new GUIStyle { border = new RectOffset(14, 14, 14, 14), normal = { background = roundedTex } };
            buttonStyle = new GUIStyle { border = new RectOffset(12, 12, 12, 12), alignment = TextAnchor.MiddleCenter, normal = { background = roundedTex, textColor = ColText }, hover = { background = roundedTex, textColor = Color.white }, active = { background = roundedTex, textColor = ColText } };
            buttonActiveStyle = new GUIStyle(buttonStyle);
            buttonActiveStyle.normal.textColor = ColCyan;
            buttonActiveStyle.hover.textColor = ColCyan;
        }

        private GUIStyle Style(int size, Color col, bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            string key = size + "|" + ColorKey(col) + "|" + (bold ? 1 : 0) + "|" + (int)align;
            GUIStyle st;
            if (!styleCache.TryGetValue(key, out st))
            {
                st = new GUIStyle { font = font, fontSize = Mathf.Max(9, Mathf.RoundToInt(size * s)), alignment = align, wordWrap = false, richText = false };
                st.normal.textColor = col;
                if (bold) st.fontStyle = FontStyle.Bold;
                styleCache[key] = st;
            }
            else
            {
                st.fontSize = Mathf.Max(9, Mathf.RoundToInt(size * s));
            }
            return st;
        }

        private static string ColorKey(Color c) { return ((int)(c.r * 255)).ToString("X2") + ((int)(c.g * 255)).ToString("X2") + ((int)(c.b * 255)).ToString("X2") + ((int)(c.a * 255)).ToString("X2"); }

        private void Panel(Rect r, Color col)
        {
            Color old = GUI.backgroundColor;
            GUI.backgroundColor = col;
            GUI.Box(r, GUIContent.none, panelStyle);
            GUI.backgroundColor = old;
        }

        private void Label(Rect r, string text, int size, Color col, bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            GUI.Label(r, text, Style(size, col, bold, align));
        }

        private bool Button(Rect r, string text, bool active = false, int fontSize = 17)
        {
            GUIStyle st = active ? buttonActiveStyle : buttonStyle;
            Color oldBg = GUI.backgroundColor;
            Color oldContent = GUI.contentColor;
            GUI.backgroundColor = active ? new Color(0.15f, 0.42f, 0.47f, 0.95f) : new Color(0.17f, 0.21f, 0.22f, 0.92f);
            GUI.contentColor = active ? ColCyan : ColText;
            st.font = font;
            st.fontSize = Mathf.Max(10, Mathf.RoundToInt(fontSize * s));
            bool click = GUI.Button(r, text, st);
            GUI.backgroundColor = oldBg;
            GUI.contentColor = oldContent;
            return click;
        }

        private void OnGUI()
        {
            if (game == null || !game.initialized || !game.hudVisible) return;
            s = Screen.height / 1080f;
            if (font == null) LoadFont();
            if (roundedTex == null) MakeTextures();
            if (Event.current.type == EventType.Layout) return;

            var veh = game.vehicle;
            var vis = game.vision;
            var plan = game.currentPlan;
            var latest = vis != null ? vis.latest : null;

            float margin = 22f * s;
            float leftW = Mathf.Round(Screen.width * 0.38f);
            float imgH = leftW * 0.75f;
            Rect imgRect = new Rect(margin, margin, leftW, imgH);
            if (game.leftWindowZoom)
            {
                float maxH = Screen.height - 150f * s;
                float maxW = Screen.width - 80f * s;
                float w = Mathf.Min(maxW, maxH * 4f / 3f);
                float h = w * 0.75f;
                imgRect = new Rect((Screen.width - w) * 0.5f, 40f * s, w, h);
            }

            // ---- Left first-person window frame ----
            Rect frameRect = new Rect(imgRect.x - 3f * s, imgRect.y - 3f * s, imgRect.width + 6f * s, imgRect.height + 6f * s);
            Panel(frameRect, new Color(0.02f, 0.025f, 0.028f, 0.95f));
            DrawLeftWindow(imgRect, vis, latest, plan, veh);

            if (!game.leftWindowZoom)
            {
                DrawLegend(new Rect(margin, imgRect.yMax + 8f * s, leftW, 68f * s), latest, plan);
                DrawTelemetry(new Rect(margin, imgRect.yMax + 82f * s, leftW, 228f * s), veh, vis, latest, plan);
            }
            else
            {
                DrawLegend(new Rect(imgRect.x, imgRect.yMax + 8f * s, imgRect.width, 50f * s), latest, plan);
            }

            // ---- Right top title/status ----
            float rightX = imgRect.xMax + 18f * s;
            float rightW = Screen.width - rightX - margin;
            if (rightW < 320f * s) rightW = 320f * s;
            if (!game.leftWindowZoom)
            {
                Rect titleRect = new Rect(rightX, margin, rightW, 150f * s);
                Panel(titleRect, ColPanel);
                Label(new Rect(titleRect.x + 18f * s, titleRect.y + 10f * s, rightW - 30f * s, 42f * s), "山林巡查车 V2", 34, ColText, true);
                Label(new Rect(titleRect.x + 18f * s, titleRect.y + 53f * s, rightW - 30f * s, 24f * s), "纯视觉局部规划 · Pure Pursuit · 物理四轮阿克曼", 18, ColDim);
                string modeStr = game.autoMode ? "自动循迹" : "手动驾驶";
                DrawBadge(new Rect(titleRect.x + 18f * s, titleRect.y + 84f * s, 104f * s, 28f * s), modeStr, game.autoMode ? ColCyan : ColOrange);
                bool gcsActive = game.GcsMission != null && game.GcsMission.Enabled && game.GcsMission.HasMission;
                DrawBadge(new Rect(titleRect.x + 130f * s, titleRect.y + 84f * s, 178f * s, 28f * s),
                    gcsActive ? "地面站航点跟踪" : "无地图 · 仅局部循迹", gcsActive ? ColGreen : ColText);
                string br = game.branchTarget == 0 ? "直行" : (game.branchTarget == 1 ? "左分支" : "右分支");
                DrawBadge(new Rect(titleRect.x + 316f * s, titleRect.y + 84f * s, 112f * s, 28f * s), "目标:" + br, plan.targetBranchAvailable ? ColGreen : (plan.branchTarget == 0 ? ColText : ColYellow));
                string status = latest == null ? "感知未就绪" : latest.StatusText;
                Color sc = latest != null && latest.status == 1 ? ColGreen : ColRed;
                DrawBadge(new Rect(titleRect.x + 436f * s, titleRect.y + 84f * s, Mathf.Max(96f * s, rightW - 460f * s), 28f * s), "视觉:" + status, sc);
                string prof = veh.profile != null ? veh.profile.id + " · " + VehicleProfiles.Badge : "";
                Label(new Rect(titleRect.x + 18f * s, titleRect.y + 116f * s, rightW - 30f * s, 24f * s), prof, 16, ColOrange);
                if (game.weather != null)
                {
                    Label(new Rect(titleRect.x + rightW - 190f * s, titleRect.y + 116f * s, 176f * s, 24f * s), "天气：" + game.weather.CurrentName, 16, ColDim, false, TextAnchor.MiddleRight);
                }

                // Stop / branch warning banner under title.
                if (plan != null && plan.stop)
                {
                    Rect warn = new Rect(rightX, titleRect.yMax + 10f * s, Mathf.Min(rightW, 720f * s), 46f * s);
                    Panel(warn, new Color(0.38f, 0.08f, 0.07f, 0.88f));
                    Label(new Rect(warn.x + 14f * s, warn.y + 2f * s, warn.width - 28f * s, 42f * s), "停车制动：" + plan.stopReason, 21, new Color(1f, 0.86f, 0.80f), true);
                }
                else if (!string.IsNullOrEmpty(plan.branchNote) && !plan.targetBranchAvailable)
                {
                    Rect warn = new Rect(rightX, titleRect.yMax + 10f * s, Mathf.Min(rightW, 560f * s), 42f * s);
                    Panel(warn, new Color(0.36f, 0.25f, 0.06f, 0.86f));
                    Label(new Rect(warn.x + 14f * s, warn.y + 2f * s, warn.width - 28f * s, 38f * s), "路口提示：" + plan.branchNote, 19, ColYellow, true);
                }
                if (!string.IsNullOrEmpty(game.demoCaption))
                {
                    Rect cap = new Rect(rightX, titleRect.yMax + 62f * s, Mathf.Min(rightW, 900f * s), 40f * s);
                    Panel(cap, new Color(0.07f, 0.19f, 0.22f, 0.90f));
                    Label(new Rect(cap.x + 14f * s, cap.y, cap.width - 28f * s, cap.height), game.demoCaption, 20, new Color(0.78f, 0.96f, 0.98f), true);
                }
            }

            // Paused badge
            if (game.paused)
            {
                Rect pr = new Rect((Screen.width - 260f * s) * 0.5f, 18f * s, 260f * s, 44f * s);
                Panel(pr, new Color(0.30f, 0.22f, 0.04f, 0.92f));
                Label(new Rect(pr.x, pr.y, pr.width, pr.height), "已暂停 · 按 N 单步", 21, ColYellow, true, TextAnchor.MiddleCenter);
            }

            // ---- Bottom toolbar ----
            if (!game.leftWindowZoom)
            {
                float barH = 66f * s;
                Rect bar = new Rect(rightX, Screen.height - margin - barH, rightW, barH);
                Panel(bar, ColPanel);
                DrawToolbar(bar, veh, game);
                Label(new Rect(rightX, Screen.height - margin - barH - 26f * s, rightW, 22f * s),
                    "WASD/方向键 手动 · 空格 刹车 · R 复位 · P 暂停 · N 单步 · Y 慢放 · G 地面站航点 · Tab 放大左窗 · F 原图/叠加 · V 视角 · 1/2/3 分支 · T 天气 · E 冻结单帧 · F1/F2/F3 底盘配置",
                    14, new Color(0.86f, 0.90f, 0.88f, 0.92f), false, TextAnchor.MiddleRight);
                // View name
                Rect vr = new Rect(rightX + rightW - 250f * s, Screen.height - margin - barH - 56f * s, 250f * s, 26f * s);
                Label(vr, "视角：" + game.viewNames[Mathf.Clamp(game.viewMode, 0, game.viewNames.Length - 1)], 16, ColCyan, false, TextAnchor.MiddleRight);
            }

            // Freeze toast
            if (Time.unscaledTime < game.freezeToastUntil)
            {
                string msg = "单帧已冻结导出：" + game.lastFreezeDir;
                Rect tr = new Rect((Screen.width - Mathf.Min(900f * s, Screen.width - 60f * s)) * 0.5f, Screen.height - 112f * s, Mathf.Min(900f * s, Screen.width - 60f * s), 36f * s);
                Panel(tr, new Color(0.08f, 0.28f, 0.30f, 0.92f));
                Label(new Rect(tr.x + 12f * s, tr.y, tr.width - 24f * s, tr.height), msg, 16, ColText, false, TextAnchor.MiddleCenter);
            }
        }

        private void DrawBadge(Rect r, string text, Color col)
        {
            Panel(r, new Color(0.14f, 0.18f, 0.19f, 0.95f));
            Label(r, text, 15, col, true, TextAnchor.MiddleCenter);
        }

        private void DrawLeftWindow(Rect rect, VisionPerception vis, PerceptionFrame latest, PlannerResult plan, VehiclePhysicsController veh)
        {
            if (vis == null) return;
            float w = rect.width, h = rect.height;
            bool rawOnly = game.showRawInLeft;
            GUI.BeginGroup(rect);
            if (rawOnly && vis.rawUprightTex != null)
            {
                GUI.DrawTexture(new Rect(0, 0, w, h), vis.rawUprightTex, ScaleMode.StretchToFill, false);
            }
            else if (vis.displayRT != null)
            {
                GUI.DrawTexture(new Rect(0, 0, w, h), vis.displayRT, ScaleMode.StretchToFill, false);
            }
            else
            {
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            if (!rawOnly && plan != null && latest != null)
            {
                OverlayModel model = GetOverlay(vis, latest, plan, veh);
                DrawOverlayGui(model, w, h);
            }
            if (vis.occludedForTest)
            {
                GUI.color = new Color(0, 0, 0, 0.82f);
                GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
                GUI.color = Color.white;
                Label(new Rect(0, h * 0.42f, w, 40f * s), "相机遮挡测试（算法输入全黑）", 22, ColRed, true, TextAnchor.MiddleCenter);
            }
            if (!vis.initOk)
            {
                Label(new Rect(10f * s, 10f * s, w - 20f * s, 30f * s), "感知未初始化：" + vis.initMessage, 15, ColRed);
            }
            // Small corner tag.
            string tag = rawOnly ? "算法输入原图 320×240 · 同视场 4:3" : "第一人称视觉窗 · BEV 投影叠加";
            Rect tagR = new Rect(10f * s, h - 28f * s, 360f * s, 22f * s);
            Color old = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0f, 0f, 0f, 0.46f);
            GUI.Box(tagR, GUIContent.none, panelStyle);
            GUI.backgroundColor = old;
            Label(new Rect(tagR.x + 8f * s, tagR.y, tagR.width, tagR.height), tag, 13, ColText);
            GUI.EndGroup();
        }

        private OverlayModel GetOverlay(VisionPerception vis, PerceptionFrame latest, PlannerResult plan, VehiclePhysicsController veh)
        {
            int jhash = 0;
            if (plan.activeJunction != null) jhash = plan.activeJunction.type.GetHashCode() ^ Mathf.RoundToInt(plan.activeJunction.xStart * 100f);
            int predictedKey = latest.seq * 7 + Mathf.RoundToInt(veh.steerActualRad * 1000f) * 13;
            if (cachedOverlay == null || lastOverlaySeq != latest.seq || lastOverlayBranch != game.branchTarget || lastOverlayJuncHash != jhash || cachedPredicted == null || cachedPredicted.Count == 0 || predictedDirtyKey != predictedKey)
            {
                cachedPredicted = PatrolOverlayBuilder.BuildPredictedPath(veh);
                cachedOverlay = PatrolOverlayBuilder.Build(latest, plan, veh, vis, game.pursuitLookaheadPoint, cachedPredicted, true);
                lastOverlaySeq = latest.seq;
                lastOverlayBranch = game.branchTarget;
                lastOverlayJuncHash = jhash;
                predictedDirtyKey = predictedKey;
            }
            return cachedOverlay;
        }

        private int predictedDirtyKey = -1;

        private void DrawOverlayGui(OverlayModel model, float w, float h)
        {
            // Swept band approximated with translucent thick centerline strokes (projected width scales with depth).
            if (game.currentPlan != null && game.currentPlan.valid && !game.currentPlan.stop && game.currentPlan.path != null && game.vehicle != null && game.vehicle.profile != null)
            {
                var path = game.currentPlan.path;
                float vehW = game.vehicle.profile.track + game.vehicle.profile.tireWidth + 0.06f;
                for (int i = 0; i < path.Count - 1; i++)
                {
                    Vector2 a = visToPanel(game.vision, path[i], w, h);
                    Vector2 b = visToPanel(game.vision, path[i + 1], w, h);
                    float xm = Mathf.Max(0.8f, 0.5f * (path[i].x + path[i + 1].x));
                    float thick = Mathf.Clamp(vehW * 210f / xm * (w / 320f) * 0.72f, 8f * s, 230f * s);
                    DrawLineSi(a, b, thick, new Color(0.16f, 0.86f, 0.93f, 0.16f), false, 0.02f);
                }
            }
            foreach (var line in model.lines)
            {
                Vector2 a = new Vector2(line.a.x * w, line.a.y * h);
                Vector2 b = new Vector2(line.b.x * w, line.b.y * h);
                Color c = line.color;
                DrawLineSi(a, b, Mathf.Max(1.5f, line.widthPx320 * w / 320f * 0.70f), c, line.dashed, line.dash);
            }
            foreach (var arrow in model.arrows)
            {
                Vector2 a = new Vector2(arrow.a.x * w, arrow.a.y * h);
                Vector2 b = new Vector2(arrow.b.x * w, arrow.b.y * h);
                DrawLineSi(a, b, Mathf.Max(2f, arrow.widthPx320 * w / 320f * 0.72f), arrow.color, false, 0.02f);
                Vector2 dir = (b - a);
                if (dir.sqrMagnitude > 1f)
                {
                    dir.Normalize();
                    Vector2 n = new Vector2(-dir.y, dir.x);
                    float head = 11f * w / 720f;
                    DrawLineSi(b, b - dir * head * 1.4f + n * head * 0.75f, Mathf.Max(2f, w / 360f), arrow.color, false, 0.02f);
                    DrawLineSi(b, b - dir * head * 1.4f - n * head * 0.75f, Mathf.Max(2f, w / 360f), arrow.color, false, 0.02f);
                }
            }
            foreach (var circle in model.circles)
            {
                Vector2 p = new Vector2(circle.c.x * w, circle.c.y * h);
                float rad = circle.radiusNorm * w;
                Color c = circle.color;
                if (circle.filled)
                {
                    DrawFilledCircleSi(p, rad, c);
                }
                else
                {
                    int seg = 20;
                    Vector2 prev = p + new Vector2(rad, 0f);
                    for (int i = 1; i <= seg; i++)
                    {
                        float ang = i * Mathf.PI * 2f / seg;
                        Vector2 cur = p + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rad;
                        DrawLineSi(prev, cur, Mathf.Max(2f, w / 360f), c, false, 0.02f);
                        prev = cur;
                    }
                    if (circle.cross)
                    {
                        float d = rad * 0.68f;
                        DrawLineSi(p + new Vector2(-d, -d), p + new Vector2(d, d), Mathf.Max(2.5f, w / 300f), c, false, 0.02f);
                        DrawLineSi(p + new Vector2(-d, d), p + new Vector2(d, -d), Mathf.Max(2.5f, w / 300f), c, false, 0.02f);
                    }
                }
            }
        }

        private static Vector2 visToPanel(VisionPerception vis, Vector2 p, float w, float h)
        {
            Vector2 px = vis.ProjectGroundToInput(p.x, p.y);
            if (px.x < -1000f) return new Vector2(-9999f, -9999f);
            return new Vector2(px.x / 320f * w, px.y / 240f * h);
        }

        private void DrawLineSi(Vector2 a, Vector2 b, float thickness, Color color, bool dashed, float dashNorm)
        {
            if (float.IsNaN(a.x) || float.IsNaN(b.x) || a.x < -6000f || b.x < -6000f) return;
            float len = Vector2.Distance(a, b);
            if (len < 0.3f) return;
            if (!dashed)
            {
                DrawSolidLineSi(a, b, thickness, color);
                return;
            }
            float dashLen = Mathf.Max(4f * s, dashNorm * 320f * s);
            float gap = dashLen * 0.7f;
            Vector2 dir = (b - a) / len;
            float pos = 0f;
            while (pos < len)
            {
                float e = Mathf.Min(len, pos + dashLen);
                DrawSolidLineSi(a + dir * pos, a + dir * e, thickness, color);
                pos = e + gap;
            }
        }

        private void DrawSolidLineSi(Vector2 a, Vector2 b, float thickness, Color color)
        {
            float len = Vector2.Distance(a, b);
            if (len < 0.3f) return;
            Matrix4x4 old = GUI.matrix;
            Color oldC = GUI.color;
            float angle = Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.color = color;
            GUI.DrawTexture(new Rect(a.x, a.y - thickness * 0.5f, len, thickness), Texture2D.whiteTexture);
            GUI.matrix = old;
            GUI.color = oldC;
        }

        private void DrawFilledCircleSi(Vector2 p, float radius, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(p.x - radius, p.y - radius, radius * 2f, radius * 2f), roundedTex);
            GUI.color = old;
        }

        private void DrawLegend(Rect r, PerceptionFrame latest, PlannerResult plan)
        {
            Panel(r, ColPanelLight);
            float x0 = r.x + 12f * s, y0 = r.y + 8f * s;
            string[] labels = { "规划轨迹", "扫掠区边界", "视觉中心", "左右边界", "实际转角预测", "预瞄点", "路口候选", "停止点" };
            Color[] cols = { ColCyan, new Color(0.25f, 0.72f, 0.78f, 1f), Color.white, ColGreen, ColOrange, ColYellow, new Color(0.74f, 0.50f, 1f), ColRed };
            float cellW = (r.width - 20f * s) / 4f;
            for (int i = 0; i < labels.Length; i++)
            {
                int row = i / 4, col = i % 4;
                float x = x0 + col * cellW;
                float y = y0 + row * 26f * s;
                DrawSolidLineSi(new Vector2(x, y + 10f * s), new Vector2(x + 22f * s, y + 10f * s), 3f * s, cols[i]);
                Label(new Rect(x + 28f * s, y, cellW - 32f * s, 22f * s), labels[i], 14, ColText);
            }
        }

        private void DrawTelemetry(Rect r, VehiclePhysicsController veh, VisionPerception vis, PerceptionFrame latest, PlannerResult plan)
        {
            Panel(r, ColPanel);
            float pad = 14f * s;
            float x = r.x + pad, y = r.y + 9f * s;
            float rowH = 26f * s;
            float colW = (r.width - pad * 2f) * 0.5f;

            Label(new Rect(x, y, colW, rowH), string.Format("车速 {0:F2} m/s   目标 {1:F2} m/s", Mathf.Abs(veh.actualSpeed), plan.targetSpeed), 18, ColText, true);
            string mode = game.autoMode ? "自动" : "手动";
            Label(new Rect(x + colW, y, colW, rowH), "模式：" + mode + "   慢放 " + game.CurrentTimeScale.ToString("0.##") + "x", 17, ColDim, false, TextAnchor.MiddleRight);
            y += rowH;
            Label(new Rect(x, y, colW * 1.4f, rowH), string.Format("转向 指令 {0:F1}°  实际 {1:F1}°", veh.commandSteerRad * Mathf.Rad2Deg, veh.steerActualRad * Mathf.Rad2Deg), 17, ColText);
            Label(new Rect(x + colW * 1.35f, y, colW * 0.65f, rowH), string.Format("前轮 L {0:F1}° R {1:F1}°", veh.steerLeftRad * Mathf.Rad2Deg, veh.steerRightRad * Mathf.Rad2Deg), 16, ColDim, false, TextAnchor.MiddleRight);
            y += rowH;
            string encL = string.Format("RL {0:F1} rpm  净{1:F2}圈  计数{2}", veh.rearRpmLeft, veh.encoderRL.RevolutionsExact, veh.encoderRL.totalCount);
            string encR = string.Format("RR {0:F1} rpm  净{1:F2}圈  计数{2}", veh.rearRpmRight, veh.encoderRR.RevolutionsExact, veh.encoderRR.totalCount);
            Label(new Rect(x, y, colW, rowH), encL, 16, ColText);
            Label(new Rect(x + colW, y, colW, rowH), encR, 16, ColText);
            y += rowH;
            Label(new Rect(x, y, colW, rowH), string.Format("A/B {0}/{1}  相位{2}  原始u16 {3}", veh.encoderRL.phaseA ? 1 : 0, veh.encoderRL.phaseB ? 1 : 0, veh.encoderRL.PhaseCode, veh.encoderRL.rawU16), 15, ColDim);
            Label(new Rect(x + colW, y, colW, rowH), string.Format("A/B {0}/{1}  相位{2}  原始u16 {3}", veh.encoderRR.phaseA ? 1 : 0, veh.encoderRR.phaseB ? 1 : 0, veh.encoderRR.PhaseCode, veh.encoderRR.rawU16), 15, ColDim);
            y += rowH;
            float conf = latest != null ? latest.confidence : 0f;
            float lat = vis != null ? vis.avgLatencyMs : 0f;
            Label(new Rect(x, y, colW * 1.2f, rowH), string.Format("视觉置信 {0:F2}   横向偏差 {1:+0.00;-0.00;0.00} m", conf, latest != null ? latest.lateralDev : 0f), 16, ColText);
            Label(new Rect(x + colW * 1.15f, y, colW * 0.85f, rowH), string.Format("感知延迟 {0:F1} ms   规划 {1:F2} ms", lat, game.currentPlanLatencyMs), 15, ColDim, false, TextAnchor.MiddleRight);
            y += rowH;
            Label(new Rect(x, y, colW * 1.2f, rowH), string.Format("轨迹曲率 {0:+0.00;-0.00;0.00} 1/m   预瞄 {1:F2} m", latest != null ? latest.curvature : 0f, game.pursuitLookahead), 16, ColText);
            Label(new Rect(x + colW * 1.15f, y, colW * 0.85f, rowH), string.Format("滑移 RL {0:F2} RR {1:F2} m/s", veh.slipRL, veh.slipRR), 15, ColDim, false, TextAnchor.MiddleRight);
            y += rowH;
            string stopTxt = plan.stop ? ("停车：" + plan.stopReason) : (string.IsNullOrEmpty(plan.branchNote) ? "状态：正常循迹" : ("状态：" + plan.branchNote));
            Color stc = plan.stop ? ColRed : (string.IsNullOrEmpty(plan.branchNote) ? ColGreen : ColYellow);
            Label(new Rect(x, y, r.width - pad * 2f, rowH), stopTxt, 17, stc, true);
        }

        private void DrawToolbar(Rect bar, VehiclePhysicsController veh, PatrolGame game)
        {
            float pad = 8f * s;
            float h = bar.height - pad * 2f;
            float y = bar.y + pad;
            float x = bar.x + pad;
            float bw = 74f * s;
            if (Button(new Rect(x, y, 88f * s, h), game.paused ? "继续 P" : "暂停 P", game.paused)) game.SetPaused(!game.paused);
            x += 96f * s;
            if (Button(new Rect(x, y, 74f * s, h), "单步 N")) game.StepOnce();
            x += 82f * s;
            if (Button(new Rect(x, y, 74f * s, h), "复位 R")) game.ResetVehicle();
            x += 82f * s;
            if (Button(new Rect(x, y, 86f * s, h), game.autoMode ? "手动 M" : "自动 M", !game.autoMode)) game.SetAutoMode(!game.autoMode);
            x += 94f * s;
            if (Button(new Rect(x, y, 92f * s, h), "视角 V")) game.CycleView();
            x += 100f * s;
            if (Button(new Rect(x, y, 72f * s, h), "直行 1", game.branchTarget == 0)) game.SetBranchTarget(0);
            x += 78f * s;
            if (Button(new Rect(x, y, 72f * s, h), "左 2", game.branchTarget == 1)) game.SetBranchTarget(1);
            x += 78f * s;
            if (Button(new Rect(x, y, 72f * s, h), "右 3", game.branchTarget == 2)) game.SetBranchTarget(2);
            x += 78f * s;
            if (x + 88f * s > bar.xMax - pad) return;
            if (Button(new Rect(x, y, 88f * s, h), game.showRawInLeft ? "叠加 F" : "原图 F", game.showRawInLeft)) game.showRawInLeft = !game.showRawInLeft;
            x += 96f * s;
            if (Button(new Rect(x, y, 82f * s, h), "放大 Tab", game.leftWindowZoom)) game.leftWindowZoom = !game.leftWindowZoom;
            x += 90f * s;
            if (x + 88f * s > bar.xMax - pad) return;
            if (Button(new Rect(x, y, 88f * s, h), "冻结 E")) game.ExportFrozenFrame();
            x += 96f * s;
            if (x + 76f * s > bar.xMax - pad) return;
            if (Button(new Rect(x, y, 76f * s, h), "慢放 Y")) game.CycleSlowMotion();
            x += 84f * s;
            if (x + 74f * s > bar.xMax - pad) return;
            if (Button(new Rect(x, y, 74f * s, h), "天气 T") && game.weather != null) game.weather.NextWeather();
            x += 82f * s;
            if (x + 78f * s > bar.xMax - pad) return;
            if (Button(new Rect(x, y, 78f * s, h), "配置 ↻")) veh.ApplyProfile((veh.profileIndex + 1) % VehicleProfiles.All.Length);
        }
    }
}