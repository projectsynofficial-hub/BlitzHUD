using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Chat
{
    /// <summary>
    /// Decorative Blitzball "sphere net" frame drawn on the background layer, so chat windows (e.g. Chat 2) sit on top.
    /// Proto-Alphabet script band along the top, faint sphere-pool watermark, corner brackets and underline.
    /// </summary>
    internal class ChatFrame
    {
        private const float TileW = 373f, TileH = 24f, TileTrailingGap = 12f;

        private static ISharedImmediateTexture Tex(string name) =>
            ImageDrawing.GetSharedTexture(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "ChatFrame", name + ".png"));

        public void Draw()
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            if (!cfg.ChatFrameEnabled || KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var vp = ImGui.GetMainViewport();
            if (cfg.ChatFrameX < 0 || cfg.ChatFrameY < 0)
            {
                cfg.ChatFrameX = 20;
                cfg.ChatFrameY = MathF.Round(vp.Size.Y - cfg.ChatFrameH - 20);
            }

            var dl = ImGui.GetBackgroundDrawList();
            var min = vp.Pos + new Vector2(cfg.ChatFrameX, cfg.ChatFrameY);
            var max = min + new Vector2(cfg.ChatFrameW, cfg.ChatFrameH);
            if (cfg.ChatFrameAttach && NovaChatBridge.Fresh)
            {
                // follow Blitz Chat's window automatically
                min = NovaChatBridge.Pos;
                max = NovaChatBridge.Pos + NovaChatBridge.Size;
            }
            else if (cfg.ChatFrameAttach && cfg.NovaChatEnabled)
            {
                return; // chat is hidden right now, so hide the frame too
            }
            var frameW = max.X - min.X;
            var op = Math.Clamp(cfg.ChatFrameOpacity, 0f, 1f);
            uint Col(float r, float g, float b, float a) => ImGui.GetColorU32(new Vector4(r, g, b, a * op));

            // faint sphere-pool watermark, centred
            if (cfg.ChatFrameWatermark && !cfg.ChatBackdropEnabled)
            {
                var d = MathF.Min(frameW, max.Y - min.Y) * 0.82f;
                var c = (min + max) / 2f;
                dl.AddImage(Tex("pool_watermark").GetWrapOrEmpty().Handle, c - new Vector2(d / 2f), c + new Vector2(d / 2f),
                    Vector2.Zero, Vector2.One, Col(0.75f, 0.85f, 1f, Math.Clamp(cfg.ChatFrameWatermarkAlpha, 0f, 0.3f)));
            }

            // Proto-Alphabet script band, tiled (never stretched) across the top edge
            if (cfg.ChatFrameScriptBand)
            {
                var s = cfg.ChatFrameBandScale;
                var top = min.Y - TileH * s - 2f;
                dl.PushClipRect(new Vector2(min.X, top), new Vector2(max.X, top + TileH * s), true);
                // plain band across the full width, then whole phrase repeats centred on it (never cut mid-word)
                dl.AddImage(Tex("script_band_plain").GetWrapOrEmpty().Handle, new Vector2(min.X, top), new Vector2(max.X, top + TileH * s),
                    Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
                var tw = TileW * s;
                var n = Math.Max(1, (int)MathF.Floor(frameW / tw));
                var x0 = min.X + (frameW - n * tw + TileTrailingGap * s) / 2f;
                var tex = Tex("script_band").GetWrapOrEmpty().Handle;
                for (var i = 0; i < n; i++)
                    dl.AddImage(tex, new Vector2(x0 + i * tw, top), new Vector2(x0 + (i + 1) * tw, top + TileH * s), Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
                dl.PopClipRect();
            }

            // royal-blue underline and corner brackets
            dl.AddLine(new Vector2(min.X, max.Y + 3), new Vector2(max.X, max.Y + 3), Col(0.13f, 0.27f, 1f, 0.9f), 2f);
            var L = 22f; var bc = Col(0.88f, 0.95f, 1f, 1f); const float t = 2.5f;
            dl.AddLine(min + new Vector2(-4, -4), min + new Vector2(-4 + L, -4), bc, t);
            dl.AddLine(min + new Vector2(-4, -4), min + new Vector2(-4, -4 + L), bc, t);
            dl.AddLine(new Vector2(max.X + 4, min.Y - 4), new Vector2(max.X + 4 - L, min.Y - 4), bc, t);
            dl.AddLine(new Vector2(max.X + 4, min.Y - 4), new Vector2(max.X + 4, min.Y - 4 + L), bc, t);
            dl.AddLine(new Vector2(min.X - 4, max.Y + 4), new Vector2(min.X - 4 + L, max.Y + 4), bc, t);
            dl.AddLine(new Vector2(min.X - 4, max.Y + 4), new Vector2(min.X - 4, max.Y + 4 - L), bc, t);
            dl.AddLine(max + new Vector2(4, 4), max + new Vector2(4 - L, 4), bc, t);
            dl.AddLine(max + new Vector2(4, 4), max + new Vector2(4, 4 - L), bc, t);
        }
    }
}
