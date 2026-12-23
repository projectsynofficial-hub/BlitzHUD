using System;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>Settings for the command menu, target gauge, lock-on reticles and target sounds (from KH Command UI by Ria).</summary>
    [Serializable]
    public sealed class CommandUiSettings
    {
        // command menu (hotbars 1-4)
        public bool ShowCommand = true;
        public float X = 64, Y = 500, BarGap = 0;
        public int SelectedRow = 0;
        public bool FollowHotbarPulse = true;
        public bool ShowSelector = true;

        // target gauge
        public bool ShowTarget = true;
        public float TargetX = 800, TargetY = 100, TargetWidth = 300, TargetScale = 1;
        public bool AdaptiveStocks = true;
        public int HpPerStock = 250000, MaxStocks = 10;
        public bool ShowRawHp = false;
        public bool ShowTargetStatuses = true, OnlyMyStatuses = false;
        public bool ShowTargetCast = true;
        public float TargetStatusScale = 1f;

        // lock-on reticles
        public bool ShowLockOn = true, ShowSoftTarget = true, AnimateLockOn = true;
        public bool ReticleScope = true, ReticleRange = true;
        public float LockSize = 24, LockHeight = 1.15f, LockBossHeight = .35f;
        public bool CentreOnBody = true;
        public bool ScaleReticleWithDistance = true;
        public float LockMaxScale = 1.7f, LockReferenceHeight = 100f;

        // native target art + sounds
        public bool HideNativeRing = true, HideNativeArrow = true;
        public bool PlayTargetSounds = true, PlaySoftTargetSounds = false;
        public float TargetSoundVolume = .55f;
    }
}
