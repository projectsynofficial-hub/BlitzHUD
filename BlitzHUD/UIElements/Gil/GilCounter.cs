using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.Game;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Gil
{
    /// <summary>
    /// Blitzball-broadcast style gil counter (score bug): fading strip, Proto-Alphabet gil sign,
    /// orange-gold digits and a token. Counts up/down briefly when the amount changes.
    /// </summary>
    internal class GilCounter
    {
        // Layout in texture pixels (before scale)
        private const float DigitsRight = 268f;
        private const float DigitsTop = 5f;
        private const float SignGap = 4f;
        private const float DigitPad = 5f;  // glow padding baked into each digit/comma image
        private const float SignPad = 4f;   // glow padding baked into the sign image

        private double _shown = -1;

        private static ISharedImmediateTexture Tex(string name) => GlyphArt.Tex(name);

        private static unsafe long ReadGil()
        {
            var inv = InventoryManager.Instance();
            if (inv == null) return -1;
            return inv->GetInventoryItemCount(1); // item 1 = Gil
        }

        public void Draw()
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            if (!cfg.GilEnabled) return;

            GlyphArt.KeepWarm();
            var gil = ReadGil();
            if (gil < 0) return;

            // Short count animation toward the real value
            if (_shown < 0) _shown = gil;
            var diff = gil - _shown;
            if (Math.Abs(diff) < 1) _shown = gil;
            else _shown += diff * Math.Min(1.0, 10.0 * KingdomHeartsPlugin.UiSpeed);

            var drawList = ImGui.GetWindowDrawList();
            var s = cfg.GilScale;
            var origin = new Vector2(cfg.GilPositionX, cfg.GilPositionY);

            HudMirror.RunStart(drawList);   // the whole gil counter stays readable
            var bgSize = GlyphArt.Size("background");
            ImageDrawing.DrawImage(drawList, Tex("background"), new Vector4(origin.X, origin.Y, bgSize.X * s, bgSize.Y * s));

            var text = ((long)Math.Round(_shown)).ToString("N0", CultureInfo.InvariantCulture);
            var x = origin.X + DigitsRight * s;
            var y = origin.Y + DigitsTop * s;

            for (var i = text.Length - 1; i >= 0; i--)
            {
                var ch = text[i];
                var name = ch == ',' ? "comma" : "digit_" + ch;
                var w = GlyphArt.Size(name);
                // place so the glyph area (image minus padding) ends at x
                var imgX = x - (w.X - DigitPad) * s;
                ImageDrawing.DrawImage(drawList, Tex(name), new Vector4(imgX, y, w.X * s, w.Y * s));
                x = imgX + DigitPad * s;
            }

            var sw = GlyphArt.Size("gil_sign");
            var signX = x - (sw.X - SignPad + SignGap) * s;
            ImageDrawing.DrawImage(drawList, Tex("gil_sign"), new Vector4(signX, y + 5f * s, sw.X * s, sw.Y * s));
            HudMirror.RunEnd(drawList);
        }
    }
}
