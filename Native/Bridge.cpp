// PatrolForest V2 native bridge: extends V1 ResetRoad/ReadRoad while exposing
// versioned perception output (BEV edges, center curve, confidence, junctions).
#include "vnav/bev.h"
#include "vnav/junction.h"
#include "vnav/road.h"

#include <opencv2/imgproc.hpp>
#include <opencv2/imgcodecs.hpp>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <string>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#endif

using namespace vnav;

namespace {
constexpr int kMaxCenter = 64;
constexpr int kMaxEdge = 128;
constexpr int kMaxJunction = 8;
constexpr int kMaxJType = 24;
constexpr int kMaxJState = 16;
constexpr int kStructVersion = 2;

struct VnavFrameV2 {
  int32_t version;
  int32_t struct_size;
  int32_t width;
  int32_t height;
  int64_t timestamp_ns;
  int32_t frame_idx;
  int32_t status;       // 1=OK, 2=LOW_CONF, 3=NO_ROAD, 4=INVALID_INPUT, 5=NOT_READY
  int32_t error_code;   // 0=OK, 1=uncalibrated(metric invalid), <0 internal error
  float confidence;
  float seed_score;
  float lateral_dev_m;
  float heading_dev;
  float curvature;
  float width_near;
  float mask_area_m2;
  float shadow_ratio;
  float blown_ratio;
  float lookahead_x;
  float lookahead_y;
  int32_t appearance_frozen;
  int32_t fitted;
  int32_t metric_valid;
  int32_t center_n;
  float center_x[kMaxCenter];
  float center_y[kMaxCenter];
  float center_conf[kMaxCenter];
  int32_t left_n;
  float left_x[kMaxEdge];
  float left_y[kMaxEdge];
  int32_t right_n;
  float right_x[kMaxEdge];
  float right_y[kMaxEdge];
  int32_t junction_n;
  float junc_x_start[kMaxJunction];
  float junc_x_end[kMaxJunction];
  float junc_ext_l[kMaxJunction];
  float junc_ext_r[kMaxJunction];
  float junc_depth[kMaxJunction];
  float junc_conf[kMaxJunction];
  int32_t junc_has_l[kMaxJunction];
  int32_t junc_has_r[kMaxJunction];
  int32_t junc_forward[kMaxJunction];
  int32_t junc_rejected[kMaxJunction];
  int32_t junc_exit_mask[kMaxJunction];
  char junc_type[kMaxJunction * kMaxJType];
  char junc_state[kMaxJunction * kMaxJState];
  int32_t stop_active;
  float stop_x;
  float stop_y;
};

static Config g_cfg;
static BevMapper g_mapper;
static RoadSegmenter g_segmenter;
static bool g_ready = false;
static unsigned long long g_cfg_hash = 0;
static RoadGeom g_last_geom;
static SegResult g_last_seg;
static int g_last_process_ok = 0;
static int g_diag_frames_written = 0;
static double g_prev_width = 0.0;
#ifdef _WIN32
std::wstring widen_utf8(const char* s);
#endif

static unsigned long long hash_file_utf8(const char* path) {
  unsigned long long h = 1469598103934665603ULL;
#ifdef _WIN32
  std::wstring w = widen_utf8(path);
  if (w.empty()) return 0;
  FILE* f = _wfopen(w.c_str(), L"rb");
#else
  FILE* f = std::fopen(path, "rb");
#endif
  if (!f) return 0;
  unsigned char buf[4096];
  size_t n;
  while ((n = std::fread(buf, 1, sizeof(buf), f)) > 0) {
    for (size_t i = 0; i < n; ++i) { h ^= buf[i]; h *= 1099511628211ULL; }
  }
  std::fclose(f);
  return h;
}

void set_jstr(char* dst, int idx, int stride, const std::string& s) {
  char* p = dst + idx * stride;
  std::memset(p, 0, stride);
  if (stride <= 0) return;
  std::strncpy(p, s.c_str(), static_cast<size_t>(stride - 1));
}

#ifdef _WIN32
std::wstring widen_utf8(const char* s) {
  if (!s || !*s) return std::wstring();
  int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
  if (n <= 0) return std::wstring();
  std::wstring w(static_cast<size_t>(n - 1), L'\0');
  MultiByteToWideChar(CP_UTF8, 0, s, -1, &w[0], n);
  return w;
}
#endif

// Config::load uses narrow paths; on Windows copy non-ANSI paths to an ASCII temp file.
bool load_config_robust(const char* path, std::string& err) {
  if (g_cfg.load(path, err)) return true;
#ifdef _WIN32
  std::wstring w = widen_utf8(path);
  if (w.empty()) return false;
  FILE* src = _wfopen(w.c_str(), L"rb");
  if (!src) return false;
  char temp_dir[MAX_PATH] = {0};
  char temp_name[MAX_PATH] = {0};
  uint32_t td = GetTempPathA(MAX_PATH, temp_dir);
  if (td == 0 || td >= MAX_PATH) { std::fclose(src); return false; }
  if (GetTempFileNameA(temp_dir, "vnc", 0, temp_name) == 0) { std::fclose(src); return false; }
  FILE* dst = std::fopen(temp_name, "wb");
  if (!dst) { std::fclose(src); DeleteFileA(temp_name); return false; }
  char buf[4096];
  size_t n = 0;
  while ((n = std::fread(buf, 1, sizeof(buf), src)) > 0) std::fwrite(buf, 1, n, dst);
  std::fclose(src);
  std::fclose(dst);
  bool ok = g_cfg.load(temp_name, err);
  DeleteFileA(temp_name);
  return ok;
#else
  return false;
#endif
}

void reset_output(VnavFrameV2* out) {
  if (!out) return;
  std::memset(out, 0, sizeof(VnavFrameV2));
  out->version = kStructVersion;
  out->struct_size = static_cast<int32_t>(sizeof(VnavFrameV2));
}
}  // namespace

extern "C" {

__declspec(dllexport) int VnavV2_Version() { return kStructVersion; }
__declspec(dllexport) int VnavV2_StructSize() { return static_cast<int>(sizeof(VnavFrameV2)); }

// Keep V1 API unchanged for compatibility.
__declspec(dllexport) int ResetRoad(const char* path) {
  g_prev_width = 0.0;
  try {
    g_ready = false;
    g_cfg = Config();
    g_segmenter = RoadSegmenter();
    std::string err;
    if (!load_config_robust(path, err)) return 0;
    g_cfg_hash = hash_file_utf8(path);
    g_mapper.configure(g_cfg);
    g_segmenter.configure(g_cfg, g_mapper.grid);
    g_ready = g_mapper.metric_valid;
    return g_ready ? 1 : 0;
  } catch (...) {
    return 0;
  }
}

__declspec(dllexport) int ReadRoad(unsigned char* pixels, float* left, float* score) {
  try {
    if (!g_ready || !pixels || !left || !score) return -1;
    cv::Mat rgb(240, 320, CV_8UC3, pixels), bgr;
    cv::flip(rgb, bgr, 0);
    cv::cvtColor(bgr, bgr, cv::COLOR_RGB2BGR);
    auto s = g_segmenter.process(g_mapper.warp(bgr), g_mapper.valid_mask);
    double q = clampd(.45 + .55 * s.seed_score, 0., 1.);
    if (s.appearance_frozen) q *= .8;
    if (s.mask_area_m2 < .4) q *= .4;
    auto g = analyze_road(s.mask, g_mapper.grid, g_cfg, q);
    *score = float(g.conf);
    *left = float(g.center_at(2.0));
    return g.fitted && std::isfinite(*left) && std::isfinite(*score) ? 1 : 0;
  } catch (...) {
    return -1;
  }
}

__declspec(dllexport) int VnavV2_Reset(const char* cfg_path) {
  try {
    g_ready = false;
    g_cfg = Config();
    g_segmenter = RoadSegmenter();
    std::string err;
    if (!cfg_path || !*cfg_path || !load_config_robust(cfg_path, err)) return 0;
    g_cfg_hash = hash_file_utf8(cfg_path);
    g_mapper.configure(g_cfg);
    g_segmenter.configure(g_cfg, g_mapper.grid);
    if (!g_mapper.metric_valid) return -2;
    g_last_geom = RoadGeom();
    g_last_seg = SegResult();
    g_last_process_ok = 0;
    g_prev_width = 0.0;
    g_diag_frames_written = 0;
    g_ready = true;
    return 1;
  } catch (...) {
    return -1;
  }
}

// V2.4: expose the calibration actually parsed by native Config so C# can verify init/reset mismatch.
// vals[0..11] = fx, fy, cx, cy, height_m, pitch_deg, k1, k2, width, height_px, calibrated, metric_valid
__declspec(dllexport) int VnavV2_GetConfigInfo(double* vals, int n, unsigned long long* hash_out) {
  if (!vals || n < 12) return -1;
  const Calib& c = g_mapper.cam;
  vals[0] = c.fx; vals[1] = c.fy; vals[2] = c.cx; vals[3] = c.cy;
  vals[4] = c.height_m; vals[5] = c.pitch_deg; vals[6] = c.k1; vals[7] = c.k2;
  vals[8] = static_cast<double>(c.width); vals[9] = static_cast<double>(c.height);
  vals[10] = c.calibrated ? 1.0 : 0.0; vals[11] = g_mapper.metric_valid ? 1.0 : 0.0;
  if (hash_out) *hash_out = g_cfg_hash;
  return g_ready ? 1 : 0;
}

// V2.5 diagnostics: expose every confidence factor and row counters of the last processed frame.
// vals[0..23] = conf, seg_quality, fit_q, vf_factor, valid_frac, fit_rms, vcnt, vtot, ridx,
// rows, c_valid, raw_valid, mask_area, seed_score, appearance_frozen, width_near,
// seg_raw_quality, fitted, fit_span_ok, rows_visible, vcnt_valid_mask, vtot_valid_mask,
// min_visible_x, max_visible_x
__declspec(dllexport) int VnavV2_GetLastDiag(double* vals, int n) {
  if (!vals || n < 24) return -1;
  const RoadGeom& g = g_last_geom;
  vals[0] = g.conf; vals[1] = g.dbg_seg_quality; vals[2] = g.dbg_fit_q; vals[3] = g.dbg_vf_factor;
  vals[4] = g.valid_frac; vals[5] = g.fit_rms; vals[6] = g.dbg_vcnt; vals[7] = g.dbg_vtot;
  vals[8] = g.dbg_ridx; vals[9] = g.dbg_rows; vals[10] = g.dbg_c_valid; vals[11] = g.dbg_raw_valid;
  vals[12] = g_last_seg.mask_area_m2; vals[13] = g_last_seg.seed_score;
  vals[14] = g_last_seg.appearance_frozen ? 1.0 : 0.0; vals[15] = g.width_near;
  vals[16] = clampd(0.45 + 0.55 * g_last_seg.seed_score, 0.0, 1.0);
  vals[17] = g.fitted ? 1.0 : 0.0;
  vals[18] = g.dbg_span_ok ? 1.0 : 0.0;
  int vis = 0, vc_vis = 0, vt_vis = 0;
  double minx = 1e9, maxx = -1e9;
  for (int r = 0; r < g_mapper.valid_mask.rows && r < g.dbg_rows; ++r) {
    int any = 0;
    for (int c = 0; c < g_mapper.valid_mask.cols; ++c) if (g_mapper.valid_mask.at<uint8_t>(r, c)) { any = 1; break; }
    if (!any) continue;
    ++vis;
    double X = g.X[r];
    if (X < minx) minx = X;
    if (X > maxx) maxx = X;
    double w = g.c_valid[r] ? (g.Lc[r] - g.Rc[r]) : -1.0;
    bool wok = g.c_valid[r] && w >= 0.55 * g.width_near && w <= 1.6 * g.width_near;
    if (X >= 0.5 && X <= 5.5) {
      ++vt_vis;
      if (wok) ++vc_vis;
    }
  }
  vals[19] = vis; vals[20] = vc_vis; vals[21] = vt_vis;
  vals[22] = minx < 1e8 ? minx : 0.0; vals[23] = maxx > -1e8 ? maxx : 0.0;
  return g_last_process_ok;
}

// Per-row diagnostics of last frame. flags bits:
// 1 c_valid, 2 raw_valid, 4 in_fit_range(0.5..fit_x1), 8 width_ok, 16 counted_vtot(0.5..5.5),
// 32 counted_vcnt, 64 row_visible_any, 128 c_valid_with_visible_mask
__declspec(dllexport) int VnavV2_GetRowDiag(float* x_out, float* l_out, float* r_out,
                                           float* valid_col_frac, int* flags, int max_rows) {
  if (!x_out || !l_out || !r_out || !valid_col_frac || !flags || max_rows <= 0) return -1;
  const RoadGeom& g = g_last_geom;
  int n = std::min(max_rows, g.dbg_rows);
  const double fit_x1 = g_cfg.num("geo.fit_x1", 6.5);
  const double w0 = g.width_near;
  for (int r = 0; r < n; ++r) {
    x_out[r] = static_cast<float>(g.X[r]);
    l_out[r] = std::isfinite(g.Lc[r]) ? static_cast<float>(g.Lc[r]) : 0.f;
    r_out[r] = std::isfinite(g.Rc[r]) ? static_cast<float>(g.Rc[r]) : 0.f;
    int vis_cols = 0;
    if (r < g_mapper.valid_mask.rows) {
      for (int c = 0; c < g_mapper.valid_mask.cols; ++c) vis_cols += g_mapper.valid_mask.at<uint8_t>(r, c) ? 1 : 0;
    }
    valid_col_frac[r] = g_mapper.valid_mask.cols > 0 ? static_cast<float>(vis_cols) / g_mapper.valid_mask.cols : 0.f;
    int f = 0;
    bool cv = g.c_valid[r] != 0;
    bool rv = g.raw_valid[r] != 0;
    double X = g.X[r];
    if (cv) f |= 1;
    if (rv) f |= 2;
    if (X >= 0.5 && X <= fit_x1) f |= 4;
    double w = cv ? (g.Lc[r] - g.Rc[r]) : 0.0;
    bool wok = cv && w >= 0.55 * w0 && w <= 1.6 * w0;
    if (wok) f |= 8;
    if (X >= 0.5 && X <= 5.5) f |= 16;
    if (X >= 0.5 && X <= 5.5 && wok) f |= 32;
    if (g.edge_clipped[r]) f |= 256;
    if (vis_cols > 0) f |= 64;
    if (vis_cols > 0 && cv) f |= 128;
    {
      double C0 = g.predict_center(X);
      double half = 0.5 * g.predict_width(X) + g_cfg.num("geo.corridor_margin", 0.22);
      int cL = g_mapper.grid.col_of(C0 + half), cR = g_mapper.grid.col_of(C0 - half);
      if (cL > cR) std::swap(cL, cR);
      cL = std::max(0, cL); cR = std::min(g_mapper.valid_mask.cols - 1, cR);
      int inb = 0, totc = 0;
      if (r < g_mapper.valid_mask.rows && cR >= cL) {
        const uint8_t* vp = g_mapper.valid_mask.ptr<uint8_t>(r);
        for (int c = cL; c <= cR; ++c) { ++totc; if (vp[c]) ++inb; }
      }
      if (totc > 0 && static_cast<double>(inb) / totc >= 0.80 && !g.edge_clipped[r]) f |= 512;
    }
    flags[r] = f;
  }
  return n;
}

// Ground-plane point (x forward, y left relative to camera ground point) -> input pixel.
__declspec(dllexport) int VnavV2_ProjectGround(float x, float y, float* u, float* v) {
  if (!g_ready || !u || !v) return 0;
  const Calib& c = g_mapper.cam;
  const double th = c.pitch_deg * kPi / 180.0;
  const double cs = std::cos(th), sn = std::sin(th);
  const double xc = -static_cast<double>(y);
  const double yc = c.height_m * cs - static_cast<double>(x) * sn;
  const double zc = static_cast<double>(x) * cs + c.height_m * sn;
  if (zc <= 0.05) return 0;
  const double uu = c.fx * xc / zc + c.cx;
  const double vv = c.fy * yc / zc + c.cy;
  *u = static_cast<float>(uu);
  *v = static_cast<float>(vv);
  return (uu >= 0 && uu <= c.width && vv >= 0 && vv <= c.height) ? 1 : 2;
}

__declspec(dllexport) int VnavV2_Process(const unsigned char* pixels, int width, int height,
                                         int64_t timestamp_ns, int frame_idx,
                                         float wheel_speed_left, float wheel_speed_right,
                                         int input_bottom_up, VnavFrameV2* out) {
  if (!out) return -1;
  reset_output(out);
  out->width = width;
  out->height = height;
  out->timestamp_ns = timestamp_ns;
  out->frame_idx = frame_idx;
  if (!pixels || width <= 0 || height <= 0) {
    out->status = 4;
    out->error_code = -2;
    out->stop_active = 1;
    return -1;
  }
  if (!g_ready) {
    out->status = 5;
    out->error_code = -3;
    out->stop_active = 1;
    return -1;
  }
  try {
    cv::Mat rgb(height, width, CV_8UC3, const_cast<unsigned char*>(pixels));
    cv::Mat bgr;
    if (input_bottom_up) cv::flip(rgb, bgr, 0);
    else bgr = rgb.clone();
    cv::cvtColor(bgr, bgr, cv::COLOR_RGB2BGR);

    const cv::Mat bev = g_mapper.warp(bgr);
    const auto seg = g_segmenter.process(bev, g_mapper.valid_mask);
    if (const char* dm = std::getenv("VNAV_DUMP_MASK")) {
      cv::imwrite(std::string(dm), seg.mask);
      cv::imwrite(std::string(dm) + ".bev.png", bev);
      cv::imwrite(std::string(dm) + ".valid.png", g_mapper.valid_mask);
    }
    double q = clampd(.45 + .55 * seg.seed_score, 0., 1.);
    if (seg.appearance_frozen) q *= .8;
    if (seg.mask_area_m2 < .4) q *= .4;
    const RoadGeom g = analyze_road(seg.mask, g_mapper.grid, g_cfg, q, g_mapper.valid_mask, g_prev_width);
    if (g.fitted && std::isfinite(g.width_near) && g.width_near > 1.4 && g.width_near < 4.5 && g.conf > 0.30) g_prev_width = g.width_near;
    g_last_geom = g;
    g_last_seg = seg;
    g_last_process_ok = 1;
    if (const char* ddir = std::getenv("VNAV_DIAG_DIR")) {
      int limit = 3;
      if (const char* ls = std::getenv("VNAV_DIAG_LIMIT")) limit = std::atoi(ls);
      if (g_diag_frames_written < limit) {
        std::string dir(ddir);
        char prefix[32];
        std::snprintf(prefix, sizeof(prefix), "/f%04d", frame_idx);
        std::string base = dir + prefix;
        cv::imwrite(base + "_input.png", bgr);
        cv::imwrite(base + "_bev.png", bev);
        cv::imwrite(base + "_mask.png", seg.mask);
        cv::imwrite(base + "_valid.png", g_mapper.valid_mask);
        cv::Mat ov = bev.clone();
        cv::Mat inp_ov = bgr.clone();
        for (int r = 0; r < g_mapper.grid.rows; ++r) {
          if (!g.c_valid[r]) continue;
          double X = g.X[r];
          bool inr = X >= 0.5 && X <= g_cfg.num("geo.fit_x1", 6.5);
          double w = g.Lc[r] - g.Rc[r];
          bool wok = w >= 0.55 * g.width_near && w <= 1.6 * g.width_near;
          cv::Scalar col = (inr && wok) ? cv::Scalar(0, 255, 0) : cv::Scalar(0, 0, 255);
          int cl = g_mapper.grid.col_of(g.Lc[r]), cr = g_mapper.grid.col_of(g.Rc[r]);
          cv::line(ov, cv::Point(cl, r), cv::Point(cr, r), col, 1);
          int cc = g_mapper.grid.col_of(0.5 * (g.Lc[r] + g.Rc[r]));
          if (cc >= 0 && cc < g_mapper.grid.cols) {
            float u = g_mapper.map_x.at<float>(r, cc), v = g_mapper.map_y.at<float>(r, cc);
            if (u >= 0 && u < bgr.cols && v >= 0 && v < bgr.rows)
              cv::circle(inp_ov, cv::Point(cvRound(u), cvRound(v)), 1, col, -1);
          }
          if (g.raw_valid[r]) {
            int cm = g_mapper.grid.col_of(0.5 * (g.Lraw[r] + g.Rraw[r]));
            if (cm >= 0 && cm < g_mapper.grid.cols)
              cv::circle(ov, cv::Point(cm, r), 0, cv::Scalar(255, 128, 0), -1);
          }
        }
        cv::imwrite(base + "_bev_accept_overlay.png", ov);
        cv::imwrite(base + "_input_accept_overlay.png", inp_ov);
        // row flags CSV for this exact frame
        std::ofstream rf(base + "_rows.csv");
        rf << "row,X,Lc,Rc,width,valid_col_frac,flags\n";
        const double fit_x1 = g_cfg.num("geo.fit_x1", 6.5);
        for (int r = 0; r < g_mapper.grid.rows; ++r) {
          int vis = 0;
          for (int c = 0; c < g_mapper.valid_mask.cols; ++c) vis += g_mapper.valid_mask.at<uint8_t>(r, c) ? 1 : 0;
          double vfcol = static_cast<double>(vis) / std::max(1, g_mapper.valid_mask.cols);
          int f = 0; bool cv = g.c_valid[r] != 0; bool rv = g.raw_valid[r] != 0;
          double w = cv ? (g.Lc[r] - g.Rc[r]) : 0.0;
          bool wok = cv && w >= 0.55 * g.width_near && w <= 1.6 * g.width_near;
          if (cv) f |= 1; if (rv) f |= 2;
          if (g.X[r] >= 0.5 && g.X[r] <= fit_x1) f |= 4;
          if (wok) f |= 8;
          if (g.X[r] >= 0.5 && g.X[r] <= 5.5) f |= 16;
          if (g.X[r] >= 0.5 && g.X[r] <= 5.5 && wok) f |= 32;
          if (vis > 0) f |= 64; if (vis > 0 && cv) f |= 128;
          rf << r << "," << g.X[r] << ","
             << (std::isfinite(g.Lc[r]) ? g.Lc[r] : 0.0) << ","
             << (std::isfinite(g.Rc[r]) ? g.Rc[r] : 0.0) << "," << w << "," << vfcol << "," << f << "\n";
        }
        g_diag_frames_written++;
      }
    }

    out->confidence = static_cast<float>(g.conf);
    out->seed_score = static_cast<float>(seg.seed_score);
    out->lateral_dev_m = std::isfinite(g.lateral_dev) ? static_cast<float>(g.lateral_dev) : 0.f;
    out->heading_dev = std::isfinite(g.heading_dev) ? static_cast<float>(g.heading_dev) : 0.f;
    out->curvature = std::isfinite(g.curvature) ? static_cast<float>(g.curvature) : 0.f;
    out->width_near = static_cast<float>(g.width_near);
    out->mask_area_m2 = static_cast<float>(seg.mask_area_m2);
    out->shadow_ratio = static_cast<float>(seg.shadow_ratio);
    out->blown_ratio = static_cast<float>(seg.blown_ratio);
    out->appearance_frozen = seg.appearance_frozen ? 1 : 0;
    out->fitted = g.fitted ? 1 : 0;
    out->metric_valid = g.metric_valid ? 1 : 0;
    out->error_code = g.metric_valid ? 0 : 1;
    (void)wheel_speed_left;
    (void)wheel_speed_right;

    if (g.fitted && std::isfinite(g.conf)) {
      double x0 = 0.55;
      if (g.center_xmin > 0.6) x0 = std::max(x0, g.center_xmin - 0.05);
      const double x1 = std::min(6.5, g_mapper.grid.x_max);
      const double step = 0.25;
      for (double x = x0; x <= x1 + 1e-6 && out->center_n < kMaxCenter; x += step) {
        const double y = g.center_at(x);
        if (!std::isfinite(y)) continue;
        const int i = out->center_n++;
        out->center_x[i] = static_cast<float>(x);
        out->center_y[i] = static_cast<float>(y);
        out->center_conf[i] = static_cast<float>(q);
      }
      const int rows = g_mapper.grid.rows;
      const int stride = 2;
      for (int r = rows - 1; r >= 0; r -= stride) {
        if (!g.c_valid[r]) continue;
        const double x = g.X[r];
        if (x < 0.5 || x > 6.5) continue;
        if (std::isfinite(g.Lc[r]) && out->left_n < kMaxEdge) {
          const int i = out->left_n++;
          out->left_x[i] = static_cast<float>(x);
          out->left_y[i] = static_cast<float>(g.Lc[r]);
        }
        if (std::isfinite(g.Rc[r]) && out->right_n < kMaxEdge) {
          const int i = out->right_n++;
          out->right_x[i] = static_cast<float>(x);
          out->right_y[i] = static_cast<float>(g.Rc[r]);
        }
      }
      const double lx = g_cfg.num("geo.lookahead_m", 2.0);
      out->lookahead_x = static_cast<float>(lx);
      out->lookahead_y = static_cast<float>(g.center_at(lx));
    }

    if (g.fitted) {
      std::vector<JunctionObs> obs = detect_junctions(g, bev, seg.mask, g_mapper.grid, g_cfg, nullptr);
      for (const auto& o : obs) {
        if (out->junction_n >= kMaxJunction) break;
        if (!o.valid && o.type == "none" && o.conf <= 0.f) continue;
        const int i = out->junction_n++;
        out->junc_x_start[i] = std::isfinite(o.x_start) ? static_cast<float>(o.x_start) : 0.f;
        out->junc_x_end[i] = std::isfinite(o.x_end) ? static_cast<float>(o.x_end) : 0.f;
        out->junc_ext_l[i] = static_cast<float>(o.ext_l);
        out->junc_ext_r[i] = static_cast<float>(o.ext_r);
        out->junc_depth[i] = static_cast<float>(o.depth);
        out->junc_conf[i] = static_cast<float>(std::max(0.0, std::min(1.0, o.conf)));
        out->junc_has_l[i] = o.has_l ? 1 : 0;
        out->junc_has_r[i] = o.has_r ? 1 : 0;
        out->junc_forward[i] = o.forward_cont ? 1 : 0;
        out->junc_rejected[i] = o.rejected ? 1 : 0;
        out->junc_exit_mask[i] = o.exit_dir_mask;
        set_jstr(out->junc_type, i, kMaxJType, o.type);
        set_jstr(out->junc_state, i, kMaxJState,
                 (!o.rejected && o.valid && o.conf >= 0.35) ? "candidate" : "rejected");
      }
    }

    const bool road_ok = g.fitted && std::isfinite(g.conf) && g.conf >= 0.25f && seg.mask_area_m2 >= 0.4;
    out->status = road_ok ? 1 : 3;
    if (out->status == 1 && out->confidence < 0.35f) out->status = 2;
    out->stop_active = (out->status == 1) ? 0 : 1;
    if (out->stop_active) {
      out->stop_x = 0.45f;
      out->stop_y = 0.0f;
    }
    return 1;
  } catch (...) {
    out->status = 4;
    out->error_code = -99;
    out->stop_active = 1;
    return -1;
  }
}

}  // extern "C"