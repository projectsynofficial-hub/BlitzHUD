using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Our overlays are drawn on top of the game's own windows, so a right-click menu or a hover tooltip opened over
    /// them ends up underneath. While one is open, only the parts of our overlays that are actually under it are
    /// faded right down (each shape on its own), so it can be read and clicked, and everything else stays as it is.
    /// </summary>
    public static unsafe class OverlayYield
    {
        private static readonly string[] Menus =
            { "ContextMenu", "AddonContextMenuTitle", "ContextMenuTitle", "ContextIconMenu", "AddonContextSub", "SelectString", "SelectIconString", "SelectYesno",
              "ActionDetail", "ItemDetail", "Tooltip" };   // hover tooltips for actions, items and buttons

        private const float Faded = 0.12f;
        private static int _frame = -1;
        private static readonly List<Vector4> _rects = new();
        private static bool[] _mark = new bool[4096];

        /// <summary>Each open menu's own screen rectangle (x1, y1, x2, y2), refreshed once per frame.</summary>
        private static List<Vector4> MenuRects()
        {
            var f = ImGui.GetFrameCount();
            if (f == _frame) return _rects;
            _frame = f;
            _rects.Clear();
            foreach (var name in Menus)
            {
                var u = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                if (u == null || !u->IsVisible || u->RootNode == null) continue;
                var n = u->RootNode; var s = u->Scale;
                // open but with nothing to see (a tooltip left blank, or faded out): nothing to make room for
                if (!n->IsVisible() || n->Color.A == 0 || n->Width * s < 24 || n->Height * s < 16) continue;
                var (x1, y1) = (Scr.At(n).X, Scr.At(n).Y); var x2 = x1 + n->Width * s; var y2 = y1 + n->Height * s;
                if (x2 <= x1 || y2 <= y1) continue;
                _rects.Add(new Vector4(x1 - 4, y1 - 4, x2 + 4, y2 + 4));
            }
            return _rects;
        }

        /// <summary>
        /// The screen without the open menus, as rectangles to clip to. For big shapes: fading a long edge fades all of
        /// it, however little is covered, so those are cut out exactly where the menu is instead.
        /// </summary>
        public static List<(Vector2 Min, Vector2 Max)> ClearRegions(Vector2 min, Vector2 max) => Without(MenuRects(), min, max);

        // the party portraits as a duty begins, and the ones for a commendation at the end
        private static readonly string[] Portraits = { "BannerParty", "BannerMIP" };
        private static int _cardFrame = -1;
        private static readonly List<Vector4> _cards = new();

        /// <summary>Each portrait card (and the title over them) on screen right now, refreshed once per frame.</summary>
        private static List<Vector4> CardRects()
        {
            var f = ImGui.GetFrameCount();
            if (f == _cardFrame) return _cards;
            _cardFrame = f;
            _cards.Clear();
            var screen = ImGui.GetMainViewport().Size;
            foreach (var name in Portraits)
            {
                var u = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                if (u == null || !u->IsVisible || u->RootNode == null || u->UldManager.NodeList == null) continue;
                for (var i = 0; i < u->UldManager.NodeListCount && _cards.Count < 24; i++)
                {
                    var n = u->UldManager.NodeList[i];
                    // things you can see: pictures (2), text (3), frames (4), and whole cards and buttons (1000 up). Not the groups that hold them
                    if (n == null || (ushort)n->Type is not (2 or 3 or 4 or >= 1000)) continue;
                    var seen = true; var s = 1f;
                    for (var p = n; p != null && seen; p = p->ParentNode) { seen = p->IsVisible() && p->Color.A > 0; s *= p->ScaleX; }
                    float w = n->Width * s, h = n->Height * s;
                    if (!seen || w < 24 || h < 12 || w > screen.X * .9f && h > screen.Y * .9f) continue;   // the last is only a dimmed screen
                    var at = Scr.At(n);
                    _cards.Add(new Vector4(at.X, at.Y, at.X + w, at.Y + h));
                }
            }
            return _cards;
        }

        /// <summary>
        /// Draws something as if it were underneath the portraits: only where no card covers it. Ordinarily it's simply drawn.
        /// The box is as much of the screen as the drawing could reach.
        /// </summary>
        public static void UnderPortraits(ImDrawListPtr dl, Vector2 min, Vector2 max, System.Action draw)
        {
            var cards = CardRects();
            if (cards.Count == 0 || !Hits(cards, min, max)) { draw(); return; }
            foreach (var (a, b) in Without(cards, min, max))
            {
                if (b.X - a.X < 1 || b.Y - a.Y < 1) continue;
                dl.PushClipRect(a, b, true);
                draw();
                dl.PopClipRect();
            }
        }

        private static List<(Vector2 Min, Vector2 Max)> Without(List<Vector4> rects, Vector2 min, Vector2 max)
        {
            var parts = new List<(Vector2 Min, Vector2 Max)> { (min, max) };
            foreach (var m in rects)
            {
                var next = new List<(Vector2 Min, Vector2 Max)>();
                foreach (var (a, b) in parts)
                {
                    var (x1, y1, x2, y2) = (System.MathF.Max(a.X, m.X), System.MathF.Max(a.Y, m.Y), System.MathF.Min(b.X, m.Z), System.MathF.Min(b.Y, m.W));
                    if (x2 <= x1 || y2 <= y1) { next.Add((a, b)); continue; }   // this menu isn't over it
                    if (y1 > a.Y) next.Add((a, new Vector2(b.X, y1)));
                    if (y2 < b.Y) next.Add((new Vector2(a.X, y2), b));
                    if (x1 > a.X) next.Add((new Vector2(a.X, y1), new Vector2(x1, y2)));
                    if (x2 < b.X) next.Add((new Vector2(x2, y1), new Vector2(b.X, y2)));
                }
                parts = next;
            }
            return parts;
        }

        private static bool Hits(List<Vector4> rects, Vector2 min, Vector2 max)
        {
            foreach (var m in rects)
                if (!(max.X < m.X || min.X > m.Z || max.Y < m.Y || min.Y > m.W)) return true;
            return false;
        }

        /// <summary>
        /// Fades what was drawn into <paramref name="dl"/> since vertex <paramref name="start"/> (and index
        /// <paramref name="idxStart"/>) where it lies under an open menu: each triangle on its own.
        /// </summary>
        public static void Apply(ImDrawListPtr dl, int start, int idxStart = -1)
        {
            var rects = MenuRects();
            if (rects.Count == 0) return;
            var v = dl.VtxBuffer.Data; var n = dl.VtxBuffer.Size;
            if (n <= start) return;

            if (idxStart < 0 || n > 65535)
            {
                // old way (no index range, or a list so big its indices are offset): the whole group if it overlaps
                var min = new Vector2(float.MaxValue); var max = new Vector2(float.MinValue);
                for (var i = start; i < n; i++) { min = Vector2.Min(min, v[i].Pos); max = Vector2.Max(max, v[i].Pos); }
                if (!Hits(rects, min, max)) return;
                for (var i = start; i < n; i++) Fade(ref v[i].Col);
                return;
            }

            var count = n - start;
            if (_mark.Length < count) _mark = new bool[count * 2];
            System.Array.Clear(_mark, 0, count);
            var idx = dl.IdxBuffer.Data; var m = dl.IdxBuffer.Size;
            var any = false;
            for (var i = idxStart; i + 2 < m; i += 3)
            {
                int a = idx[i], b = idx[i + 1], c = idx[i + 2];
                if (a < start || b < start || c < start || a >= n || b >= n || c >= n) continue;
                var pa = v[a].Pos; var pb = v[b].Pos; var pc = v[c].Pos;
                var tmin = Vector2.Min(pa, Vector2.Min(pb, pc)); var tmax = Vector2.Max(pa, Vector2.Max(pb, pc));
                if (!Hits(rects, tmin, tmax)) continue;
                _mark[a - start] = _mark[b - start] = _mark[c - start] = true;
                any = true;
            }
            if (!any) return;
            for (var i = 0; i < count; i++) if (_mark[i]) Fade(ref v[start + i].Col);
        }

        private static void Fade(ref uint c)
        {
            var a = (uint)((c >> 24) * Faded);
            c = (c & 0x00FFFFFFu) | (a << 24);
        }
    }
}
