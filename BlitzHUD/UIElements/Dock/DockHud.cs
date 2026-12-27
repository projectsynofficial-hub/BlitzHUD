using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Dock
{
    /// <summary>
    /// Main menu buttons as a Sphere Grid path (_MainCommand) and the XP bar as a Blitzball team-menu panel (_Exp).
    /// The game's own addons stay in place but transparent, so clicking still opens the same menus; move them with
    /// the game's HUD Layout.
    /// </summary>
    public sealed unsafe class DockHud : IDisposable
    {
        private bool _hidDock, _hidExp;
        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);
        private static readonly Vector4 Unit = new(0.35f, 0.86f, 0.78f, 1f);
        private static readonly Vector4 Violet = new(0.33f, 0.26f, 0.95f, 1f);
        private static readonly Vector4 Cyan = new(0.45f, 0.92f, 1.00f, 1f);
        private static readonly Vector4 Gold = new(1.00f, 0.80f, 0.28f, 1f);
        private static readonly Vector4 Head = new(1.00f, 0.75f, 0.24f, 1f);   // menu-heading gold
        private static readonly Vector4 Orange = new(1.00f, 0.63f, 0.24f, 1f);

        // default order of the main menu buttons
        private static readonly (string Letter, string Code, string Name)[] Buttons =
        {
            ("C", "CH", "Character"), ("D", "DU", "Duty"), ("L", "LG", "Logs"), ("T", "TR", "Travel"),
            ("P", "PT", "Party"), ("S", "SO", "Social"), ("X", "SY", "System"),
        };

        // menus the game opens from the dock: pushed down so they clear our nodes and codes
        private Vector2 _dockMin, _dockMax;          // dock area (screen) from the last frame
        private float _dockBottom;                   // lowest point of our nodes + codes
        private nint _popup; private long _popupAt;  // newest popup that opened while the mouse was on the dock

        // the game's list menus (they are created once and then re-shown, so watch them every frame)
        private static readonly string[] MenuAddons = { "ContextMenu", "AddonContextMenuTitle", "ContextIconMenu", "AddonContextSub", "ContextMenuTitle" };
        private readonly Dictionary<string, bool> _wasVisible = new();

        public DockHud()
        {
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PostSetup, OnAddonSetup);
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PostRefresh, OnAddonSetup);
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PostRequestedUpdate, OnAddonSetup);
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PreDraw, MenuAddons, OnMenuPreDraw);
        }

        private readonly Dictionary<nint, long> _lastDrawn = new();
        private float _menuTop;                      // just under the nodes and their codes: where a dock menu's top goes
        private int _held;                           // draws skipped since the menu opened or was last moved

        private bool MouseOnDock()
        {
            if (!Cfg.DockEnabled || _dockMax.X <= _dockMin.X) return false;
            var mouse = ImGui.GetIO().MousePos;
            return mouse.X >= _dockMin.X && mouse.X <= _dockMax.X && mouse.Y >= _dockMin.Y - 10 && mouse.Y <= MathF.Max(_dockMax.Y, _menuTop) + 10;
        }

        private void Opened(AtkUnitBase* u) { _popup = (nint)u; _popupAt = Environment.TickCount64; _held = 0; }

        /// <summary>Whether a menu whose top is at this height sits over the nodes.</summary>
        private bool OverDock(AtkUnitBase* u, float top)
        {
            top += Utilities.Scr.Off.Y;
            float left = u->X + Utilities.Scr.Off.X, right = left + u->RootNode->Width * u->Scale;
            return right > _dockMin.X && left < _dockMax.X && top > _dockMin.Y - 60 && top < MathF.Round(_menuTop);
        }

        /// <summary>
        /// Puts a menu that's over the nodes straight under them. Goes by the window's own position: it changes the
        /// moment it's set, while the position its pieces are drawn at only catches up on the next update.
        /// </summary>
        private void Place(AtkUnitBase* u)
        {
            if (!OverDock(u, u->Y)) return;
            u->SetPosition(u->X, (short)MathF.Round(_menuTop - Utilities.Scr.Off.Y));
            _held = 0;
        }

        /// <summary>
        /// Right before a menu draws. Moving it here is too late for the frame about to be drawn (its pieces were laid
        /// out already, in the old spot), which is the jump you'd see on opening. So that draw is skipped, and the
        /// menu's first frame on screen is one in the right place.
        /// </summary>
        private void OnMenuPreDraw(AddonEvent type, AddonArgs args)
        {
            var u = (AtkUnitBase*)args.Addon.Address;
            if (u == null || u->RootNode == null) return;
            var now = Environment.TickCount64;
            var fresh = !_lastDrawn.TryGetValue((nint)u, out var last) || now - last > 250;   // not drawn a moment ago: it just opened
            _lastDrawn[(nint)u] = now;
            if (fresh && MouseOnDock()) Opened(u);
            if (_popup != (nint)u || now - _popupAt > 600) return;
            Place(u);
            // still laid out over the nodes: wait for it (never more than a few frames, so a menu can't go missing)
            if (_held < 4 && OverDock(u, u->RootNode->ScreenY)) { _held++; args.PreventOriginal(); }
        }

        /// <summary>A known menu that just became visible while the mouse is on the dock gets kept below it.</summary>
        private void WatchMenus()
        {
            foreach (var name in MenuAddons)
            {
                var u = Addon(name);
                var vis = u != null && u->IsVisible;
                _wasVisible.TryGetValue(name, out var was);
                if (vis && !was && _popup != (nint)u && MouseOnDock()) Opened(u);
                _wasVisible[name] = vis;
            }
        }

        /// <summary>As the game fills a menu in (also when going from one button's menu to the next): placed before it's laid out.</summary>
        private void OnAddonSetup(AddonEvent type, AddonArgs args)
        {
            // only ever touch real pop-up menus: never full-screen layers like NamePlate (that moved everyone's names down)
            if (Array.IndexOf(MenuAddons, args.AddonName) < 0 || !MouseOnDock()) return;
            var u = (AtkUnitBase*)args.Addon.Address;
            if (u == null || u->RootNode == null) return;
            if (_popup != (nint)u || type != AddonEvent.PostRequestedUpdate) Opened(u);
            Place(u);
        }

        /// <summary>For a short while after a dock menu opens, keep it below the dock (the game may position it after setup).</summary>
        private void NudgePopup()
        {
            if (_popup == 0) return;
            if (Environment.TickCount64 - _popupAt > 600) { _popup = 0; return; }
            var u = (AtkUnitBase*)_popup;
            if (u == null || !u->IsVisible || u->RootNode == null) return;
            Place(u);
        }

        /// <summary>Puts the game's name-plate layer back at the top-left if an earlier version nudged it.</summary>
        private static void ResetNamePlates()
        {
            var np = Addon("NamePlate");
            if (np != null && (np->X != 0 || np->Y != 0)) np->SetPosition(0, 0);
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PostSetup, OnAddonSetup);
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PostRefresh, OnAddonSetup);
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PostRequestedUpdate, OnAddonSetup);
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PreDraw, MenuAddons, OnMenuPreDraw);
            Restore("_MainCommand", ref _hidDock);
            Restore("_Exp", ref _hidExp);
        }

        private static AtkUnitBase* Addon(string name) => (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;

        private static void SetHidden(AtkUnitBase* a, bool hidden)
        {
            if (a == null || a->RootNode == null) return;
            var alpha = (byte)(hidden ? 0 : 255);
            a->RootNode->Color.A = alpha;
            a->RootNode->Alpha_2 = alpha;
        }

        private static void Restore(string name, ref bool hid)
        {
            if (!hid) return;
            SetHidden(Addon(name), false);
            hid = false;
        }

        private static bool ChainVisible(AtkResNode* n)
        {
            for (var p = n; p != null; p = p->ParentNode) if (!p->IsVisible()) return false;
            return true;
        }

        private static float ChainScale(AtkResNode* n)
        {
            var s = 1f;
            for (var p = n; p != null; p = p->ParentNode) s *= p->ScaleX;
            return s;
        }

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text, float o = 1.1f)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(0.02f, 0.03f, 0.08f, 0.95f));
            dl.AddText(f, size, p + new Vector2(-o, 0), dark, text); dl.AddText(f, size, p + new Vector2(o, 0), dark, text);
            dl.AddText(f, size, p + new Vector2(0, -o), dark, text); dl.AddText(f, size, p + new Vector2(0, o + .4f), dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        private static float TextW(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

        private static void Tex(ImDrawListPtr dl, string file, Vector2 center, float half, Vector4 tint)
        {
            var wrap = KingdomHeartsPlugin.Tp.GetFromFile(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Dock", file)).GetWrapOrEmpty();
            dl.AddImage(wrap.Handle, center - new Vector2(half), center + new Vector2(half), Vector2.Zero, Vector2.One, U(tint));
        }

        public void Draw()
        {
            var cfg = Cfg;
            var dock = Addon("_MainCommand");
            var exp = Addon("_Exp");
            if (cfg.DockEnabled) { SetHidden(dock, true); _hidDock = dock != null; } else Restore("_MainCommand", ref _hidDock);
            if (cfg.XpEnabled) { SetHidden(exp, true); _hidExp = exp != null; } else Restore("_Exp", ref _hidExp);
            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var dl = ImGui.GetBackgroundDrawList();
            if (cfg.DockEnabled && dock != null && dock->IsVisible) { DrawDock(dl, dock, cfg); WatchMenus(); NudgePopup(); }
            ResetNamePlates();
            if (cfg.XpEnabled && exp != null && exp->IsVisible) DrawXp(dl, exp, cfg);
        }

        // ------------------------------------------------------------------ Sphere Grid command dock

        private void DrawDock(ImDrawListPtr dl, AtkUnitBase* a, Settings cfg)
        {
            // the buttons are the visible component nodes of the addon, left to right
            var rects = new List<(Vector2 min, Vector2 max)>();
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || (ushort)n->Type < 1000 || !ChainVisible(n) || n->Width < 8 || n->Height < 8) continue;
                var sc = ChainScale(n);
                var min = Utilities.Scr.At(n);
                rects.Add((min, min + new Vector2(n->Width * sc, n->Height * sc)));
            }
            if (rects.Count == 0) { SetHidden(a, false); return; }   // couldn't read it: show the game's own
            rects = rects.OrderBy(r => r.min.X).ToList();

            var size = rects.Min(r => MathF.Min(r.max.X - r.min.X, r.max.Y - r.min.Y));
            var R = size * .42f * Math.Clamp(cfg.DockNodeScale, .6f, 1.4f);
            var zig = cfg.DockZigZag ? size * .12f : 0f;
            var mouse = ImGui.GetMousePos();
            var centers = rects.Select((r, i) => (r.min + r.max) / 2f + new Vector2(0, i % 2 == 0 ? -zig : zig)).ToList();
            var hover = rects.FindIndex(r => mouse.X >= r.min.X && mouse.X <= r.max.X && mouse.Y >= r.min.Y && mouse.Y <= r.max.Y);
            _dockMin = new Vector2(rects.Min(r => r.min.X), rects.Min(r => r.min.Y));
            _dockMax = new Vector2(rects.Max(r => r.max.X), rects.Max(r => r.max.Y));
            _dockBottom = centers.Max(p => p.Y) + R * 1.35f + (cfg.DockCodes ? MathF.Max(9f, R * .5f) * 1.1f : 0f);
            // a menu's top: right under the node circles and their codes (not the glow), plus the gap from settings
            _menuTop = centers.Max(p => p.Y) + R + (cfg.DockCodes ? MathF.Max(9f, R * .5f) * 1.25f : 2f) + Math.Clamp(Cfg.DockMenuGap - 6f, -4f, 40f);

            // path links: soft glow, cyan core, white travel pip midway
            for (var i = 0; i + 1 < centers.Count; i++)
            {
                var p0 = centers[i]; var p1 = centers[i + 1];
                dl.AddLine(p0, p1, U(Cyan, .15f), R * .30f);
                dl.AddLine(p0, p1, U(Cyan, .55f), R * .13f);
                dl.AddLine(p0, p1, U(Cyan, .95f), MathF.Max(1f, R * .05f));
                dl.AddCircleFilled((p0 + p1) / 2f, MathF.Max(1.5f, R * .10f), U(new Vector4(1, 1, 1, .9f)), 10);
            }

            for (var i = 0; i < centers.Count; i++)
            {
                var c = centers[i];
                var hot = i == hover;
                var col = hot ? Gold : Cyan;
                var info = rects.Count == Buttons.Length ? Buttons[i] : (Letter: "S", Code: "", Name: "");

                // glow, body, rings
                dl.AddCircleFilled(c, R * 1.38f, U(col, .10f), 32);
                dl.AddCircleFilled(c, R * 1.21f, U(col, .18f), 32);
                dl.AddCircleFilled(c, R * 1.08f, U(col, .30f), 32);
                dl.AddCircleFilled(c, R, U(new Vector4(.02f, .05f, .20f, 1f)), 32);
                dl.AddCircleFilled(c + new Vector2(-R * .12f, -R * .14f), R * .80f, U(new Vector4(.05f, .13f, .42f, 1f)), 32);
                dl.AddCircleFilled(c + new Vector2(-R * .28f, -R * .32f), R * .36f, U(new Vector4(.22f, .40f, .80f, .55f)), 24);
                dl.AddCircle(c, R, U(col), 32, MathF.Max(1.5f, R * .09f));
                dl.AddCircle(c, R * .84f, U(col, .35f), 32, 1f);
                for (var k = 0; k < 4; k++)   // facet ticks
                {
                    var ang = k * MathF.PI / 2 + MathF.PI / 4;
                    var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                    dl.AddLine(c + d * (R * 1.12f), c + d * (R * 1.29f), U(col, .8f), MathF.Max(1f, R * .06f));
                }

                // Proto-Alphabet letter with glow
                var letterCol = hot ? new Vector4(1f, .84f, .35f, 1f) : Orange;
                Tex(dl, $"glow_{info.Letter}.png", c, R * .78f, letterCol with { W = .55f });
                Tex(dl, $"glyph_{info.Letter}.png", c, R * .62f, letterCol);

                // code under the node
                if (cfg.DockCodes && info.Code.Length > 0)
                {
                    var fs = MathF.Max(9f, R * .5f);
                    Outlined(dl, new Vector2(c.X - TextW(info.Code, fs) / 2f, c.Y + R * 1.35f), fs, hot ? Gold : Unit, info.Code, .9f);
                }

                // name above the hovered node, with the violet rule
                if (hot && info.Name.Length > 0)
                {
                    var fs = MathF.Max(11f, R * .62f);
                    var w = TextW(info.Name, fs);
                    var ty = c.Y - R * 1.45f - fs * 1.1f;
                    Outlined(dl, new Vector2(c.X - w / 2f, ty), fs, Head, info.Name);
                    dl.AddRectFilled(new Vector2(c.X - w / 2f - 4, ty + fs * 1.08f), new Vector2(c.X + w / 2f + 4, ty + fs * 1.08f + 2f), U(Violet));
                }
            }
        }

        // ------------------------------------------------------------------ XP panel (team-menu style)

        private static void DrawXp(ImDrawListPtr dl, AtkUnitBase* a, Settings cfg)
        {
            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null || a->RootNode == null) return;
            var ex = (AddonExp*)a;
            uint cur = ex->CurrentExp, need = ex->RequiredExp, rest = ex->RestedExp;

            var root = a->RootNode;
            var sc = ChainScale(root);
            var nMin = Utilities.Scr.At(root);
            var nW = MathF.Max(260f, root->Width * sc);
            var nH = root->Height * sc;
            var s = Math.Clamp(cfg.XpScale, .6f, 1.6f) * MathF.Max(.8f, sc);
            var fs = 15f * s;

            var job = me.ClassJob.Value.Abbreviation.ToString();
            var lv = me.Level.ToString();
            var maxed = need == 0;
            var expTxt = maxed ? "MAX" : $"{cur:N0}";
            var needTxt = maxed ? "" : $" / {need:N0}";

            // panel sized to its content, vertically centred on the game's bar
            var line = TextW(job, fs) + 12 * s + TextW("Lv", fs * .7f) + 3 + TextW(lv, fs * 1.05f) + 14 * s + TextW(expTxt + needTxt, fs * 1.05f) + 3 + TextW("EXP", fs * .7f);
            var w = MathF.Max(line + 24 * s, MathF.Min(nW, 520f * s));
            var h = fs * 2.7f;
            var min = new Vector2(nMin.X, nMin.Y + nH / 2f - h / 2f);
            var max = min + new Vector2(w, h);

            // glass panel with glowing cyan edges
            dl.AddRectFilledMultiColor(min, max, U(new Vector4(.10f, .45f, .62f, .72f)), U(new Vector4(.10f, .45f, .62f, .72f)),
                U(new Vector4(.04f, .20f, .42f, .72f)), U(new Vector4(.04f, .20f, .42f, .72f)));
            dl.AddRect(min, max, U(Cyan, .85f), 0, ImDrawFlags.None, 1f);
            dl.AddRect(min + new Vector2(2.5f), max - new Vector2(2.5f), U(Cyan, .18f), 0, ImDrawFlags.None, 1f);

            // JOB  Lv 92   6,652,046 / 15,348,000 EXP
            var x = min.X + 12 * s; var y = min.Y + 6 * s;
            Outlined(dl, new Vector2(x, y), fs, new Vector4(.97f, .97f, 1f, 1f), job); x += TextW(job, fs) + 12 * s;
            Outlined(dl, new Vector2(x, y + fs * .3f), fs * .7f, Unit, "Lv", .8f); x += TextW("Lv", fs * .7f) + 3;
            Outlined(dl, new Vector2(x, y - fs * .05f), fs * 1.05f, Num, lv); x += TextW(lv, fs * 1.05f) + 14 * s;
            Outlined(dl, new Vector2(x, y - fs * .05f), fs * 1.05f, Num, expTxt + needTxt); x += TextW(expTxt + needTxt, fs * 1.05f) + 3;
            Outlined(dl, new Vector2(x, y + fs * .3f), fs * .7f, Unit, "EXP", .8f);

            // the violet rule is the bar: earned (violet) + rested bonus (teal) only when rested
            var bx0 = min.X + 12 * s; var bx1 = max.X - 12 * s;
            var by = min.Y + fs * 1.55f; var bh = MathF.Max(3f, 5f * s);
            dl.AddRectFilled(new Vector2(bx0, by), new Vector2(bx1, by + bh), U(new Vector4(.03f, .05f, .16f, .9f)));
            var f = maxed ? 1f : Math.Clamp(cur / (float)Math.Max(1, need), 0f, 1f);
            var fx = bx0 + (bx1 - bx0) * f;
            if (!maxed && rest > 0)
            {
                var rf = Math.Clamp((cur + rest) / (float)Math.Max(1, need), 0f, 1f);
                dl.AddRectFilled(new Vector2(fx, by), new Vector2(bx0 + (bx1 - bx0) * rf, by + bh), U(Unit, .55f));
            }
            dl.AddRectFilled(new Vector2(bx0, by), new Vector2(fx, by + bh), U(Violet));
            dl.AddLine(new Vector2(bx0, by + .8f), new Vector2(fx, by + .8f), U(new Vector4(1, 1, 1, .45f)), 1f);

            var small = fs * .72f;
            var pct = maxed ? "" : $"{f * 100f:0.0}%";
            if (pct.Length > 0) Outlined(dl, new Vector2(bx1 - TextW(pct, small), by + bh + 2 * s), small, Unit, pct, .8f);
            if (!maxed && rest > 0) Outlined(dl, new Vector2(bx0, by + bh + 2 * s), small, new Vector4(.75f, .85f, .95f, 1f), "rested", .8f);
        }
    }
}
