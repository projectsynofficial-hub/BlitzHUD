using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Clock
{
    /// <summary>
    /// Unread mail, the way Final Fantasy X labels small things on screen: a sealed letter on a black strip that thins out over a
    /// fine line, and how many in orange gold. Only there while something's unread. When a letter comes in, a gold light runs along
    /// the line and the letter lifts once; after that it sits still.
    /// </summary>
    internal sealed unsafe class MailNotice
    {
        // in the picture (Textures/Gil/mail_1x.png, and twice the size in mail_2x.png)
        private const float SheetW = 176f, SheetH = 96f, W = 176f, H = 44f, Arrive = 1600f;

        /// <summary>Shown with a number in it while its settings are being changed.</summary>
        public static bool Preview;

        private int _was = -1;
        private long _cameAt = -100000;
        private bool _previewWas;

        private static int Unread()
        {
            var info = InfoModule.Instance();
            if (info == null) return 0;
            var mail = (InfoProxyLetter*)info->GetInfoProxyById(InfoProxyId.Letter);
            return mail == null ? 0 : mail->NumNewLetters;
        }

        /// <summary>Who the unread ones are from, when the game has the letters themselves (it only fetches them at a mailbox).</summary>
        private static string From(int unread)
        {
            var mail = (InfoProxyLetter*)InfoModule.Instance()->GetInfoProxyById(InfoProxyId.Letter);
            var names = new List<string>(); var found = 0;
            foreach (ref var l in mail->Letters)
            {
                if (l.Timestamp == 0 || l.Read) continue;
                found++;
                var who = l.SenderString;
                if (!string.IsNullOrWhiteSpace(who) && !names.Contains(who)) names.Add(who);
            }
            if (found != unread || names.Count == 0) return "";
            return "From " + (names.Count > 4 ? string.Join(", ", names.GetRange(0, 4)) + " and others" : string.Join(", ", names));
        }

        public void Draw()
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            if (!cfg.MailEnabled || KingdomHeartsPlugin.Ot.LocalPlayer == null) { Preview = false; return; }
            var real = Unread();
            // (what was waiting when you logged in lights it up too, but not each new area)
            if (real > Math.Max(_was, 0)) _cameAt = Environment.TickCount64;
            _was = real;
            if (Preview && !_previewWas) _cameAt = Environment.TickCount64;
            _previewWas = Preview;
            var count = Preview && real == 0 ? 2 : real;
            var s = cfg.MailScale;
            var tex = ImageDrawing.GetSharedTexture(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Gil", s > 1.15f ? "mail_2x.png" : "mail_1x.png")).GetWrapOrEmpty();
            if (count <= 0 || KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var size = new Vector2(W, H) * s;
            var view = ImGui.GetMainViewport();
            var at = cfg.MailX < 0 || cfg.MailY < 0 ? Home(size, view.Size) : new Vector2(cfg.MailX, cfg.MailY);
            at = new Vector2(MathF.Round(at.X), MathF.Round(at.Y));

            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowPos(view.Pos + at, ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            var open = ImGui.Begin("Blitz Mail", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysAutoResize |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs);
            if (open)
            {
                ImGui.Dummy(size);
                var o = ImGui.GetItemRectMin();
                var dl = ImGui.GetWindowDrawList();
                void Part(float x, float y, float w, float h, Vector2 to, float grow = 1f)
                {
                    var half = new Vector2(w, h) * s / 2f; var mid = o + to * s + half;
                    dl.AddImage(tex.Handle, mid - half * grow, mid + half * grow, new Vector2(x / SheetW, y / SheetH), new Vector2((x + w) / SheetW, (y + h) / SheetH));
                }

                var t = (Environment.TickCount64 - _cameAt) / Arrive;   // 0 it just came, 1 settled
                Part(0, 0, W, H, Vector2.Zero);
                if (t is >= 0f and < 1f) Light(dl, o, s, t);
                var digits = count.ToString();
                for (var i = 0; i < digits.Length; i++) Part(48 + (digits[i] - '0') * 13, 48, 13, 28, new Vector2(94 + i * 11.4f, 5));
                var lift = t is >= 0f and < 0.35f ? MathF.Sin(t / 0.35f * MathF.PI) : 0f;
                Part(0, 48, 44, 44, new Vector2(-1, -1 - 2f * lift), 1f + 0.12f * lift);

                if (ImGui.IsMouseHoveringRect(o, o + new Vector2(120f, 36f) * s, false) && !ImGui.GetIO().WantCaptureMouse)
                {
                    var from = real > 0 ? From(real) : "";
                    ImGui.SetTooltip($"{count} unread {(count == 1 ? "letter" : "letters")}{(from != "" ? "\n" + from : "")}");
                }
            }
            ImGui.End();
            ImGui.PopStyleVar(2);
        }

        /// <summary>A gold light that runs out along the line and fades, brightest at its middle.</summary>
        private static void Light(ImDrawListPtr dl, Vector2 o, float s, float t)
        {
            var run = 1f - (1f - t) * (1f - t);
            var fade = MathF.Min(1f, t * 8f) * (1f - t);
            var mid = o + new Vector2(30f + 110f * run, 33f) * s;
            void Glow(float half, float tall, Vector4 c)
            {
                uint on = ImGui.GetColorU32(c with { W = c.W * fade }), off = ImGui.GetColorU32(c with { W = 0f });
                var x0 = MathF.Max(mid.X - half * s, o.X + 28f * s);
                Vector2 h = new(0, tall * s / 2f);
                dl.AddRectFilledMultiColor(new Vector2(x0, mid.Y) - h, mid + h, off, on, on, off);
                dl.AddRectFilledMultiColor(mid - h, new Vector2(mid.X + half * s, mid.Y) + h, on, off, off, on);
            }
            Glow(46f, 5f, new Vector4(1f, 0.55f, 0.08f, 0.45f));
            Glow(40f, 2f, new Vector4(1f, 0.80f, 0.30f, 1f));
            Glow(16f, 1f, new Vector4(1f, 0.97f, 0.80f, 1f));
        }

        /// <summary>
        /// Until it's put somewhere: under the clock (over it, when that's at the bottom of the screen; left of it, when the minimap is in
        /// the way), or beside the minimap without one.
        /// </summary>
        private static Vector2 Home(Vector2 size, Vector2 screen)
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            Vector2 at;
            var map = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            var box = map != null && map->RootNode != null && map->IsVisible
                ? (Min: new Vector2(map->RootNode->ScreenX, map->RootNode->ScreenY), Size: new Vector2(map->RootNode->Width * map->RootNode->ScaleX, map->RootNode->Height * map->RootNode->ScaleY))
                : (Min: Vector2.Zero, Size: Vector2.Zero);
            if (cfg.ClockEnabled && cfg.ClockX >= 0 && cfg.ClockY >= 0)
            {
                var c = cfg.ClockScale;
                var under = cfg.ClockY + (50f + (cfg.ClockShowWorld ? 20f : 0f)) * c + 4f;
                at = new Vector2(cfg.ClockX + 66f * c, under + size.Y > screen.Y ? cfg.ClockY - size.Y - 2f : under);
                if (box.Size.X > 0f && at.X < box.Min.X + box.Size.X && at.X + size.X > box.Min.X && at.Y < box.Min.Y + box.Size.Y && at.Y + size.Y > box.Min.Y)
                    at = new Vector2(cfg.ClockX + 40f * c - size.X, cfg.ClockY + 25f * c - size.Y / 2f);
            }
            else if (box.Size.X <= 0f) at = new Vector2(screen.X - size.X - 20f, 40f);
            else
            {
                var left = box.Min.X - size.X + 40f;
                at = new Vector2(left > 0f ? left : box.Min.X + box.Size.X, box.Min.Y + box.Size.Y - size.Y);
            }
            return Vector2.Clamp(at, Vector2.Zero, Vector2.Max(Vector2.Zero, screen - size));
        }
    }
}
