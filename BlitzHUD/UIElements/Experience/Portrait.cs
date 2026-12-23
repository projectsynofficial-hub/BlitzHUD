using System.IO;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Utility;
using Dalamud.Bindings.ImGui;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.Configuration
{
    public partial class Defaults
    {
        public const float PortraitX = 0;
        public const float PortraitY = 0;
        public const float PortraitScale = 1f;
        public const bool PortraitCrop = true;
        public const float PortraitCropStart = 140f;
        public const bool PortraitRedWhenDamaged = true;
        public const bool PortraitRedWhenDanger = true;
        public const string PortraitNormalImage = "";
        public const string PortraitHurtImage = "";
        public const string PortraitDangerImage = "";
        public const string PortraitCombatImage = "";
    }

    public partial class Settings
    {
        public float PortraitX { get; set; } = Defaults.PortraitX;
        public float PortraitY { get; set; } = Defaults.PortraitY;
        public float PortraitScale { get; set; } = Defaults.PortraitScale;
        public bool PortraitCrop { get; set; } = Defaults.PortraitCrop;              // the lower half stays inside the ring
        public float PortraitCropStart { get; set; } = Defaults.PortraitCropStart;   // how far down that starts (the frame is 256 high)
        public bool PortraitRedWhenDamaged { get; set; }  = Defaults.PortraitRedWhenDamaged;
        public bool PortraitRedWhenDanger { get; set; } = Defaults.PortraitRedWhenDanger;
        public string PortraitNormalImage { get; set; } = Defaults.PortraitNormalImage;
        public string PortraitHurtImage { get; set; } = Defaults.PortraitHurtImage;
        public string PortraitDangerImage { get; set; } = Defaults.PortraitDangerImage;
        public string PortraitCombatImage { get; set; } = Defaults.PortraitCombatImage;
    }
}

namespace KingdomHeartsPlugin.UIElements.Experience
{
    public static class Portrait
    {
        public static void SetAllPortraits()
        {
            SetPortraitNormal(KingdomHeartsPlugin.Ui.Configuration.PortraitNormalImage);
            SetPortraitHurt(KingdomHeartsPlugin.Ui.Configuration.PortraitHurtImage);
            SetPortraitDanger(KingdomHeartsPlugin.Ui.Configuration.PortraitDangerImage);
            SetPortraitCombat(KingdomHeartsPlugin.Ui.Configuration.PortraitCombatImage);
        }

        public static void SetPortraitNormal(string path)
        {
            PortraitNormal = GetTexture(path);
        }

        public static void SetPortraitHurt(string path)
        {
            PortraitHurt = GetTexture(path);
        }
        public static void SetPortraitDanger(string path)
        {
            PortraitDanger = GetTexture(path);
        }
        public static void SetPortraitCombat(string path)
        {
            PortraitCombat = GetTexture(path);
        }

        private static string GetTexture(string path)
        {
            if (path.IsNullOrEmpty() || !File.Exists(path)) 
            {
                KingdomHeartsPlugin.Pl.Warning($"Could not load image for portrait at: \"{path}\"");
                return "";
            }

            return path;
        }

        public static void Draw(float healthY)
        {
            if (KingdomHeartsPlugin.Ot.LocalPlayer == null) return;

            var drawList = ImGui.GetWindowDrawList();
            var drawPosition = new Vector2(KingdomHeartsPlugin.Ui.Configuration.PortraitX, KingdomHeartsPlugin.Ui.Configuration.PortraitY + healthY * KingdomHeartsPlugin.Ui.Configuration.Scale);
            var damagedAlpha = KingdomHeartsPlugin.Ui.Configuration.PortraitRedWhenDamaged ? KingdomHeartsPlugin.Ui.HealthFrame.DamagedHealthAlpha : 0;
            var realDamagedAlpha = KingdomHeartsPlugin.Ui.HealthFrame.DamagedHealthAlpha;
            var lowHealthAlpha = KingdomHeartsPlugin.Ui.Configuration.PortraitRedWhenDanger ? KingdomHeartsPlugin.Ui.HealthFrame.LowHealthAlpha : 0;
            var dangerStatus = KingdomHeartsPlugin.Ot.LocalPlayer.CurrentHp <= KingdomHeartsPlugin.Ot.LocalPlayer.MaxHp * (KingdomHeartsPlugin.Ui.Configuration.LowHpPercent / 100f);
            var portraitDangerAlpha = KingdomHeartsPlugin.Ui.Configuration.PortraitRedWhenDanger && dangerStatus ? 1 : 0;
            var inCombat = (KingdomHeartsPlugin.Ot.LocalPlayer.StatusFlags & StatusFlags.InCombat) == StatusFlags.InCombat;

            //ImGuiAdditions.TextShadowedDrawList(drawList,24, $"{KingdomHeartsPlugin.Ot.LocalPlayer.StatusFlags}", ImGui.GetItemRectMin() + new Vector2(0,0), new Vector4(1, 1, 1, 1), new Vector4(0,0,0,1));

            if (realDamagedAlpha > 0.595f && PortraitHurt != "")
            {
                Picture(drawList, PortraitHurt, KingdomHeartsPlugin.Ui.Configuration.PortraitScale, drawPosition, ImGui.GetColorU32(new Vector4(1 - lowHealthAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1)));
            }
            else if (dangerStatus && PortraitDanger != "")
            {
                Picture(drawList, PortraitDanger, KingdomHeartsPlugin.Ui.Configuration.PortraitScale, drawPosition, ImGui.GetColorU32(new Vector4(1 - lowHealthAlpha, 1 - portraitDangerAlpha * 0.8f, 1 - portraitDangerAlpha * 0.8f, 1)));
            }
            else if (inCombat && PortraitCombat != "")
            {
                Picture(drawList, PortraitCombat, KingdomHeartsPlugin.Ui.Configuration.PortraitScale, drawPosition, ImGui.GetColorU32(new Vector4(1 - lowHealthAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1)));
            }
            else if (PortraitNormal != "")
            {
                Picture(drawList, PortraitNormal, KingdomHeartsPlugin.Ui.Configuration.PortraitScale, drawPosition, ImGui.GetColorU32(new Vector4(1 - lowHealthAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1 - damagedAlpha - portraitDangerAlpha, 1)));
            }
        }

        private static void Picture(ImDrawListPtr drawList, string path, float scale, Vector2 position, uint color)
        {
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            if (cfg.PortraitCrop) global::KingdomHeartsPlugin.UIElements.Experience.PortraitCrop.Draw(drawList, path, scale, position, position.Y - cfg.PortraitY, color);
            else ImageDrawing.DrawImage(drawList, ImageDrawing.GetSharedTexture(path), scale, position, color);
        }

        /// <summary>Sizes and places the normal picture to fill the ring.</summary>
        public static void FitToRing()
        {
            if (PortraitNormal == "") return;
            var tex = ImageDrawing.GetSharedTexture(PortraitNormal).GetWrapOrEmpty();
            if (tex.Width < 2 || tex.Height < 2) return;
            var (at, scale) = global::KingdomHeartsPlugin.UIElements.Experience.PortraitCrop.Fit(tex.Width, tex.Height);
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            cfg.PortraitX = at.X; cfg.PortraitY = at.Y; cfg.PortraitScale = scale;
        }

        public static void Dispose()
        {
        }


        private static string PortraitNormal { get; set; } = "";
        private static string PortraitHurt { get; set; } = "";
        private static string PortraitDanger { get; set; } = "";
        private static string PortraitCombat { get; set; } = "";
    }
}
