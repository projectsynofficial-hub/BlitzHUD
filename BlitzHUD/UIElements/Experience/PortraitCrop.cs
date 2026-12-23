using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Experience
{
    /// <summary>
    /// The HP portrait cropped to the inside of the ring from about halfway down, and left alone above that, so hair and
    /// ears come out over the ring while the shoulders stay in it. The picture itself isn't changed: it's drawn in thin
    /// strips that end at the circle.
    /// </summary>
    internal static unsafe class PortraitCrop
    {
        // in the frame's own 256x256 units
        internal static readonly Vector2 Middle = new(128f, 128f);
        internal const float Radius = 83.5f;     // just inside the edge of the dark disc
        private const float Soft = 1.2f;         // the smoothed edge
        private const float Fade = 12f;          // above the crop's start, what's outside the circle fades out instead of stopping dead

        /// <summary>
        /// The picture (from min to max, in frame units) in pieces: top and bottom, where its left and right ends are at each,
        /// and how solid it is at the left (A) and right (B) end.
        /// </summary>
        internal static List<(Vector2 TL, Vector2 TR, Vector2 BR, Vector2 BL, float ATL, float ATR, float ABR, float ABL)> Pieces(Vector2 min, Vector2 max, float start, float drop)
        {
            var list = new List<(Vector2, Vector2, Vector2, Vector2, float, float, float, float)>();
            var mid = Middle + new Vector2(0, drop); start += drop;
            var top = start - Fade;
            if (min.Y < top) { var y = MathF.Min(top, max.Y); list.Add((min, new(max.X, min.Y), new(max.X, y), new(min.X, y), 1, 1, 1, 1)); }
            var end = MathF.Min(max.Y, mid.Y + Radius + Soft);
            void Add(float y0, float y1, float a0, float b0, float a1, float b1, float s0, float t0, float s1, float t1)
            {
                // from a to b across (at the top 0 and bottom 1), as solid as s at a and t at b; kept inside the picture
                float In(float v) => Math.Clamp(v, min.X, max.X);
                float At(float a, float b, float s, float t, float v) => MathF.Abs(b - a) < 0.0001f ? t : s + (t - s) * Math.Clamp((v - a) / (b - a), 0f, 1f);
                if (MathF.Max(In(b0) - In(a0), In(b1) - In(a1)) < 0.001f) return;
                list.Add((new(In(a0), y0), new(In(b0), y0), new(In(b1), y1), new(In(a1), y1), At(a0, b0, s0, t0, In(a0)), At(a0, b0, s0, t0, In(b0)), At(a1, b1, s1, t1, In(b1)), At(a1, b1, s1, t1, In(a1))));
            }
            for (var y = MathF.Max(top, min.Y); y < end - 0.001f;)
            {
                var next = MathF.Min(end, y + (y > mid.Y + Radius * 0.85f ? 0.8f : 2f));
                float Half(float at, float r) { var d = at - mid.Y; return MathF.Abs(d) >= r ? 0f : MathF.Sqrt(r * r - d * d); }
                float h0 = Half(y, Radius), h1 = Half(next, Radius), o0 = Half(y, Radius + Soft), o1 = Half(next, Radius + Soft);
                float out0 = Math.Clamp((start - y) / Fade, 0f, 1f), out1 = Math.Clamp((start - next) / Fade, 0f, 1f);
                Add(y, next, mid.X - h0, mid.X + h0, mid.X - h1, mid.X + h1, 1, 1, 1, 1);
                Add(y, next, mid.X - o0, mid.X - h0, mid.X - o1, mid.X - h1, out0, 1, out1, 1);
                Add(y, next, mid.X + h0, mid.X + o0, mid.X + h1, mid.X + o1, 1, out0, 1, out1);
                if (out0 > 0f)
                {
                    Add(y, next, min.X, mid.X - o0, min.X, mid.X - o1, out0, out0, out1, out1);
                    Add(y, next, mid.X + o0, max.X, mid.X + o1, max.X, out0, out0, out1, out1);
                }
                y = next;
            }
            return list;
        }

        /// <param name="at">Where the picture goes, in frame units.</param>
        /// <param name="drop">How far the frame is shaken down right now.</param>
        public static void Draw(ImDrawListPtr dl, string path, float scale, Vector2 at, float drop, uint color)
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            var tex = ImageDrawing.GetSharedTexture(path).GetWrapOrEmpty();
            var size = new Vector2(tex.Width, tex.Height) * scale;
            if (size.X < 1f || size.Y < 1f) return;
            var origin = ImGui.GetItemRectMin(); var k = cfg.Scale;
            dl.PushClipRect(origin + (at - size) * k, origin + (at + size * 2f) * k);
            foreach (var p in Pieces(at, at + size, cfg.PortraitCropStart, drop))
            {
                var from = dl.VtxBuffer.Size;
                Vector2 S(Vector2 v) => origin + v * k;
                Vector2 T(Vector2 v) => (v - at) / size;
                dl.AddImageQuad(tex.Handle, S(p.TL), S(p.TR), S(p.BR), S(p.BL), T(p.TL), T(p.TR), T(p.BR), T(p.BL), color);
                if (dl.VtxBuffer.Size != from + 4) continue;   // (drawn some other way: leave it solid)
                var v = dl.VtxBuffer.Data;
                v[from].Col = Faded(color, p.ATL); v[from + 1].Col = Faded(color, p.ATR); v[from + 2].Col = Faded(color, p.ABR); v[from + 3].Col = Faded(color, p.ABL);
            }
            dl.PopClipRect();
        }

        private static uint Faded(uint c, float a) => (c & 0x00FFFFFFu) | ((uint)((c >> 24) * a) << 24);

        /// <summary>Where a picture this size fills the ring: a little wider than the disc, its bottom at the disc's.</summary>
        public static (Vector2 At, float Scale) Fit(float w, float h)
        {
            var scale = 192f / MathF.Max(1f, w);
            return (new Vector2(MathF.Round(Middle.X - 96f), MathF.Round(Middle.Y + 85f - h * scale)), scale);
        }
    }
}
