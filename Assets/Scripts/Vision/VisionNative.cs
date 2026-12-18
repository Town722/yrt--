using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PatrolV2
{
    /// <summary>与 Native/Bridge.cpp 中 VnavFrameV2 二进制布局一致的托管结构。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VnavFrameV2
    {
        public int version;
        public int struct_size;
        public int width;
        public int height;
        public long timestamp_ns;
        public int frame_idx;
        public int status;       // 1 OK, 2 LOW_CONF, 3 NO_ROAD, 4 INVALID, 5 NOT_READY
        public int error_code;
        public float confidence;
        public float seed_score;
        public float lateral_dev_m;
        public float heading_dev;
        public float curvature;
        public float width_near;
        public float mask_area_m2;
        public float shadow_ratio;
        public float blown_ratio;
        public float lookahead_x;
        public float lookahead_y;
        public int appearance_frozen;
        public int fitted;
        public int metric_valid;
        public int center_n;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] center_x;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] center_y;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] center_conf;
        public int left_n;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public float[] left_x;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public float[] left_y;
        public int right_n;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public float[] right_x;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public float[] right_y;
        public int junction_n;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_x_start;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_x_end;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_ext_l;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_ext_r;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_depth;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] junc_conf;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] junc_has_l;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] junc_has_r;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] junc_forward;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] junc_rejected;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] junc_exit_mask;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8 * 24)] public byte[] junc_type;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8 * 16)] public byte[] junc_state;
        public int stop_active;
        public float stop_x;
        public float stop_y;

        public static VnavFrameV2 CreateEmpty()
        {
            return new VnavFrameV2
            {
                center_x = new float[64], center_y = new float[64], center_conf = new float[64],
                left_x = new float[128], left_y = new float[128],
                right_x = new float[128], right_y = new float[128],
                junc_x_start = new float[8], junc_x_end = new float[8],
                junc_ext_l = new float[8], junc_ext_r = new float[8],
                junc_depth = new float[8], junc_conf = new float[8],
                junc_has_l = new int[8], junc_has_r = new int[8],
                junc_forward = new int[8], junc_rejected = new int[8], junc_exit_mask = new int[8],
                junc_type = new byte[8 * 24], junc_state = new byte[8 * 16],
            };
        }

        public string JuncType(int i) { return ReadAscii(junc_type, i * 24, 24); }
        public string JuncState(int i) { return ReadAscii(junc_state, i * 16, 16); }

        private static string ReadAscii(byte[] buf, int offset, int len)
        {
            if (buf == null) return "";
            int n = 0;
            while (n < len && offset + n < buf.Length && buf[offset + n] != 0) n++;
            return Encoding.ASCII.GetString(buf, offset, n);
        }
    }

    public static class VisionNative
    {
        private const string Dll = "PatrolRoad";
        public const int ExpectedWidth = 320;
        public const int ExpectedHeight = 240;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_Version();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_StructSize();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern int VnavV2_Reset(string cfgPath);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_Process(IntPtr pixels, int width, int height, long timestampNs,
            int frameIdx, float wheelSpeedLeft, float wheelSpeedRight, int inputBottomUp,
            ref VnavFrameV2 output);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_ProjectGround(float x, float y, out float u, out float v);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_GetConfigInfo([Out] double[] vals, int n, out ulong cfgHash);

        // V2.5: independent confidence factors + per-row acceptance diagnostics for the last frame.
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_GetLastDiag([Out] double[] vals, int n);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int VnavV2_GetRowDiag([Out] float[] x, [Out] float[] l, [Out] float[] r,
            [Out] float[] validColFrac, [Out] int[] flags, int maxRows);
    }
}