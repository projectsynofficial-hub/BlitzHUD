using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The big map (M) in the Blitz HUD theme. The game's own window stays fully usable: its frame and
    /// buttons are tinted royal blue in place (so every button still works), and the window gets the
    /// Blitzball dressing around it: the Proto-Alphabet script band on top, white corner brackets, a
    /// cyan rim around the map itself and the royal underline.
    /// </summary>
    public sealed unsafe class AreaMapFrame : IDisposable
    {
        private bool _tinted;

        public AreaMapFrame()
        {
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PreDraw, "AreaMap", OnPreDraw);
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PreDraw, "AreaMap", OnPreDraw);
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("AreaMap", 1).Address;
            if (a != null && _tinted) Tint(a, false);
        }

        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private void OnPreDraw(AddonEvent type, AddonArgs args)
        {
            var a = (AtkUnitBase*)args.Addon.Address;
            if (a == null) return;
            var on = Cfg.MapWindowTheme;
            if (on || _tinted) Tint(a, on);
            _tinted = on;
        }

        /// <summary>Frames and button plates (nine-grid nodes) take a royal-blue tint; the map picture, icons and text keep their colours.</summary>
        private static void Tint(AtkUnitBase* a, bool on)
        {
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) TintNode(m->NodeList[i], on, 0);
        }

        private static void TintNode(AtkResNode* n, bool on, int depth)
        {
            if (n == null || depth > 3) return;
            if (n->Type == NodeType.NineGrid) Set(n, on);
            if ((ushort)n->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null || comp->GetComponentType() == ComponentType.Map) return;   // never the map itself
                var cm = &comp->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++) TintNode(cm->NodeList[j], on, depth + 1);
            }
        }

        private static void Set(AtkResNode* n, bool on)
        {
            byte r = on ? (byte)38 : (byte)100, g = on ? (byte)62 : (byte)100, b = on ? (byte)150 : (byte)100;
            n->MultiplyRed = r; n->MultiplyGreen = g; n->MultiplyBlue = b;
            n->MultiplyRed_2 = r; n->MultiplyGreen_2 = g; n->MultiplyBlue_2 = b;
        }

        private static ISharedImmediateTexture Tex(string name) =>
            ImageDrawing.GetSharedTexture(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "ChatFrame", name + ".png"));

        /// <summary>The dressing around the open map window, drawn behind everything of ours.</summary>
        public void Draw()
        {
            if (!Cfg.MapWindowTheme || KingdomHeartsPlugin.Gui.GameUiHidden) return;
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("AreaMap", 1).Address;
            if (a == null || !a->IsVisible || a->RootNode == null) return;
            var s = a->Scale;
            var min = new Vector2(a->X, a->Y);
            var max = min + new Vector2(a->RootNode->Width * s, a->RootNode->Height * s);
            if (max.X - min.X < 80 || max.Y - min.Y < 80) return;
            var dl = ImGui.GetBackgroundDrawList();
            uint Col(float r, float g, float b, float al) => ImGui.GetColorU32(new Vector4(r, g, b, al));

            // script band above the window
            const float tileW = 373f, tileH = 24f, gap = 12f;
            var bs = MathF.Max(.6f, s);
            var top = min.Y - tileH * bs - 3f;
            var w = max.X - min.X;
            dl.PushClipRect(new Vector2(min.X, top), new Vector2(max.X, top + tileH * bs), true);
            dl.AddImage(Tex("script_band_plain").GetWrapOrEmpty().Handle, new Vector2(min.X, top), new Vector2(max.X, top + tileH * bs), Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
            var tw = tileW * bs;
            var count = Math.Max(1, (int)MathF.Floor(w / tw));
            var x0 = min.X + (w - count * tw + gap * bs) / 2f;
            var tex = Tex("script_band").GetWrapOrEmpty().Handle;
            for (var i = 0; i < count; i++)
                dl.AddImage(tex, new Vector2(x0 + i * tw, top), new Vector2(x0 + (i + 1) * tw, top + tileH * bs), Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
            dl.PopClipRect();

            // cyan rim around the map picture itself
            if (MapRect(a, out var mMin, out var mMax))
            {
                dl.AddRect(mMin - new Vector2(2), mMax + new Vector2(2), Col(0.45f, 0.92f, 1f, 0.85f), 0, ImDrawFlags.None, 2f);
                dl.AddRect(mMin - new Vector2(5), mMax + new Vector2(5), Col(0.33f, 0.26f, 0.95f, 0.55f), 0, ImDrawFlags.None, 1.2f);
            }

            // royal underline and white corner brackets
            dl.AddLine(new Vector2(min.X, max.Y + 3), new Vector2(max.X, max.Y + 3), Col(0.13f, 0.27f, 1f, 0.9f), 2f);
            var L = 24f; var bc = Col(0.88f, 0.95f, 1f, 1f); const float t = 2.5f;
            dl.AddLine(min + new Vector2(-4, -4), min + new Vector2(-4 + L, -4), bc, t);
            dl.AddLine(min + new Vector2(-4, -4), min + new Vector2(-4, -4 + L), bc, t);
            dl.AddLine(new Vector2(max.X + 4, min.Y - 4), new Vector2(max.X + 4 - L, min.Y - 4), bc, t);
            dl.AddLine(new Vector2(max.X + 4, min.Y - 4), new Vector2(max.X + 4, min.Y - 4 + L), bc, t);
            dl.AddLine(new Vector2(min.X - 4, max.Y + 4), new Vector2(min.X - 4 + L, max.Y + 4), bc, t);
            dl.AddLine(new Vector2(min.X - 4, max.Y + 4), new Vector2(min.X - 4, max.Y + 4 - L), bc, t);
            dl.AddLine(max + new Vector2(4, 4), max + new Vector2(4 - L, 4), bc, t);
            dl.AddLine(max + new Vector2(4, 4), max + new Vector2(4, 4 - L), bc, t);
        }

        /// <summary>Screen rectangle of the map picture (the window's map component).</summary>
        private static bool MapRect(AtkUnitBase* a, out Vector2 min, out Vector2 max)
        {
            min = max = default;
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || (ushort)n->Type < 1000 || !n->IsVisible()) continue;
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null || comp->GetComponentType() != ComponentType.Map) continue;
                var sc = a->Scale;
                min = new Vector2(n->ScreenX, n->ScreenY);
                max = min + new Vector2(n->Width * sc, n->Height * sc);
                return max.X > min.X + 20 && max.Y > min.Y + 20;
            }
            return false;
        }
    }
}
