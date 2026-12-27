using System;
using Dalamud.Configuration;
using Dalamud.Plugin;
using KingdomHeartsPlugin.Enums;

namespace KingdomHeartsPlugin.Configuration
{
    [Serializable]
    public partial class Settings : IPluginConfiguration
    {
        public int Version { get; set; } = 0;

        #region General
        public bool Locked { get; set; } = Defaults.Locked;
        public bool Enabled { get; set; } = Defaults.Enabled;
        public bool HideWhenNpcTalking { get; set; } = Defaults.HideWhenNpcTalking;
        public float Scale { get; set; } = Defaults.Scale;
        public string TextFormatCulture = Defaults.TextFormatCulture;
        #endregion

        #region HP
        public bool HpBarEnabled { get; set; } = Defaults.HpBarEnabled;
        public float HpValueTextPositionX { get; set; } = Defaults.HpValueTextPositionX;
        public float HpValueTextPositionY { get; set; } = Defaults.HpValueTextPositionY;
        public float HpValueTextSize { get; set; } = Defaults.HpValueTextSize;
        public int HpValueTextAlignment { get; set; } = Defaults.HpValueTextAlignment;
        public NumberFormatStyle HpValueTextStyle { get; set; } = Defaults.HpValueTextStyle;
        public float HpDamageWobbleIntensity { get; set; } = Defaults.HpDamageWobbleIntensity;
        public int HpForFullRing { get; set; } = Defaults.HpForFullRing;
        public int MaximumHpForMaximumLength { get; set; } = Defaults.MaximumHpForMaximumLength;
        public int MinimumHpForLength { get; set; } = Defaults.MinimumHpForLength;
        public float HpPerPixelLongBar { get; set; } = Defaults.HpPerPixelLongBar;
        public int PvpHpForFullRing { get; set; } = Defaults.PvpHpForFullRing;
        public int PvpMaximumHpForMaximumLength { get; set; } = Defaults.PvpMaximumHpForMaximumLength;
        public int PvpMinimumHpForLength { get; set; } = Defaults.PvpMinimumHpForLength;
        public float PvpHpPerPixelLongBar { get; set; } = Defaults.PvpHpPerPixelLongBar;
        public float LowHpPercent { get; set; } = Defaults.LowHpPercent;
        public bool ShowHpRecovery { get; set; } = Defaults.ShowHpRecovery;
        public bool HpNameGlyphs { get; set; } = true;
        public int HpMirror { get; set; } = 0;   // 0 normal, 1 left-right, 2 up-down, 3 both
        public string HpNameText { get; set; } = "";
        public bool ShowHpVal { get; set; } = Defaults.ShowHpVal;
        #endregion

        #region Resource
        public bool ResourceBarEnabled { get; set; } = Defaults.ResourceBarEnabled;
        public float ResourceBarPositionX { get; set; } = Defaults.ResourceBarPositionX;
        public float ResourceBarPositionY { get; set; } = Defaults.ResourceBarPositionY;
        public float ResourceTextPositionX { get; set; } = Defaults.ResourceTextPositionX;
        public float ResourceTextPositionY { get; set; } = Defaults.ResourceTextPositionY;
        public float ResourceTextSize { get; set; } = Defaults.ResourceTextSize;
        public NumberFormatStyle ResourceTextStyle { get; set; } = Defaults.ResourceTextStyle;
        public int ResourceTextAlignment { get; set; } = Defaults.ResourceTextAlignment;
        public int MaximumMpLength { get; set; } = Defaults.MaximumMpLength;
        public int MinimumMpLength { get; set; } = Defaults.MinimumMpLength;
        public float MpPerPixelLength { get; set; } = Defaults.MpPerPixelLength;
        public float GpPerPixelLength { get; set; } = Defaults.GpPerPixelLength;
        public int MaximumGpLength { get; set; } = Defaults.MaximumGpLength;
        public int MinimumGpLength { get; set; } = Defaults.MinimumGpLength;
        public float CpPerPixelLength { get; set; } = Defaults.CpPerPixelLength;
        public int MaximumCpLength { get; set; } = Defaults.MaximumCpLength;
        public int MinimumCpLength { get; set; } = Defaults.MinimumCpLength;
        public bool TruncateMp { get; set; } = Defaults.TruncateMp;
        public bool ShowResourceVal { get; set; } = Defaults.ShowResourceVal;
        #endregion

        #region Limit Break

        public bool LimitBarEnabled { get; set; } = Defaults.LimitBarEnabled;
        public bool LimitGaugeAlwaysShow { get; set; } = Defaults.LimitGaugeAlwaysShow;
        public bool LimitGaugeDiadem { get; set; } = Defaults.LimitGaugeDiadem;
        public float LimitGaugePositionX { get; set; } = Defaults.LimitGaugePositionX;
        public float LimitGaugePositionY { get; set; } = Defaults.LimitGaugePositionY;

        #endregion

        #region Gil Counter

        public bool GilEnabled { get; set; } = Defaults.GilEnabled;
        public float GilPositionX { get; set; } = Defaults.GilPositionX;
        public float GilPositionY { get; set; } = Defaults.GilPositionY;
        public float GilScale { get; set; } = Defaults.GilScale;

        #endregion

        #region Clock

        public bool ClockEnabled { get; set; } = true;
        public bool ClockShowWorld { get; set; } = true;
        public bool ClockHideServerBar { get; set; } = false;
        public bool Clock24h { get; set; } = false;
        public int ClockDefaultMode { get; set; } = 0; // 0 = ET, 1 = LT, 2 = ST
        public float ClockScale { get; set; } = 1f;
        public float ClockX { get; set; } = -1f;
        public float ClockY { get; set; } = -1f;

        public bool MailEnabled { get; set; } = true;   // the letter that shows while you have unread mail
        public float MailScale { get; set; } = 1f;
        public float MailX { get; set; } = -1f;          // -1: by the clock, or the minimap without one
        public float MailY { get; set; } = -1f;

        #endregion

        #region Chat Frame

        public bool ChatFrameEnabled { get; set; } = true;
        public float ChatFrameX { get; set; } = -1f;
        public float ChatFrameY { get; set; } = -1f;
        public float ChatFrameW { get; set; } = 620f;
        public float ChatFrameH { get; set; } = 330f;
        public float ChatFrameOpacity { get; set; } = 1f;
        public bool ChatFrameScriptBand { get; set; } = true;
        public float ChatFrameBandScale { get; set; } = 1f;
        public bool ChatFrameWatermark { get; set; } = true;
        public float ChatFrameWatermarkAlpha { get; set; } = 0.07f;
        public bool ChatFrameAttach { get; set; } = true;
        public bool NovaChatEnabled { get; set; } = true;
        public bool ChatBackdropEnabled { get; set; } = true;
        public float ChatBackdropAlpha { get; set; } = 0.6f;
        public float ChatBackdropShade { get; set; } = 0.45f;

        #endregion

        #region Command menu & target HUD

        public global::KingdomHeartsPlugin.UIElements.Command.CommandUiSettings Command { get; set; } = new();

        #endregion

        #region Nova art applied through Penumbra

        public bool ArtMinimap { get; set; } = true;

        #endregion

        #region Minimap match clock

        public bool MatchClockEnabled { get; set; } = true;
        public bool MapWindowTheme { get; set; } = true;   // the big map (M) in the Blitz theme
        public bool MapRecolor { get; set; } = true;       // ...and the parchment map picture itself in deep blue
        public int MinimapStyle { get; set; } = 3;         // map pictures: 0 the game's parchment, 1 bright blue, 2 Blue Blitz, 3 Final Fantasy X
        public bool MapLight { get; set; } = true;          // the light on the maps that shows which way your camera faces
        public bool MinimapCompass { get; set; } = true;    // N E S W and the circle around the minimap
        public bool MinimapFrame { get; set; } = true;      // the border around the minimap
        public bool MinimapFfxPointer { get; set; } = true; // FFX look: your arrow as a yellow pointer in a pink ring
        public float MinimapScale { get; set; } = 0f;        // minimap size from dragging its corner (0 = the HUD Layout size)
        public float MatchClockScale { get; set; } = 1f;
        public float MatchClockX { get; set; } = 0f;
        public float MatchClockY { get; set; } = 0f;
        public bool MatchClockCoords { get; set; } = true;
        public float CoordsX { get; set; } = 0f;
        public float CoordsY { get; set; } = 0f;
        public bool MapWeather { get; set; } = true;
        public float WeatherX { get; set; } = 0f;
        public float WeatherY { get; set; } = 0f;
        public float MapSideGap { get; set; } = 2f;
        public float MapFrameRatio { get; set; } = .83f;

        #endregion

        #region Command dock & XP

        public bool DockEnabled { get; set; } = true;
        public bool DockZigZag { get; set; } = true;
        public bool DockCodes { get; set; } = true;
        public float DockNodeScale { get; set; } = 1f;
        public float DockMenuGap { get; set; } = 8f;
        public bool XpEnabled { get; set; } = true;
        public float XpScale { get; set; } = 1f;

        #endregion

        #region Hotbars

        public bool HotbarRails { get; set; } = true;
        public float HotbarRailScale { get; set; } = 1f;
        public bool HotbarStack { get; set; } = false;
        public float HotbarStackX { get; set; } = 64f;
        public float HotbarStackY { get; set; } = 500f;
        public float HotbarStackGap { get; set; } = 4f;
        public float HotbarSlide { get; set; } = 14f;
        public bool HotbarHeader { get; set; } = true;
        public float HotbarHeaderX { get; set; } = 0f;          // how far the tab has been dragged from its spot above the top slab
        public float HotbarHeaderY { get; set; } = 0f;
        public bool HotbarHeaderLocked { get; set; } = false;
        public string Emblem1 { get; set; } = "";
        public string Emblem2 { get; set; } = "";
        public string Emblem3 { get; set; } = "";
        public string Emblem4 { get; set; } = "";

        #endregion

        #region Party list

        public bool PartyEnabled { get; set; } = true;
        public bool AllianceEnabled { get; set; } = true;
        public bool PartyShowMp { get; set; } = true;
        public bool PartyShowCast { get; set; } = true;
        public bool PartyShowStatuses { get; set; } = true;
        public int PartyMaxStatuses { get; set; } = 10;
        public float PartySize { get; set; } = 1f;
        public bool PartyFirstNameOnly { get; set; } = true;
        public float PartyIconScale { get; set; } = 1f;
        public float PartyStripWidth { get; set; } = 150f;
        public bool PartyBarsByMaxHp { get; set; } = true;

        #endregion

        #region Quest Tracker

        public bool TrackerEnabled { get; set; } = true;
        public bool MsqBannerEnabled { get; set; } = true;
        public float TrackerTextScale { get; set; } = 1.05f;
        public float TrackerPanelOpacity { get; set; } = 0.55f;
        public float TrackerIconScale { get; set; } = 1.3f;
        public bool TrackerIconGlow { get; set; } = true;
        public string TrackerMsqIconPath { get; set; } = "";

        #endregion

        #region Sphere Bubbles

        public bool BubblesEnabled { get; set; } = true;
        public bool BubbleSay { get; set; } = true;
        public bool BubbleParty { get; set; } = true;
        public bool BubbleTell { get; set; } = true;
        public bool BubbleCwls { get; set; } = true;
        public bool BubbleEmote { get; set; } = true;
        public bool BubbleSelf { get; set; } = true;
        public bool BubbleTags { get; set; } = true;
        public bool BubbleNames { get; set; } = true;
        public bool BubbleQuotes { get; set; } = true;
        public bool BubbleAsteriskItalic { get; set; } = true;
        public float BubbleRange { get; set; } = 25f;
        public float BubbleSeconds { get; set; } = 5f;
        public float BubbleFontPx { get; set; } = 18f;
        public float BubbleMaxWidth { get; set; } = 300f;
        public float BubbleOpacity { get; set; } = 0.95f;
        public float BubbleHeight { get; set; } = 0f;

        #endregion

        #region Experience
        
        public bool ExpBarEnabled { get; set; } = Defaults.ExpBarEnabled;
        public bool ExpValueTextEnabled { get; set; } = Defaults.ExpValueTextEnabled;
        public float ExpValueTextSize { get; set; } = Defaults.ExpValueTextSize;
        public int ExpValueTextAlignment { get; set; } = Defaults.ExpValueTextAlignment;
        public NumberFormatStyle ExpValueTextFormatStyle { get; set; } = Defaults.ExpValueTextFormatStyle;
        public float ExpValueTextPositionX { get; set; } = Defaults.ExpValueTextPositionX;
        public float ExpValueTextPositionY { get; set; } = Defaults.ExpValueTextPositionY;

        #endregion

        #region ClassInfo

        public bool LevelEnabled { get; set; } = Defaults.LevelEnabled;
        public bool ClassIconEnabled { get; set; } = Defaults.ClassIconEnabled;

        #endregion

        // the below exist just to make saving less cumbersome

        [NonSerialized]
        private IDalamudPluginInterface _pluginInterface = null!;

        public void Initialize(IDalamudPluginInterface pluginInterface)
        {
            this._pluginInterface = pluginInterface;
            _saved = Now();
        }

        public void Save()
        {
            this._pluginInterface.SavePluginConfig(this);
            _saved = Now();
        }

        [NonSerialized]
        private string _saved = "";

        /// <summary>Saves if anything is different from what was last saved, so a change never depends on the Save button.</summary>
        public void SaveIfChanged()
        {
            if (Now() != _saved) Save();
        }

        /// <summary>Every setting and its value, to compare.</summary>
        private string Now()
        {
            var s = new System.Text.StringBuilder();
            Add(s, this, 0);
            return s.ToString();
        }

        /// <summary>One value, or everything inside a group or list of them.</summary>
        private static void Add(System.Text.StringBuilder s, object? v, int depth)
        {
            if (v == null || v is string || v.GetType().IsPrimitive || v.GetType().IsEnum || depth > 4) { s.Append(v).Append('\n'); return; }
            if (v is System.Collections.IEnumerable list) { foreach (var x in list) Add(s, x, depth + 1); s.Append(";\n"); return; }
            foreach (var p in v.GetType().GetProperties()) if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) { s.Append(p.Name).Append('='); Add(s, p.GetValue(v), depth + 1); }
            foreach (var f in v.GetType().GetFields()) if (!f.IsStatic && f.Name != "SelectedRow") {   /* (changes with every hotbar switch: saved on closing) */ s.Append(f.Name).Append('='); Add(s, f.GetValue(v), depth + 1); }
        }
    }
}
