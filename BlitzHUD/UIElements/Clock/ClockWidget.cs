using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Enums;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Clock
{
    /// <summary>
    /// Solution Nine style time readout: glowing digits on a broadcast strip with an ET/LT/ST label,
    /// optional world line, click to expand all three clocks. Can hide the game's server info bar.
    /// </summary>
    internal class ClockWidget
    {
        private static readonly string[] Modes = { "ET", "LT", "ST" };
        private const float StripW = 290f, StripH = 50f;
        private const float TimeRight = 268f, TimeTop = 5f, Pad = 5f;

        private bool _expanded;
        private bool _hidDtr;

        private static ISharedImmediateTexture Tex(string name) => global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.Tex(name);
        private static Vector2 Size(string name) => global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.Size(name);

        private static DateTime TimeFor(string mode)
        {
            switch (mode)
            {
                case "LT": return DateTime.Now;
                case "ST": return DateTime.UtcNow; // FFXIV server time is UTC
                default:
                    // Eorzea time runs 3600/175 times faster than real time
                    var etSeconds = (long)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 3600.0 / 175.0 / 1000.0);
                    return new DateTime(2000, 1, 1).AddSeconds(etSeconds % 86400);
            }
        }

        public unsafe void UpdateServerBar()
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            var dtr = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_DTR", 1).Address;
            if (dtr == null) return;
            if (cfg.ClockEnabled && cfg.ClockHideServerBar)
            {
                if (dtr->IsVisible) dtr->IsVisible = false;
                _hidDtr = true;
            }
            else if (_hidDtr)
            {
                dtr->IsVisible = true;
                _hidDtr = false;
            }
        }

        public void DrawWindow()
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            UpdateServerBar();
            global::KingdomHeartsPlugin.UIElements.Gil.GlyphArt.KeepWarm();
            if (!cfg.ClockEnabled || KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var s = cfg.ClockScale;
            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground |
                        ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
                        ImGuiWindowFlags.NoSavedSettings;
            flags |= ImGuiWindowFlags.NoMove;

            // Position comes only from the X / Y settings (screen pixels). First run: top-right corner.
            if (cfg.ClockX < 0 || cfg.ClockY < 0)
            {
                var viewport = ImGui.GetMainViewport();
                cfg.ClockX = MathF.Round(viewport.Size.X - (StripW + 40) * s);
                cfg.ClockY = 8;
            }
            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowPos(new Vector2(cfg.ClockX, cfg.ClockY), ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);

            if (ImGui.Begin("Blitz Clock", flags))
            {
                var player = KingdomHeartsPlugin.Ot.LocalPlayer;
                string? worldLine = null;
                if (cfg.ClockShowWorld && player != null && !Utilities.Disguise.All)
                {
                    var cur = player.CurrentWorld;
                    var home = player.HomeWorld;
                    worldLine = cur.Value.Name.ExtractText().ToUpperInvariant() +
                                (cur.RowId == home.RowId ? "  ·  HOME WORLD" : "  ·  VISITING");
                }

                var rowsH = _expanded ? 3 * 34f : 0f;
                var size = new Vector2(StripW, StripH + (worldLine != null ? 20f : 0f) + rowsH) * s;
                ImGui.InvisibleButton("##novaclock", size);
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left)) _expanded = !_expanded;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(_expanded ? "Click to collapse" : "Click for Eorzea / Local / Server time");

                var o = ImGui.GetItemRectMin();
                var dl = ImGui.GetWindowDrawList();
                var mode = Modes[Math.Clamp(cfg.ClockDefaultMode, 0, 2)];

                // main strip
                dl.AddImage(Tex("background").GetWrapOrEmpty().Handle, o, o + new Vector2(StripW, StripH) * s);
                DrawTime(dl, new Vector2(o.X + TimeRight * s, o.Y + TimeTop * s), s, mode, cfg.Clock24h);

                var y = o.Y + StripH * s;
                if (worldLine != null)
                {
                    ImGuiAdditions.TextShadowedDrawList(dl, 14f * s, worldLine, new Vector2(o.X + 70 * s, y - 2 * s),
                        new Vector4(0.72f, 0.9f, 1f, 1f), new Vector4(0.01f, 0.03f, 0.1f, 0.85f), 2);
                    y += 20f * s;
                }

                if (_expanded)
                {
                    var rs = s * 0.8f;
                    foreach (var m in Modes)
                    {
                        dl.AddRectFilled(new Vector2(o.X + 60 * s, y + 2 * s), new Vector2(o.X + TimeRight * s + 6 * s, y + 32 * s),
                            ImGui.GetColorU32(new Vector4(0.02f, 0.06f, 0.18f, 0.78f)));
                        dl.AddRectFilled(new Vector2(o.X + 60 * s, y + 2 * s), new Vector2(o.X + 62 * s, y + 32 * s),
                            ImGui.GetColorU32(m == mode ? new Vector4(1f, 0.6f, 0.24f, 1f) : new Vector4(0.75f, 0.9f, 1f, 0.9f)));
                        DrawTime(dl, new Vector2(o.X + TimeRight * s, y), rs, m, cfg.Clock24h);
                        y += 34f * s;
                    }
                }

            }
            ImGui.End();
            ImGui.PopStyleVar();
        }

        // Draws "[LABEL] hh:mm [AM]" right-aligned so the time ends at anchor.X
        private static void DrawTime(ImDrawListPtr dl, Vector2 anchor, float s, string mode, bool h24)
        {
            var t = TimeFor(mode);
            var text = h24 ? t.ToString("HH:mm") : t.ToString("h:mm");
            var x = anchor.X;

            if (!h24)
            {
                x = DrawGlyph(dl, t.Hour < 12 ? "label_AM" : "label_PM", x, anchor.Y, s) - 2 * s;
            }
            for (var i = text.Length - 1; i >= 0; i--)
            {
                var ch = text[i];
                x = DrawGlyph(dl, ch == ':' ? "colon" : "digit_" + ch, x, anchor.Y, s);
            }
            DrawGlyph(dl, "label_" + mode, x - 6 * s, anchor.Y, s);
        }

        // Places an image (with Pad px of glow on each side) so its glyph area ends at rightX; returns the new right edge.
        private static float DrawGlyph(ImDrawListPtr dl, string name, float rightX, float top, float s)
        {
            var size = Size(name);   // fixed size: layout never collapses while an image reloads
            var x = rightX - (size.X - Pad) * s;
            dl.AddImage(Tex(name).GetWrapOrEmpty().Handle, new Vector2(x, top), new Vector2(x + size.X * s, top + size.Y * s));
            return x + Pad * s;
        }
    }
}
