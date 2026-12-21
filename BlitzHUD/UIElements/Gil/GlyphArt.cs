using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Interface.Textures;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Gil
{
    /// <summary>
    /// Shared glyph art for the gil counter and clock. Layout uses fixed sizes (never the live texture size,
    /// which reads as empty while an image is reloading), and every glyph is touched each frame so Dalamud
    /// never unloads one that hasn't been shown recently.
    /// </summary>
    internal static class GlyphArt
    {
        public static readonly Dictionary<string, Vector2> Sizes = new()
        {
            ["background"] = new Vector2(290, 50),
            ["colon"] = new Vector2(18, 40),
            ["comma"] = new Vector2(14, 40),
            ["dot"] = new Vector2(14, 40),
            ["digit_0"] = new Vector2(34, 40),
            ["digit_1"] = new Vector2(34, 40),
            ["digit_2"] = new Vector2(34, 40),
            ["digit_3"] = new Vector2(34, 40),
            ["digit_4"] = new Vector2(34, 40),
            ["digit_5"] = new Vector2(34, 40),
            ["digit_6"] = new Vector2(34, 40),
            ["digit_7"] = new Vector2(34, 40),
            ["digit_8"] = new Vector2(34, 40),
            ["digit_9"] = new Vector2(34, 40),
            ["gil_sign"] = new Vector2(40, 31),
            ["label_AM"] = new Vector2(33, 40),
            ["label_ET"] = new Vector2(30, 40),
            ["label_LT"] = new Vector2(30, 40),
            ["label_PM"] = new Vector2(32, 40),
            ["label_ST"] = new Vector2(31, 40),
        };

        public static ISharedImmediateTexture Tex(string name) =>
            ImageDrawing.GetSharedTexture(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Gil", name + ".png"));

        public static Vector2 Size(string name) => Sizes.TryGetValue(name, out var v) ? v : new Vector2(34, 40);

        /// <summary>Keep every glyph loaded.</summary>
        public static void KeepWarm()
        {
            foreach (var name in Sizes.Keys) Tex(name).GetWrapOrEmpty();
        }
    }
}
