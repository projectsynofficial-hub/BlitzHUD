using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The grid on the Final Fantasy X maps, one of these per map window. It's drawn here rather than painted into the
    /// map picture, so its squares stay one size at every zoom: thin lines, four squares across the minimap, as in that
    /// game. It moves along with the ground as you walk, and zooming leaves it where it is.
    /// Icons, names and windows on top of the map are left clear, so the lines look like they run underneath.
    /// </summary>
    internal sealed unsafe class MapGrid
    {
        internal readonly record struct Cover(Vector2 Min, Vector2 Max, bool Round);

        private Vector2 _min, _max;       // the visible part of the map on screen
        private bool _circle;             // the game's own round minimap
        private float _step, _turn, _alpha = 1f;
        private Vector2 _slide;           // how far the lines have moved, always less than one square
        private Vector3? _was;
        private (float U, float V, float K, ushort W, ushort H)? _view;   // what part of the map picture the big map showed last

        private long _at;
        private nint _window;
        private readonly List<Cover> _covers = new();

        /// <summary>How big the minimap shows one step in the world.</summary>
        public float PerStep;

        public void Off() { PerStep = 0f; _at = 0; _was = null; _view = null; _watch.Clear(); }

        /// <summary>The part of the screen where this map is showing.</summary>
        public (Vector2 Min, Vector2 Max)? Area => Environment.TickCount64 - _at > 100 ? null : (_min, _max);

        /// <summary>The minimap, before it draws. <paramref name="inner"/>: how much of the picture's box the frame leaves showing.</summary>
        public void Mini(AddonNaviMap* nav, float turn, bool round, float inner, float sizeFactor, List<Cover> covers)
        {
            var a = (AtkUnitBase*)nav;
            var box = (AtkResNode*)nav->Mask;
            if (box == null || box->Width < 100) box = (AtkResNode*)nav->MapBase;
            if (box == null || a->RootNode == null) { Off(); return; }
            var s = Scale(box, a);
            var size = new Vector2(box->Width, box->Height) * s;
            var mid = new Vector2(box->ScreenX, box->ScreenY) + size / 2f;
            Take(a, mid - size * inner / 2f, mid + size * inner / 2f, covers);
            _circle = round; _turn = turn; _step = (_max.X - _min.X) / 4f;

            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null) { _was = null; return; }
            // you stay in the middle and the ground moves under you, by the game's own zoom
            var map = (Atk2DMap*)&nav->NaviMap;
            var zoom = map->MarkerPositionScaling is > 0.02f and < 50f ? map->MarkerPositionScaling : 1f;
            var k = zoom * a->RootNode->ScaleX;
            if (_was is { } was) Slide(Walked(me.Position - was, sizeFactor, k * _ratio));
            _was = me.Position;
            PerStep = sizeFactor / 100f * k * _ratio;
            Watch(nav, me.Position, sizeFactor, k, mid, size.X * 0.35f);
        }

        private readonly record struct Seen(uint Icon, Vector2 At, Vector3 Me, float K, float Turn);
        private readonly Dictionary<nint, Seen> _watch = new();
        private readonly List<float> _ratios = new();
        private float _ratio = 1f;        // how far things on the map really move for how far they're expected to
        private float _kWas;

        /// <summary>
        /// Checks the grid's speed against the map's own icons: things that stand still in the world show exactly how far
        /// the ground has moved. (Only ones well inside the map: the game slides the rest along its edge.)
        /// </summary>
        private void Watch(AddonNaviMap* nav, Vector3 me, float sizeFactor, float k, Vector2 mid, float within)
        {
            if (MathF.Abs(k - _kWas) > 0.001f) { _watch.Clear(); _ratios.Clear(); _kWas = k; }
            foreach (ref var m in nav->NaviMap.NaviMapMarkers)
            {
                var n = (AtkResNode*)m.ComponentNode;
                if (n == null) continue;
                if (m.IconId == 0 || !n->IsVisible()) { _watch.Remove((nint)n); continue; }
                var up = n->ParentNode != null ? Scale(n->ParentNode, (AtkUnitBase*)nav) : ((AtkUnitBase*)nav)->RootNode->ScaleX;
                var at = new Vector2(n->X, n->Y) * up;
                var off = new Vector2(n->ScreenX, n->ScreenY) - mid;
                if (MathF.Abs(off.X) > within || MathF.Abs(off.Y) > within) { _watch.Remove((nint)n); continue; }
                if (!_watch.TryGetValue((nint)n, out var w) || w.Icon != m.IconId || w.Turn != _turn) { _watch[(nint)n] = new Seen(m.IconId, at, me, k, _turn); continue; }
                var (sin, cos) = MathF.SinCos(_turn);
                var by = Walked(me - w.Me, sizeFactor, k);
                by = new Vector2(by.X * cos - by.Y * sin, by.X * sin + by.Y * cos);
                if (by.Length() < 10f) continue;
                var moved = at - w.At;
                var r = Vector2.Dot(moved, by) / by.LengthSquared();
                if (r is > 0.1f and < 8f && (moved - by * r).Length() < 1.5f + by.Length() * r * 0.05f)
                {
                    _ratios.Add(r);
                    if (_ratios.Count > 15) _ratios.RemoveAt(0);
                }
                _watch[(nint)n] = new Seen(m.IconId, at, me, k, _turn);
            }
            if (_ratios.Count < 4) return;
            var sorted = new List<float>(_ratios); sorted.Sort();
            var middle = sorted[sorted.Count / 2];
            if (MathF.Abs(middle - 1f) < 0.04f) middle = 1f;
            if (MathF.Abs(middle - _ratio) < 0.03f) return;
            _ratio = middle;
            Log($"the ground moves {middle:F3} times what was worked out (zoom {((Atk2DMap*)&nav->NaviMap)->MarkerPositionScaling:F3}, map size {sizeFactor:F0}, window {((AtkUnitBase*)nav)->RootNode->ScaleX:F3})");
        }

        private static int _logged;
        private static void Log(string s)
        {
            if (_logged++ > 60) return;
            try { File.AppendAllText(Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour", "grid-log.txt"), $"{DateTime.Now:HH:mm:ss}  {s}\n"); } catch { /* only a log */ }
        }

        /// <summary>How far the map moves on screen for a walk of this much.</summary>
        internal static Vector2 Walked(Vector3 by, float sizeFactor, float perPixel) => new Vector2(-by.X, -by.Z) * (sizeFactor / 100f) * perPixel;

        /// <summary>The big map, before it draws.</summary>
        public void Big(AddonAreaMap* map, AtkImageNode* picture, List<Cover> covers)
        {
            var a = (AtkUnitBase*)map;
            var comp = map->ComponentMap;
            var box = comp == null ? null : (AtkResNode*)((AtkComponentBase*)comp)->OwnerNode;
            if (box == null || a->RootNode == null || box->Width < 100) { Off(); return; }
            var s = Scale(box, a);
            var min = new Vector2(box->ScreenX, box->ScreenY);
            Take(a, min, min + new Vector2(box->Width, box->Height) * s, covers);
            _circle = false; _turn = 0f; _step = MathF.Max(36f, (_max.X - _min.X) / 14f);

            // the game scrolls by showing another part of the picture: the grid moves by exactly as much
            if (picture == null || picture->PartsList == null || picture->PartId >= picture->PartsList->PartCount) { _view = null; return; }
            var p = picture->PartsList->Parts[picture->PartId]; var n = (AtkResNode*)picture;
            if (p.Width == 0) { _view = null; return; }
            var k = n->Width / (float)p.Width * n->ScaleX * s;
            if (_view is { } was && was.W == p.Width && was.H == p.Height && MathF.Abs(was.K - k) < 0.0001f)
                Slide(new Vector2(was.U - (p.U - n->X / k * s), was.V - (p.V - n->Y / k * s)) * k);
            _view = (p.U - n->X / k * s, p.V - n->Y / k * s, k, p.Width, p.Height);
        }

        private void Take(AtkUnitBase* a, Vector2 min, Vector2 max, List<Cover> covers)
        {
            _window = (nint)a; _min = min; _max = max;
            _alpha = a->RootNode->Color.A / 255f;
            _covers.Clear(); _covers.AddRange(covers);
            _at = Environment.TickCount64;
        }

        private void Slide(Vector2 by)
        {
            if (_step < 1f || !float.IsFinite(by.X) || !float.IsFinite(by.Y)) return;
            _slide += by;
            _slide = new Vector2(_slide.X - MathF.Floor(_slide.X / _step) * _step, _slide.Y - MathF.Floor(_slide.Y / _step) * _step);
        }

        private static float Scale(AtkResNode* n, AtkUnitBase* a)
        {
            var s = 1f; var root = false;
            for (var p = n; p != null; p = p->ParentNode) { s *= p->ScaleX; root |= p == a->RootNode; }
            return root ? s : s * a->RootNode->ScaleX;
        }

        public void Draw()
        {
            if (Environment.TickCount64 - _at > 100 || _step < 8f || KingdomHeartsPlugin.Gui.GameUiHidden) return;
            var dl = ImGui.GetBackgroundDrawList();
            var col = ImGui.GetColorU32(new Vector4(80 / 255f, 138 / 255f, 124 / 255f, 0.62f * _alpha));
            var over = new List<Cover>(_covers);
            Windows((AtkUnitBase*)_window, over);
            var thick = MathF.Max(1f, _step / 44f);
            foreach (var clear in OverlayYield.ClearRegions(_min, _max))
            {
                // (each piece of the map that no menu is over)
                foreach (var (p, q) in Lines(_min, _max, _circle, _step, _turn, _slide, over))
                    if (Clip(p, q, clear.Min, clear.Max) is { } l) dl.AddLine(l.P, l.Q, col, thick);
            }
        }

        /// <summary>Windows that lie over the map: the lines stop at their edges.</summary>
        private static void Windows(AtkUnitBase* map, List<Cover> over)
        {
            var m = (AtkUnitManager*)RaptureAtkUnitManager.Instance();
            if (m == null) return;
            var all = &m->AllLoadedUnitsList;
            for (var i = 0; i < all->Count && i < all->Entries.Length; i++)
            {
                var u = all->Entries[i].Value;
                if (u == null || u == map || !u->IsVisible || u->WindowNode == null || u->RootNode == null || !u->RootNode->IsVisible()) continue;
                if (u->DepthLayer < map->DepthLayer || (u->DepthLayer == map->DepthLayer && u->DrawOrderIndex <= map->DrawOrderIndex)) continue;   // behind it
                var n = (AtkResNode*)u->WindowNode;
                var min = new Vector2(n->ScreenX, n->ScreenY);
                over.Add(new Cover(min, min + new Vector2(n->Width, n->Height) * Scale(n, u), false));
            }
        }

        /// <summary>The lines, in pieces: inside the map, and stopping at everything that covers it.</summary>
        internal static List<(Vector2 P, Vector2 Q)> Lines(Vector2 min, Vector2 max, bool circle, float step, float turn, Vector2 slide, List<Cover> covers)
        {
            var list = new List<(Vector2, Vector2)>();
            var mid = (min + max) / 2f; var reach = (max - min).Length() / 2f + 1f;
            var (sin, cos) = MathF.SinCos(turn);
            var ax = new Vector2(cos, sin); var ay = new Vector2(-sin, cos);   // the map's east and south on screen
            // (sliding is kept in the map's own directions, so a turning minimap turns the whole grid around you)
            for (var way = 0; way < 2; way++)
            {
                var along = way == 0 ? ay : ax; var across = way == 0 ? ax : ay;
                var from = way == 0 ? slide.X : slide.Y;
                for (var k = (int)MathF.Ceiling((-reach - from) / step); k * step + from <= reach; k++)
                {
                    var c = mid + across * (k * step + from);
                    var (a, b) = circle ? Chord(c, along, mid, MathF.Min(max.X - min.X, max.Y - min.Y) / 2f) : Slab(c, along, min, max);
                    if (b <= a) continue;
                    var parts = new List<(float A, float B)> { (a, b) };
                    foreach (var o in covers)
                    {
                        var (x, y) = o.Round ? Chord(c, along, (o.Min + o.Max) / 2f, (o.Max.X - o.Min.X) / 2f) : Slab(c, along, o.Min, o.Max);
                        if (y <= x) continue;
                        for (var i = parts.Count - 1; i >= 0; i--)
                        {
                            var p = parts[i];
                            if (y <= p.A || x >= p.B) continue;
                            parts.RemoveAt(i);
                            if (x > p.A) parts.Add((p.A, x));
                            if (y < p.B) parts.Add((y, p.B));
                        }
                    }
                    foreach (var p in parts) if (p.B - p.A > 1f) list.Add((c + along * p.A, c + along * p.B));
                }
            }
            return list;
        }

        /// <summary>Where along a line it's inside a circle.</summary>
        private static (float, float) Chord(Vector2 c, Vector2 dir, Vector2 mid, float r)
        {
            var t = Vector2.Dot(mid - c, dir); var d = (mid - (c + dir * t)).LengthSquared();
            if (d >= r * r) return (0f, 0f);
            var h = MathF.Sqrt(r * r - d);
            return (t - h, t + h);
        }

        /// <summary>Where along a line it's inside a box.</summary>
        private static (float, float) Slab(Vector2 c, Vector2 dir, Vector2 min, Vector2 max)
        {
            float a = -1e6f, b = 1e6f;
            for (var i = 0; i < 2; i++)
            {
                var (p, d, lo, hi) = i == 0 ? (c.X, dir.X, min.X, max.X) : (c.Y, dir.Y, min.Y, max.Y);
                if (MathF.Abs(d) < 1e-5f) { if (p < lo || p > hi) return (0f, 0f); continue; }
                var (x, y) = ((lo - p) / d, (hi - p) / d);
                a = MathF.Max(a, MathF.Min(x, y)); b = MathF.Min(b, MathF.Max(x, y));
            }
            return (a, b);
        }

        private static (Vector2 P, Vector2 Q)? Clip(Vector2 p, Vector2 q, Vector2 min, Vector2 max)
        {
            var len = Vector2.Distance(p, q); if (len < 0.01f) return null;
            var dir = (q - p) / len; var (a, b) = Slab(p, dir, min, max);
            a = MathF.Max(a, 0f); b = MathF.Min(b, len);
            return b > a ? (p + dir * a, p + dir * b) : null;
        }
    }
}
