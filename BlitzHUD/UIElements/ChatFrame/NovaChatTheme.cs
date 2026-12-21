using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Chat
{
    /// <summary>Built-in "Blitzball Broadcast" style for Blitz Chat (no importing needed).</summary>
    public static class NovaChatTheme
    {
        public const string Name = "Blitzball Broadcast";
        private const string Serialized = "DS1H4sIADliKGsC/52WSXPaMBSA/0pGZ8pY3iS4hdCGQ5LJJOmkyU0YxagYyzWGLB3+e2UttuwQsHsBW36f3v6kvyAlawrG4IbvyNm3s0nCio85SZKzSc7JIiKbAgzAjuZgDAeAiN+hMwBzMP4LfokX8fwExng/ABEYO+WnRSkSDADVIkrCGQZC5kVuEmvJpd6M6Xcy1wu/NRpK1BPgCozd8kuiRddaAksJX0ikeiWoVrhe8eWKK1aypkli5Y/4IFWW7kkNG62pMAtbvbATO5X/r/r9TZvybjYdBpanH59UEaKXvMorYmJGFk3xAXiWv48apcc/vxz9HPGk/P5A34rK1JEzwtpa9fgsH33oSkyERIAlMWUbMk9oZd8wdLyR8RM7viZRiEOLfGTpgr9O4opyXWSiA5EbaMrHoafMHOJQYBdLlixq6qA3tzzbZtbOUNqsdnZcvbHnIbPxCAlowvNFWcGaQb5xAUEPGechCo0xQcXcL4nw5GuLhkEp+yMXPWQZJWJkjHKQE2oNLoRYUwjX1IyL7rIi7MioPNXOKZdMhLV5Gj6PCrajdTTqvELseybOCPsmHGUfPLAioX1iGNRQW6HMpkLdoEqsg4ynI1yzFzxJSLaxfD2luUzeNU23E5L3tfc+yoW6eQM8mRevQV7mZN65aPxPaDuxp3ZA7Q0asZZjStIYBoZ2A2h8lv1Do9U1yVddENWp9wkTVW45WjOq0xXjBZ6lp4a6W6jUTbZFwdM6kS4MNeKGoUGQXFUhCSqoHU0op8+T6g3HjDBslXqFtmvW87y2Vml7ZeaMEntenDRTDgEF9TYTV2gPM02N04zkpOB5Rwg3oKapJ+oL22TftN/RDfuglznLOjeD18D+p5VqulcfyVln9f3JYaPk++ddK2pn/VStGQN/pi882vYZprhNtlWHPjKqZcM/q1Meu7bqKY9WLI1vc7pj9LVj4YU1+H2dFe+dhzksj/yEF1cspZuO6Vc1V1Fflfmh+VajM7YpeCwO2Y5zUQa3AfZoL33fKm9aahTY8Tl+wkID6vtKkfM07twnYZO+YvGy6NWiEr6z73oHb2212HliFEApCVWl6C0dX98772lCo4Iu7EAcrTB5/E5zEk9znj2QPKZF94PzhuxmwvXEcr9DvgSlLrqiqj/hB5xDLWbK1rZ75mKCK2VWnK/5giSKbGKOKY7qLg4NF+z3+3/sZeU73w0AAA==";
        private static StyleModel? _cached;

        /// <summary>Our built-in style when that name is chosen, otherwise a style saved in /xlstyle with that name.</summary>
        public static StyleModel? Find(string? name)
        {
            if (name == null) return null;
            if (name == Name)
            {
                try { return _cached ??= StyleModel.Deserialize(Serialized); }
                catch { return null; }
            }
            return StyleModel.GetConfiguredStyles()?.FirstOrDefault(s => s.Name == name);
        }
    }

    /// <summary>Blitz Chat reports its window rectangle here so the Chat Frame can attach to it.</summary>
    public static class NovaChatBridge
    {
        public static Vector2 Pos { get; private set; }
        public static Vector2 Size { get; private set; }
        public static long LastReport { get; private set; }

        public static void Report(Vector2 pos, Vector2 size)
        {
            Pos = pos;
            Size = size;
            LastReport = Environment.TickCount64;
        }

        /// <summary>Draws the underwater backdrop inside the chat window, behind the text (cover-fit, never stretched).</summary>
        public static void DrawBackdrop(Vector2 pos, Vector2 size)
        {
            var cfg = KingdomHeartsPlugin.Ui?.Configuration;
            if (cfg == null || !cfg.ChatBackdropEnabled || size.X < 2 || size.Y < 2) return;

            var tex = ImageDrawing.GetSharedTexture(System.IO.Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "ChatFrame", "backdrop.png"));
            var wrap = tex.GetWrapOrEmpty();
            const float imgW = 1280f, imgH = 635f;                 // backdrop.png size
            var winAspect = size.X / size.Y; var imgAspect = imgW / imgH;
            Vector2 uv0, uv1;
            if (winAspect > imgAspect) { var h = imgAspect / winAspect; uv0 = new Vector2(0, 0); uv1 = new Vector2(1, h); }       // keep the light rays at the top
            else { var w = winAspect / imgAspect; uv0 = new Vector2((1 - w) / 2, 0); uv1 = new Vector2((1 + w) / 2, 1); }

            var dl = ImGui.GetBackgroundDrawList(); // behind every window, so tabs, buttons and text are never covered
            var a = System.Math.Clamp(cfg.ChatBackdropAlpha, 0f, 1f);
            var shade = System.Math.Clamp(cfg.ChatBackdropShade, 0f, 0.9f);
            // deep-water base so the window is see-through but never washed out
            dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(0.01f, 0.03f, 0.10f, a * 0.55f)));
            dl.AddImage(wrap.Handle, pos, pos + size, uv0, uv1, ImGui.GetColorU32(new Vector4(1, 1, 1, a)));
            // readability: darker toward the bottom where the newest lines and the input sit
            var top = ImGui.GetColorU32(new Vector4(0.01f, 0.03f, 0.12f, shade * a * 0.6f));
            var bot = ImGui.GetColorU32(new Vector4(0.01f, 0.03f, 0.12f, System.Math.Min(0.95f, shade * a * 1.4f)));
            dl.AddRectFilledMultiColor(pos, pos + size, top, top, bot, bot);
        }

        /// <summary>True while the backdrop is switched on (the chat window then drops its own background colour).</summary>
        public static bool BackdropOn => KingdomHeartsPlugin.Ui?.Configuration is { ChatBackdropEnabled: true };

        /// <summary>True if the chat window was drawn within the last half second.</summary>
        public static bool Fresh => Environment.TickCount64 - LastReport < 500;
    }
}
