using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>
    /// The "Playbook": the KH command menu rebuilt in the Blitzball theme, around the game's own hotbars.
    /// Every visible bar gets a slab (angled top-left, rounded right end, thick bevel edge) that only fills the
    /// margins around its slots, so icons, keybinds and cooldowns are never covered. The bar you used last is the
    /// selected slab: gold rim, glow, pointer cursor and its emblem in the right end (and, when stacked, it slides out).
    /// Optional stacking puts Hotbars 1-4 in a column at a chosen X/Y with a "PLAYBOOK" header tab.
    /// </summary>
    public sealed unsafe class HotbarHud : IDisposable
    {
        private static readonly string[] Bars =
            { "_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03", "_ActionBar04", "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09" };

        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);
        private static readonly Vector4 Gold = new(1.00f, 0.82f, 0.25f, 1f);
        private static readonly Vector4 Cyan = new(0.45f, 0.90f, 1.00f, 1f);
        private static readonly Vector4 Royal = new(0.20f, 0.40f, 1.00f, 1f);
        private static readonly Vector4 Violet = new(0.33f, 0.26f, 0.95f, 1f);

        private readonly Dictionary<int, (nint addon, short x, short y)> _original = new();
        private readonly int[] _lastPulse = new int[10];
        private readonly HotbarLock _lock = new();
        private (Vector2 c, float r) _spot;   // where the selected slab's emblem is
        private int _selected;   // 0-based bar index of the last bar you used
        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        public void Dispose() { Unstack(); ShowNative(); }

        // the game's own bar number / lock in the left margin: faded out (still clickable) so the glass slab
        // doesn't show them under our orange number
        private readonly Dictionary<nint, byte> _hidden = new();

        private void HideNative(AtkUnitBase* unit, Vector2 smin, Vector2 smax)
        {
            var m = unit->UldManager;
            for (var i = 0; i < m.NodeListCount; i++)
            {
                var n = m.NodeList[i];
                if (n == null || n == unit->RootNode) continue;
                if (n->Type != NodeType.Text && n->Type != NodeType.Image && (int)n->Type < 1000) continue;
                var sc = 1f; for (var p = n; p != null; p = p->ParentNode) sc *= p->ScaleX;
                var x0 = n->ScreenX; var x1 = x0 + n->Width * sc;
                var y0 = n->ScreenY; var y1 = y0 + n->Height * sc;
                if (n->Width == 0 || x1 > smin.X + 1 || x0 < smin.X - 40 * sc - 30) continue;   // only things left of the first slot
                if (y1 < smin.Y - 4 || y0 > smax.Y + 4) continue;
                if (!_hidden.ContainsKey((nint)n)) _hidden[(nint)n] = n->Color.A;
                n->Color.A = 0;
            }
        }

        private void ShowNative()
        {
            if (_hidden.Count == 0) return;
            // only touch nodes that still belong to a live hotbar (bars get rebuilt on logout)
            foreach (var name in Bars)
            {
                var unit = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                if (unit == null) continue;
                var m = unit->UldManager;
                for (var i = 0; i < m.NodeListCount; i++)
                    if (m.NodeList[i] != null && _hidden.TryGetValue((nint)m.NodeList[i], out var a)) m.NodeList[i]->Color.A = a;
            }
            _hidden.Clear();
        }

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text, float o = 1.2f)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(0.02f, 0.03f, 0.08f, 0.95f));
            dl.AddText(f, size, p + new Vector2(-o, 0), dark, text); dl.AddText(f, size, p + new Vector2(o, 0), dark, text);
            dl.AddText(f, size, p + new Vector2(0, -o), dark, text); dl.AddText(f, size, p + new Vector2(0, o + .4f), dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        private static float TextW(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

        private static Dalamud.Interface.Textures.ISharedImmediateTexture Tex(string file) =>
            KingdomHeartsPlugin.Tp.GetFromFile(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Command", file));

        /// <summary>Emblem for bar n (1-based): the player's own image if set, else the default for bars 1-4.</summary>
        private static Dalamud.Interface.Textures.ISharedImmediateTexture? Emblem(int n)
        {
            var custom = n switch { 1 => Cfg.Emblem1, 2 => Cfg.Emblem2, 3 => Cfg.Emblem3, 4 => Cfg.Emblem4, _ => "" };
            if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return KingdomHeartsPlugin.Tp.GetFromFile(custom);
            return n is >= 1 and <= 4 ? Tex($"emblem_{n}.png") : null;
        }

        private static bool SlotBounds(AtkUnitBase* unit, out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue); max = new Vector2(float.MinValue);
            var bar = (AddonActionBarBase*)unit;
            var count = Math.Min(bar->ActionBarSlotVector.Count, 16);
            var any = false;
            for (var i = 0; i < count; i++)
            {
                var slot = bar->ActionBarSlotVector[i];
                if (slot.ComponentDragDrop == null) continue;
                var n = (AtkResNode*)slot.ComponentDragDrop->OwnerNode;
                if (n == null || !n->IsVisible()) continue;
                var sc = 1f; for (var p = n; p != null; p = p->ParentNode) sc *= p->ScaleX;
                var a = new Vector2(n->ScreenX, n->ScreenY); var b = a + new Vector2(n->Width * sc, n->Height * sc);
                min = Vector2.Min(min, a); max = Vector2.Max(max, b); any = true;
            }
            return any && max.X > min.X;
        }

        public void Draw()
        {
            var cfg = Cfg;
            TrackSelection();
            UpdateStacking(cfg);
            if (!cfg.HotbarRails) { ShowNative(); return; }
            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var dl = ImGui.GetBackgroundDrawList();
            var drawn = new List<(int n, Vector2 min, Vector2 max, float s)>();
            for (var n = 0; n < Bars.Length; n++)
            {
                var unit = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(Bars[n], 1).Address;
                if (unit == null || !unit->IsVisible || unit->RootNode == null) continue;
                if (!SlotBounds(unit, out var min, out var max)) continue;
                HideNative(unit, min, max);
                var s = MathF.Max(.6f, unit->Scale) * Math.Clamp(cfg.HotbarRailScale, .6f, 1.6f);
                drawn.Add((n, min, max, s));
            }
            _spot = default;

            // header tab on the top slab (the stack's first bar, or Hotbar 1 when not stacked)
            var head = cfg.HotbarStack ? drawn.Where(d => d.n < 4).OrderBy(d => d.min.Y).FirstOrDefault() : drawn.FirstOrDefault(d => d.n == 0);
            var header = head.max.X > head.min.X && cfg.HotbarHeader;
            var tab = header ? DragHeader(cfg, head.min, head.s) : default;

            // everywhere except under an open menu or tooltip, so those can be read
            var screen = ImGui.GetMainViewport();
            foreach (var (a, b) in OverlayYield.ClearRegions(screen.Pos, screen.Pos + screen.Size))
            {
                dl.PushClipRect(a, b, true);
                foreach (var d in drawn) Slab(dl, d.n, d.min, d.max, d.s, d.n == _selected);
                if (header) Header(dl, tab, head.s);
                dl.PopClipRect();
            }
            if (_spot.r > 0)   // over the emblem: point at it for the hotbar lock
            {
                int start = dl.VtxBuffer.Size, istart = dl.IdxBuffer.Size;
                _lock.Draw(dl, _spot.c, _spot.r);
                OverlayYield.Apply(dl, start, istart);
            }
        }

        private void TrackSelection()
        {
            for (var n = 0; n < Bars.Length; n++)
            {
                var unit = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(Bars[n], 1).Address;
                if (unit == null || !unit->IsVisible) continue;
                var pulse = ((AddonActionBarBase*)unit)->CurrentPulsingSlots;
                if (pulse != 0 && pulse != _lastPulse[n]) _selected = n;   // using an ability on this bar selects it
                _lastPulse[n] = pulse;
            }
        }

        // slab outline: angled top-left corner, rounded right end
        private static List<Vector2> Shape(Vector2 min, Vector2 max, float cut, float rr)
        {
            var pts = new List<Vector2> { new(min.X + cut, min.Y) };
            for (var i = 0; i <= 8; i++) { var a = -MathF.PI / 2 + i * (MathF.PI / 2) / 8; pts.Add(new Vector2(max.X - rr + MathF.Cos(a) * rr, min.Y + rr + MathF.Sin(a) * rr)); }
            for (var i = 0; i <= 8; i++) { var a = i * (MathF.PI / 2) / 8; pts.Add(new Vector2(max.X - rr + MathF.Cos(a) * rr, max.Y - rr + MathF.Sin(a) * rr)); }
            pts.Add(new Vector2(min.X, max.Y)); pts.Add(new Vector2(min.X, min.Y + cut));
            return pts;
        }

        private static void Poly(ImDrawListPtr dl, List<Vector2> pts, uint col)
        {
            foreach (var p in pts) dl.PathLineTo(p);
            dl.PathFillConvex(col);
        }

        private static void Stroke(ImDrawListPtr dl, List<Vector2> pts, uint col, float t)
        {
            foreach (var p in pts) dl.PathLineTo(p);
            dl.PathStroke(col, ImDrawFlags.Closed, t);
        }

        private void Slab(ImDrawListPtr dl, int n, Vector2 smin, Vector2 smax, float s, bool sel)
        {
            var padL = 24f * s; var padR = 34f * s; var pad = 5f * s;
            var min = new Vector2(smin.X - padL, smin.Y - pad); var max = new Vector2(smax.X + padR, smax.Y + pad);
            var h = max.Y - min.Y; var cut = 10f * s; var rr = MathF.Min(h / 2f, 22f * s);
            var shape = Shape(min, max, cut, rr);


            // body: drawn four times, clipped to the margins, so the slot area is never painted
            // Blitzball aqua glass: see-through cyan/blue, brighter and more solid when selected
            var top = sel ? new Vector4(.55f, .88f, 1f, .80f) : new Vector4(.35f, .75f, 1f, .42f);
            var mid = sel ? new Vector4(.12f, .40f, .90f, .82f) : new Vector4(.04f, .22f, .52f, .58f);
            var hole0 = smin - new Vector2(1); var hole1 = smax + new Vector2(1);
            var clips = new[]
            {
                (min - new Vector2(10), new Vector2(max.X + 10, hole0.Y)),           // above the slots
                (new Vector2(min.X - 10, hole1.Y), max + new Vector2(10)),           // below
                (new Vector2(min.X - 10, hole0.Y), new Vector2(hole0.X, hole1.Y)),  // left end
                (new Vector2(hole1.X, hole0.Y), new Vector2(max.X + 10, hole1.Y)),  // right end
            };
            foreach (var (c0, c1) in clips)
            {
                dl.PushClipRect(c0, c1, true);
                if (sel)   // soft cyan glow (margins only, never over the icons)
                {
                    Poly(dl, Shape(min - new Vector2(6 * s), max + new Vector2(6 * s), cut + 6 * s, rr + 6 * s), U(Cyan, .08f));
                    Poly(dl, Shape(min - new Vector2(3 * s), max + new Vector2(3 * s), cut + 3 * s, rr + 3 * s), U(Cyan, .16f));
                }
                Poly(dl, Shape(min + new Vector2(3, 4), max + new Vector2(3, 4), cut, rr), U(new Vector4(0, 0, 0, .4f)));   // drop shadow
                Poly(dl, shape, U(mid));
                // top sheen (upper half), bevel-ish
                dl.PushClipRect(c0, new Vector2(c1.X, MathF.Min(c1.Y, min.Y + h * .5f)), true);
                Poly(dl, shape, U(top, .55f));
                dl.PopClipRect();
                dl.PopClipRect();
            }

            // thick bevel edge (royal / gold when selected) + inner light line
            Stroke(dl, shape, U(sel ? new Vector4(.88f, .99f, 1f, 1f) : new Vector4(.40f, .82f, 1f, .95f)), (sel ? 3f : 2.4f) * s);   // glowing cyan edge, white-cyan when selected
            Stroke(dl, Shape(min + new Vector2(2.5f * s), max - new Vector2(2.5f * s), cut - 1, MathF.Max(2, rr - 2.5f * s)), U(new Vector4(1, 1, 1, sel ? .35f : .18f)), 1f);
            // window line around the slots
            dl.AddRect(hole0 - new Vector2(1), hole1 + new Vector2(1), U(Cyan, sel ? .45f : .22f), 0, ImDrawFlags.None, 1f);
            // violet rule along the bottom margin
            dl.AddRectFilled(new Vector2(min.X + cut + 2 * s, max.Y - 5 * s), new Vector2(max.X - rr, max.Y - 2.5f * s), U(Violet));

            // bar number in the left end (orange, like the team strips)
            var label = n == 9 ? "0" : (n + 1).ToString();
            var fs = MathF.Min(17f * s, h * .6f);
            Outlined(dl, new Vector2(min.X + padL * .45f - TextW(label, fs) / 2f, (min.Y + max.Y) / 2f - fs / 2f), fs, Num, label);

            if (!sel) return;
            // pointer cursor to the left (gold, KH-style)
            var cy = (min.Y + max.Y) / 2f; var cx = min.X - 8f * s;
            var ch = MathF.Min(13f * s, h * .35f);
            dl.AddTriangleFilled(new Vector2(cx - 18f * s, cy - ch), new Vector2(cx, cy), new Vector2(cx - 18f * s, cy + ch), U(new Vector4(.30f, .18f, 0, .9f)));
            dl.AddTriangleFilled(new Vector2(cx - 17f * s, cy - ch + 1.5f), new Vector2(cx - 1.5f, cy), new Vector2(cx - 17f * s, cy + ch - 1.5f), U(Gold));
            dl.AddTriangleFilled(new Vector2(cx - 17f * s, cy - ch + 1.5f), new Vector2(cx - 1.5f, cy), new Vector2(cx - 17f * s, cy), U(new Vector4(1f, .95f, .72f, 1f)));
            // emblem in the right end
            var em = Emblem(n + 1);
            var r = MathF.Min(padR * .48f, h * .36f);
            var c = new Vector2(max.X - padR * .5f - 2 * s, cy);
            if (em != null) dl.AddImage(em.GetWrapOrEmpty().Handle, c - new Vector2(r), c + new Vector2(r), Vector2.Zero, Vector2.One, U(Vector4.One, _lock.EmblemAlpha));
            _spot = (c, r);
        }

        private const float HeaderW = 190f, HeaderH = 26f;
        private bool _dragging;

        /// <summary>
        /// Where the header tab goes: above the top slab, plus however far it's been dragged. Unlocked, a see-through
        /// window over it takes the click, so dragging it doesn't turn the camera.
        /// </summary>
        private Vector2 DragHeader(Settings cfg, Vector2 slotMin, float s)
        {
            var size = new Vector2(HeaderW, HeaderH) * s;
            var home = new Vector2(slotMin.X - 20f * s, slotMin.Y - 9f * s - size.Y);
            var vp = ImGui.GetMainViewport();
            var (low, high) = (vp.Pos, Vector2.Max(vp.Pos, vp.Pos + vp.Size - size));
            // always on screen, so it can't be lost
            Vector2 Spot() => Vector2.Clamp(home + new Vector2(cfg.HotbarHeaderX, cfg.HotbarHeaderY), low, high);
            if (cfg.HotbarHeaderLocked)
            {
                if (_dragging) { _dragging = false; cfg.Save(); }
                return Spot();
            }

            var at = Spot();
            ImGui.SetNextWindowPos(at);
            ImGui.SetNextWindowSize(size);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            if (ImGui.Begin("##BlitzPlaybookTab", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
                                                   ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove))
            {
                ImGui.SetCursorPos(Vector2.Zero);
                ImGui.InvisibleButton("##tab", size);
                var held = ImGui.IsItemActive();
                if (held || ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
                if (held)
                {
                    var moved = ImGui.GetIO().MouseDelta;
                    if (moved != Vector2.Zero)
                    {
                        var to = at + moved - home;
                        cfg.HotbarHeaderX = to.X; cfg.HotbarHeaderY = to.Y;
                        _dragging = true;
                    }
                }
                else if (_dragging) { _dragging = false; cfg.Save(); }
            }
            ImGui.End();
            ImGui.PopStyleVar(2);
            return Spot();
        }

        /// <summary>Header tab: the Blitzball violet bevel plate with the KH header-tab silhouette and an italic gold title.</summary>
        private static void Header(ImDrawListPtr dl, Vector2 at, float s)
        {
            var x = at.X; var y = at.Y; var w = HeaderW * s; var hh = HeaderH * s;
            var p0 = new Vector2(x, y); var p1 = new Vector2(x + w, y); var p2 = new Vector2(x + w - 14 * s, y + hh); var p3 = new Vector2(x, y + hh);
            dl.AddQuadFilled(p0 + new Vector2(2, 3), p1 + new Vector2(2, 3), p2 + new Vector2(2, 3), p3 + new Vector2(2, 3), U(new Vector4(0, 0, 0, .4f)));
            dl.AddQuadFilled(p0, p1, p2, p3, U(new Vector4(.30f, .22f, .68f, 1f)));
            dl.AddQuadFilled(p0, p1, (p1 + p2) / 2f, (p0 + p3) / 2f, U(new Vector4(.48f, .38f, .90f, .8f)));   // lighter top half
            dl.AddQuad(p0, p1, p2, p3, U(new Vector4(.88f, .84f, 1f, .95f)), 1.4f);
            for (var i = 0; i < 3; i++)
            {
                var xx = x + w - 48 * s + i * 11 * s;
                dl.AddQuadFilled(new Vector2(xx, y + hh - 3 * s), new Vector2(xx + 9 * s, y + 3 * s), new Vector2(xx + 14 * s, y + 3 * s), new Vector2(xx + 5 * s, y + hh - 3 * s), U(Gold, .35f + .2f * i));
            }
            var title = Tex("header_title.png").GetWrapOrEmpty();
            var th = hh * .72f; var tw = th * 272f / 37f;
            dl.AddImage(title.Handle, new Vector2(x + 10 * s, y + (hh - th) / 2f), new Vector2(x + 10 * s + tw, y + (hh + th) / 2f), Vector2.Zero, Vector2.One, 0xffffffff);
        }

        // ------------------------------------------------------------------ optional stacking (selected bar slides out)

        private void UpdateStacking(Settings cfg)
        {
            if (!cfg.HotbarStack) { Unstack(); return; }
            var cursor = cfg.HotbarStackY;   // top edge of the next slab
            for (var n = 0; n < 4; n++)
            {
                var addon = KingdomHeartsPlugin.Gui.GetAddonByName(Bars[n], 1);
                if (addon.IsNull || !addon.IsVisible) continue;
                var unit = (AtkUnitBase*)addon.Address;
                if (((AddonActionBarBase*)unit)->DragDropInProgress) return;   // never move a bar mid-drag
                if (!_original.TryGetValue(n, out var o) || o.addon != addon.Address) _original[n] = (addon.Address, unit->X, unit->Y);
                var slide = n == _selected ? cfg.HotbarSlide : 0f;
                // stack by the slabs themselves (slots + padding), not the game window's height, so a 0 px gap means touching slabs
                var s = MathF.Max(.6f, unit->Scale) * Math.Clamp(cfg.HotbarRailScale, .6f, 1.6f);
                var pad = 5f * s;
                float y, next;
                if (unit->RootNode != null && SlotBounds(unit, out var mn, out var mx))
                {
                    var offTop = mn.Y - unit->RootNode->ScreenY; var offBottom = mx.Y - unit->RootNode->ScreenY;
                    y = cursor + pad - offTop;
                    next = y + offBottom + pad + cfg.HotbarStackGap;
                }
                else
                {
                    y = cursor;
                    next = cursor + (unit->RootNode != null ? unit->RootNode->Height * unit->Scale : 60f) + cfg.HotbarStackGap;
                }
                var tx = (short)MathF.Round(cfg.HotbarStackX + slide); var ty = (short)MathF.Round(y);
                if (unit->X != tx || unit->Y != ty) unit->SetPosition(tx, ty);
                cursor = next;
            }
        }

        private void Unstack()
        {
            foreach (var (n, o) in _original)
            {
                var addon = KingdomHeartsPlugin.Gui.GetAddonByName(Bars[n], 1);
                if (addon.IsNull || addon.Address != o.addon) continue;
                ((AtkUnitBase*)addon.Address)->SetPosition(o.x, o.y);
            }
            _original.Clear();
        }
    }
}
