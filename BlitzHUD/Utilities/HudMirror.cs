using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Mirrors the whole HP frame (ring, bars, gauges) left-right and/or up-down by reflecting the draw list's
    /// vertices and clip rects after it's drawn. Text and labels are marked as "runs" and flipped back in place,
    /// so numbers and words stay readable.
    /// </summary>
    public static unsafe class HudMirror
    {
        public static bool FlipX { get; private set; }
        public static bool FlipY { get; private set; }
        public static bool Odd => FlipX ^ FlipY;            // one reflection: lettering laid along a path must be reversed
        private static bool _on;
        private static ImDrawListPtr _dl;
        private static int _vtx0, _idx0, _depth, _runStart;
        private static readonly List<(int s, int e)> Runs = new();

        public static void Begin(ImDrawListPtr dl, int mode)
        {
            FlipX = mode is 1 or 3; FlipY = mode is 2 or 3;
            _on = FlipX || FlipY; Runs.Clear(); _depth = 0;
            if (!_on) return;
            _dl = dl;
            dl.AddDrawCmd();
            _vtx0 = dl.VtxBuffer.Size; _idx0 = dl.IdxBuffer.Size;
        }

        /// <summary>Start of something that must stay readable (text, numbers, a label image).</summary>
        public static void RunStart(ImDrawListPtr dl) { if (_on && _depth++ == 0) _runStart = dl.VtxBuffer.Size; }
        public static void RunEnd(ImDrawListPtr dl) { if (_on && _depth > 0 && --_depth == 0) Runs.Add((_runStart, dl.VtxBuffer.Size)); }

        public static void Apply(Vector2 pivot)
        {
            if (!_on) return;
            _on = false;
            var v = _dl.VtxBuffer.Data; var n = _dl.VtxBuffer.Size;
            for (var i = _vtx0; i < n; i++)
            {
                if (FlipX) v[i].Pos.X = 2 * pivot.X - v[i].Pos.X;
                if (FlipY) v[i].Pos.Y = 2 * pivot.Y - v[i].Pos.Y;
            }
            foreach (var (s, e) in Runs)   // flip each label back around its own centre
            {
                if (e <= s) continue;
                var min = new Vector2(float.MaxValue); var max = new Vector2(float.MinValue);
                for (var i = s; i < e; i++) { min = Vector2.Min(min, v[i].Pos); max = Vector2.Max(max, v[i].Pos); }
                var c = (min + max) / 2f;
                for (var i = s; i < e; i++)
                {
                    if (FlipX) v[i].Pos.X = 2 * c.X - v[i].Pos.X;
                    if (FlipY) v[i].Pos.Y = 2 * c.Y - v[i].Pos.Y;
                }
            }
            var cmd = _dl.CmdBuffer.Data; var cn = _dl.CmdBuffer.Size;
            for (var k = 0; k < cn; k++)
            {
                if (cmd[k].IdxOffset + cmd[k].ElemCount <= (uint)_idx0) continue;   // only commands that hold frame geometry
                var r = cmd[k].ClipRect;
                if (FlipX) { var x1 = 2 * pivot.X - r.Z; var x2 = 2 * pivot.X - r.X; r.X = x1; r.Z = x2; }
                if (FlipY) { var y1 = 2 * pivot.Y - r.W; var y2 = 2 * pivot.Y - r.Y; r.Y = y1; r.W = y2; }
                cmd[k].ClipRect = r;
            }
            _dl.AddDrawCmd();   // anything drawn later starts a fresh, unmirrored command
        }
    }
}
