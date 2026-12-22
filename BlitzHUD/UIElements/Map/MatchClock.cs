using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The minimap read like the Blitzball radar: under it a "score" strip where the day and night are the two halves. Sun emblem (left) and moon emblem (right) sit where
    /// the team crests go; the half in play is lit, and a sphere travels between them as the half runs
    /// (sun -> moon by day, moon -> sun by night), with the time left until dusk/dawn.
    /// </summary>
    public sealed unsafe class MatchClock : IDisposable
    {
        private AtkTextNode* _coords;
        private nint _coordsAddon;   // the game's "X: 12.6 Y: 13.4" text under the map (hidden; we redraw it beside the strip)

        public MatchClock()
        {
            // the map's own animation re-shows its weather icon every frame, so hide it again right before the map draws
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PreDraw, "_NaviMap", OnMapPreDraw);
        }

        private void OnMapPreDraw(AddonEvent type, AddonArgs args)
        {
            if (!KingdomHeartsPlugin.Ui.Configuration.MapWeather || args.Addon.Address != _wxAddon) return;
            foreach (var p in _weatherNodes)
            {
                var n = (AtkResNode*)p;
                n->Color.A = 0;
                n->NodeFlags &= ~NodeFlags.Visible;
            }
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PreDraw, "_NaviMap", OnMapPreDraw);
            var a = KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            if (_coords != null && a != 0) _coords->AtkResNode.Color.A = 255;
            _coords = null;
            RestoreWeather();
        }

        /// <summary>Finds the coordinates text in the minimap addon (searches its components too).</summary>
        private static AtkTextNode* FindCoords(AtkUldManager* m, int depth = 0)
        {
            if (m == null || m->NodeList == null || depth > 3) return null;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null) continue;
                if (n->Type == NodeType.Text)
                {
                    var t = Dalamud.Memory.MemoryHelper.ReadSeString(&((AtkTextNode*)n)->NodeText).TextValue;
                    if (System.Text.RegularExpressions.Regex.IsMatch(t, @"X\s*:\s*[\d.]+")) return (AtkTextNode*)n;
                }
                else if ((ushort)n->Type >= 1000)
                {
                    var comp = ((AtkComponentNode*)n)->Component;
                    if (comp != null) { var r = FindCoords(&comp->UldManager, depth + 1); if (r != null) return r; }
                }
            }
            return null;
        }
        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);         // orange digits
        private static readonly Vector4 Violet = new(0.33f, 0.26f, 0.95f, 1f);      // underline
        private static readonly Vector4 Strip = new(0.04f, 0.07f, 0.16f, 0.72f);    // dark translucent strip
        private static readonly Vector4 Steel = new(0.62f, 0.74f, 0.88f, 1f);

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text, float o = 1.1f)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(0.02f, 0.03f, 0.08f, 0.95f));
            dl.AddText(f, size, p + new Vector2(-o, 0), dark, text); dl.AddText(f, size, p + new Vector2(o, 0), dark, text);
            dl.AddText(f, size, p + new Vector2(0, -o), dark, text); dl.AddText(f, size, p + new Vector2(0, o + .4f), dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        private static float TextW(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

        private static void StripAt(ImDrawListPtr dl, Vector2 min, Vector2 max)
        {
            var h = max.Y - min.Y;
            dl.AddRectFilled(min, max, U(Strip), h * .5f, ImDrawFlags.RoundCornersAll);                              // rounded at both ends
            dl.AddRectFilled(new Vector2(min.X + h * .3f, max.Y - 3f), new Vector2(max.X - h * .3f, max.Y), U(Violet), 1.5f);   // violet underline, inset both ends
        }

        /// <summary>The square frame as last drawn (screen pixels), so the minimap's resize grip can sit on its corner.</summary>
        public static Vector2 FrameMin, FrameMax;
        public static long FrameAt;

        public void Draw()
        {
            var cfg = Cfg;
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            if (!cfg.MatchClockEnabled) { Dispose(); return; }
            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;
            if (a == null || !a->IsVisible || a->RootNode == null) return;

            if (_coordsAddon != (nint)a) { _coords = null; _coordsAddon = (nint)a; }   // map window rebuilt: forget old pointers
            var coords = FindCoords(&a->UldManager);
            if (_coords != null && _coords != coords) _coords->AtkResNode.Color.A = 255;
            _coords = coords;
            var coordText = "";
            float? under = null;
            if (coords != null)
            {
                coordText = Dalamud.Memory.MemoryHelper.ReadSeString(&coords->NodeText).TextValue;
                under = coords->AtkResNode.ScreenY;            // the coordinates line sits right under the map
                coords->AtkResNode.Color.A = cfg.MatchClockCoords ? (byte)0 : (byte)255;
            }

            var root = a->RootNode;
            var sc = a->Scale;
            var mapMin = new Vector2(root->ScreenX, root->ScreenY);
            var mapW = root->Width * sc; var mapH = root->Height * sc;
            var s = Math.Clamp(cfg.MatchClockScale, .6f, 1.8f) * MathF.Max(.8f, sc);
            var w = mapW * Math.Clamp(cfg.MapFrameRatio, .6f, 1f);   // same width as the square frame, centred under it
            var x0 = mapMin.X + (mapW - w) / 2f + cfg.MatchClockX;
            var y0 = (cfg.MatchClockCoords && under.HasValue ? under.Value : mapMin.Y + mapH + 2f) + cfg.MatchClockY;   // attached under the map
            var dl = ImGui.GetBackgroundDrawList();

            // ---- Eorzea time
            var etMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 3600L / 175L;
            var etMin = (int)(etMs / 60000L % 1440L);
            var hh = etMin / 60; var mm = etMin % 60;
            var day = hh >= 6 && hh < 18;
            var halfStart = day ? 6 * 60 : 18 * 60;
            var into = ((etMin - halfStart) % 1440 + 1440) % 1440;       // minutes into this half (0..720)
            var f = Math.Clamp(into / 720f, 0f, 1f);
            var left = 720 - into;

            // ---- halves strip: sun crest | track with the ball | moon crest
            var y1 = y0;   // directly under the minimap (the Clock widget already shows the time)
            var h2 = 26f * s;
            var b0 = new Vector2(x0, y1); var b1 = new Vector2(x0 + w, y1 + h2);
            StripAt(dl, b0, b1);
            var er = h2 * .42f;
            var sunC = new Vector2(x0 + h2 * .55f + er * .3f, y1 + h2 / 2f - 1.5f * s);
            var moonC = new Vector2(x0 + w - er - 6f * s, sunC.Y);
            Sun(dl, sunC, er, day ? 1f : .35f);
            Moon(dl, moonC, er, day ? .35f : 1f);

            // track + travelling sphere (sun -> moon by day, moon -> sun by night)
            var tx0 = sunC.X + er + 6f * s; var tx1 = moonC.X - er - 6f * s;
            var ty = sunC.Y + er * .55f;
            dl.AddLine(new Vector2(tx0, ty), new Vector2(tx1, ty), U(Steel, .35f), 1.2f);
            for (var i = 1; i < 4; i++) { var tx = tx0 + (tx1 - tx0) * i / 4f; dl.AddLine(new Vector2(tx, ty - 2.5f * s), new Vector2(tx, ty + 2.5f * s), U(Steel, .45f), 1f); }
            var bx = day ? tx0 + (tx1 - tx0) * f : tx1 - (tx1 - tx0) * f;
            var br = 4.2f * s;
            dl.AddCircleFilled(new Vector2(bx, ty), br + 2.5f, U(new Vector4(.55f, .88f, 1f, .25f)), 14);
            dl.AddCircleFilled(new Vector2(bx, ty), br, U(new Vector4(.10f, .45f, .95f, 1f)), 14);
            dl.AddCircleFilled(new Vector2(bx - br * .3f, ty - br * .3f), br * .45f, U(new Vector4(.9f, .97f, 1f, .95f)), 10);
            dl.AddCircle(new Vector2(bx, ty), br, U(new Vector4(1f, .82f, .25f, .9f)), 14, 1f);

            // side modules, flush against the square frame (the game's map window is wider than the frame itself)
            var frameW = mapW * Math.Clamp(cfg.MapFrameRatio, .6f, 1f);
            var frameCx = mapMin.X + mapW / 2f;
            var mapL = frameCx - frameW / 2f; var mapR = frameCx + frameW / 2f;
            var frameBottom = y1; var frameTop = y1 - frameW;
            FrameMin = new Vector2(mapL, frameTop); FrameMax = new Vector2(mapR, frameBottom); FrameAt = Environment.TickCount64;   // for the resize grip
            var gapX = cfg.MapSideGap * s;
            if (cfg.MatchClockCoords)
            {
                var own = MapCoords();
                if (own != null) coordText = own;
                // left side, under the W (the weather panel sits above it)
                if (coordText.Length > 0) DrawCoords(dl, coordText, new Vector2(mapL - gapX + cfg.CoordsX, (frameTop + frameBottom) / 2f + frameW * .08f + cfg.CoordsY), s);
            }
            // weather: on the left side, just below the top-left corner bracket and clear of the W
            if (cfg.MapWeather) DrawWeather(dl, a, new Vector2(mapL - gapX + cfg.WeatherX, frameTop + frameW * .16f + cfg.WeatherY), new Vector2(mapR, frameTop), frameW, s);
            else RestoreWeather();

            // "dusk in 3:28" / "dawn in 3:28" above the track
            var cap = $"{(day ? "dusk" : "dawn")} in {left / 60}:{left % 60:00}";
            var cs = 12.5f * s;
            Outlined(dl, new Vector2((tx0 + tx1) / 2f - TextW(cap, cs) / 2f, y1 + 2.5f * s), cs, new Vector4(.95f, .96f, 1f, 1f), cap, .9f);
        }

        // ------------------------------------------------------------------ digital side modules

        /// <summary>Glass module with cyan corner brackets, a tiny header tag and faint scanlines.</summary>
        private static void Module(ImDrawListPtr dl, Vector2 min, Vector2 max, string tag, float s)
        {
            dl.AddRectFilledMultiColor(min, max, U(new Vector4(.03f, .10f, .24f, .78f)), U(new Vector4(.03f, .10f, .24f, .78f)),
                U(new Vector4(.01f, .04f, .12f, .84f)), U(new Vector4(.01f, .04f, .12f, .84f)));
            for (var y = min.Y + 2; y < max.Y; y += 3f * s) dl.AddLine(new Vector2(min.X + 1, y), new Vector2(max.X - 1, y), U(new Vector4(.55f, .9f, 1f, .05f)), 1f);
            dl.AddRect(min, max, U(new Vector4(.45f, .85f, 1f, .28f)), 0, ImDrawFlags.None, 1f);
            var L = 4.5f * s; var c = U(new Vector4(.55f, .95f, 1f, 1f)); var t = 1.6f * s;
            dl.AddLine(min, min + new Vector2(L, 0), c, t); dl.AddLine(min, min + new Vector2(0, L), c, t);
            dl.AddLine(new Vector2(max.X, min.Y), new Vector2(max.X - L, min.Y), c, t); dl.AddLine(new Vector2(max.X, min.Y), new Vector2(max.X, min.Y + L), c, t);
            dl.AddLine(new Vector2(min.X, max.Y), new Vector2(min.X + L, max.Y), c, t); dl.AddLine(new Vector2(min.X, max.Y), new Vector2(min.X, max.Y - L), c, t);
            dl.AddLine(max, max - new Vector2(L, 0), c, t); dl.AddLine(max, max - new Vector2(0, L), c, t);
            var ts = 8.5f * s;
            dl.AddText(ImGui.GetFont(), ts, new Vector2((min.X + max.X) / 2f - TextW(tag, ts) / 2f, min.Y + 2f * s), U(new Vector4(.55f, .95f, 1f, .85f)), tag);
        }

        /// <summary>Orbitron glow digits (shared with the gil counter / clock) for numbers like "12.4".</summary>
        private static float DigitsW(string v, float h)
        {
            var k = h / 40f; var w = 0f;
            foreach (var ch in v) w += (ch == '.' ? global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.Size("dot").X - 4 : 34 - 8) * k;
            return w;
        }

        private static void Digits(ImDrawListPtr dl, Vector2 p, string v, float h)
        {
            var k = h / 40f; var x = p.X;
            foreach (var ch in v)
            {
                var name = ch == '.' ? "dot" : char.IsDigit(ch) ? $"digit_{ch}" : null;
                if (name == null) continue;
                var sz = global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.Size(name) * k;
                var wrap = global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.Tex(name).GetWrapOrEmpty();
                dl.AddImage(wrap.Handle, new Vector2(x - 4 * k, p.Y), new Vector2(x - 4 * k + sz.X, p.Y + sz.Y), Vector2.Zero, Vector2.One, 0xffffffff);
                x += (ch == '.' ? sz.X - 4 * k : sz.X - 8 * k);
            }
        }

        /// <summary>Position module (left side, under the W): POS, then X / value / Y / value stacked and centred.</summary>
        private static void DrawCoords(ImDrawListPtr dl, string text, Vector2 topRight, float s)
        {
            var ms = System.Text.RegularExpressions.Regex.Matches(text, @"([XYZ])\s*:\s*([\d.]+)");
            if (ms.Count == 0) return;
            var dh = 15f * s; var ls = 9f * s;
            var inner = ms.Cast<System.Text.RegularExpressions.Match>().Max(m => DigitsW(m.Groups[2].Value, dh));
            var w = MathF.Max(inner + 8f * s, 30f * s);
            var rowH = ls + dh * .8f + 2f * s;
            var h = 12f * s + ms.Count * rowH + 2f * s;
            var min = new Vector2(topRight.X - w, topRight.Y); var max = min + new Vector2(w, h);
            Module(dl, min, max, "POS", s);
            var y = min.Y + 12f * s;
            var cx = (min.X + max.X) / 2f;
            foreach (System.Text.RegularExpressions.Match m in ms)
            {
                var lab = m.Groups[1].Value;
                dl.AddText(ImGui.GetFont(), ls, new Vector2(cx - TextW(lab, ls) / 2f, y), U(new Vector4(0.35f, 0.86f, 0.78f, 1f)), lab);
                y += ls;
                var v = m.Groups[2].Value;
                Digits(dl, new Vector2(cx - DigitsW(v, dh) / 2f, y - dh * .12f), v, dh);
                y += dh * .8f + 2f * s;
            }
        }

        private nint _wxAddon;
        private long _wxScan;
        private readonly System.Collections.Generic.List<nint> _weatherNodes = new();   // the game's weather icon (hidden; redrawn in the left module)

        /// <summary>Left module: WX, the current weather icon and its name.</summary>
        private void CollectCorner(AtkUldManager* m, Vector2 corner, float radius, int depth)
        {
            if (m == null || m->NodeList == null || depth > 3) return;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || !n->IsVisible()) continue;
                if (n->Type == NodeType.Image)
                {
                    var sc = ChainScale(n);
                    var w = n->Width * sc; var h = n->Height * sc;
                    if (w < 10 || w > 70 || h < 10 || h > 70) continue;          // icon-sized only (skips the frame art)
                    var c = new Vector2(n->ScreenX + w / 2f, n->ScreenY + h / 2f);
                    if (Vector2.Distance(c, corner) < radius) _weatherNodes.Add((nint)n);
                }
                else if ((ushort)n->Type >= 1000)
                {
                    var comp = ((AtkComponentNode*)n)->Component;
                    if (comp != null) CollectCorner(&comp->UldManager, corner, radius, depth + 1);
                }
            }
        }

        private static float ChainScale(AtkResNode* n)
        {
            var s = 1f;
            for (var p = n; p != null; p = p->ParentNode) s *= p->ScaleX;
            return s;
        }

        private void DrawWeather(ImDrawListPtr dl, AtkUnitBase* a, Vector2 topRight, Vector2 frameCorner, float frameW, float s)
        {
            // hide the game's weather icon: small images (also inside the map's sub-components) near the frame's top-right corner
            if (_wxAddon != (nint)a) { _weatherNodes.Clear(); _wxAddon = (nint)a; }   // the map window was rebuilt: old nodes are gone
            if (_weatherNodes.Count == 0 || Environment.TickCount64 - _wxScan > 2000)
            {
                _wxScan = Environment.TickCount64;
                var found = new System.Collections.Generic.List<nint>(_weatherNodes);
                _weatherNodes.Clear();
                CollectCorner(&a->UldManager, frameCorner, frameW * .24f, 0);
                foreach (var p in found) if (!_weatherNodes.Contains(p)) _weatherNodes.Add(p);   // keep hiding ones found earlier
            }
            foreach (var p in _weatherNodes) { ((AtkResNode*)p)->Color.A = 0; ((AtkResNode*)p)->NodeFlags &= ~NodeFlags.Visible; }

            uint icon = 0; var name = "";
            try
            {
                var id = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance()->GetCurrentWeather();
                var row = KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Weather>().GetRow(id);
                icon = (uint)row.Icon; name = row.Name.ToString();
            }
            catch { return; }
            if (icon == 0) return;

            var isz = 24f * s; var ns = 8.5f * s;
            var words = name.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var w = MathF.Max(isz + 8f * s, words.Length == 0 ? 0 : words.Max(x => TextW(x, ns)) + 8f * s);
            var h = 12f * s + isz + 2f * s + words.Length * ns * 1.08f + 3f * s;
            var min = new Vector2(topRight.X - w, topRight.Y); var max = min + new Vector2(w, h);
            Module(dl, min, max, "WX", s);
            var cx = (min.X + max.X) / 2f; var y = min.Y + 12f * s;
            dl.AddCircleFilled(new Vector2(cx, y + isz / 2f), isz * .62f, U(new Vector4(.45f, .85f, 1f, .12f)), 24);
            var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(icon)).GetWrapOrEmpty();
            dl.AddImage(wrap.Handle, new Vector2(cx - isz / 2f, y), new Vector2(cx + isz / 2f, y + isz), Vector2.Zero, Vector2.One, 0xffffffff);
            y += isz + 2f * s;
            foreach (var word in words)
            {
                Outlined(dl, new Vector2(cx - TextW(word, ns) / 2f, y), ns, new Vector4(.92f, .96f, 1f, 1f), word, .7f);
                y += ns * 1.08f;
            }
        }

        public void RestoreWeather()
        {
            var a = KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            if (a != 0 && a == _wxAddon)
                foreach (var p in _weatherNodes) { ((AtkResNode*)p)->Color.A = 255; ((AtkResNode*)p)->NodeFlags |= NodeFlags.Visible; }
            _weatherNodes.Clear();
        }

        /// <summary>"X: 12.6 Y: 13.4" for where you stand, using the current map's scale and offset (same maths as the game's map).</summary>
        private static string? MapCoords()
        {
            try
            {
                var me = KingdomHeartsPlugin.Ot.LocalPlayer;
                var mapId = KingdomHeartsPlugin.Cs.MapId;
                if (me == null || mapId == 0) return null;
                var map = KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Map>().GetRow(mapId);
                var scale = map.SizeFactor / 100f;
                if (scale <= 0) return null;
                static float Conv(float v, float offset, float c) => 41f / c * (((v + offset) * c + 1024f) / 2048f) + 1f;
                var x = Conv(me.Position.X, map.OffsetX, scale);
                var y = Conv(me.Position.Z, map.OffsetY, scale);
                return $"X: {MathF.Floor(x * 10f) / 10f:0.0} Y: {MathF.Floor(y * 10f) / 10f:0.0}";
            }
            catch { return null; }
        }

        /// <summary>Sun crest: gold disc with eight rays on a dark round badge.</summary>
        private static void Sun(ImDrawListPtr dl, Vector2 c, float r, float a)
        {
            dl.AddCircleFilled(c, r * 1.12f, U(new Vector4(.02f, .04f, .12f, .9f)), 24);
            if (a > .5f) dl.AddCircleFilled(c, r * 1.05f, U(new Vector4(1f, .78f, .3f, .22f)), 24);
            var gold = new Vector4(1f, .78f, .25f, a);
            for (var i = 0; i < 8; i++)
            {
                var ang = i * MathF.PI / 4f;
                var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang)); var n = new Vector2(-d.Y, d.X);
                dl.AddTriangleFilled(c + d * r * .98f, c + d * r * .55f + n * r * .16f, c + d * r * .55f - n * r * .16f, U(gold));
            }
            dl.AddCircleFilled(c, r * .5f, U(new Vector4(1f, .62f, .16f, a)), 20);
            dl.AddCircleFilled(c - new Vector2(r * .12f), r * .32f, U(new Vector4(1f, .92f, .6f, a)), 16);
            dl.AddCircle(c, r * 1.12f, U(Steel, .8f * a + .2f), 24, 1.2f);
        }

        /// <summary>Moon crest: pale crescent on a dark round badge.</summary>
        private static void Moon(ImDrawListPtr dl, Vector2 c, float r, float a)
        {
            var bg = new Vector4(.02f, .04f, .12f, 1f);
            dl.AddCircleFilled(c, r * 1.12f, U(bg with { W = .9f }), 24);
            if (a > .5f) dl.AddCircleFilled(c, r * 1.05f, U(new Vector4(.6f, .8f, 1f, .2f)), 24);
            dl.AddCircleFilled(c, r * .72f, U(new Vector4(.86f, .92f, 1f, a)), 24);                       // disc
            dl.AddCircleFilled(c + new Vector2(r * .34f, -r * .2f), r * .62f, U(bg), 24);                    // bite -> crescent
            dl.AddCircleFilled(c + new Vector2(-r * .55f, -r * .55f), r * .07f, U(new Vector4(1, 1, 1, .8f * a)), 6);   // stars
            dl.AddCircleFilled(c + new Vector2(r * .6f, r * .5f), r * .05f, U(new Vector4(1, 1, 1, .7f * a)), 6);
            dl.AddCircle(c, r * 1.12f, U(Steel, .8f * a + .2f), 24, 1.2f);
        }
    }
}
