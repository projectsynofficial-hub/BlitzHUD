using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>
    /// The Nova art that used to be a separate Penumbra mod (Blitz Radar minimap), applied by the
    /// plugin as one Penumbra temporary mod. Nothing is imported or written into your Penumbra collections; switching a
    /// part off (or unloading the plugin) removes it again.
    /// </summary>
    internal sealed class PenumbraArt : IDisposable
    {
        private const string Tag = "BlitzHUD.Art";
        private const int Priority = 9000;
        private readonly string _dir;
        private string _applied = "";       // key of the file set Penumbra currently has from us
        private long _next;
        private string? _suffix;
        public string Status { get; private set; } = "Waiting for Penumbra.";

        private static readonly (string game, string file)[] Minimap =
        {
            ("ui/uld/NaviMap.tex", "NaviMap.tex"), ("ui/uld/NaviMap_hr1.tex", "NaviMap_hr1.tex"),
            ("ui/uld/NaviMap_Mask.tex", "NaviMap_Mask.tex"), ("ui/uld/NaviMap_Mask_hr1.tex", "NaviMap_Mask_hr1.tex"),
        };

        public PenumbraArt(string pluginDir) => _dir = Path.Combine(pluginDir, "PenumbraArt");

        public void Reapply() { _next = 0; _applied = "?"; }

        /// <summary>Framework thread. Re-registers when the chosen parts change, and every 30 s in case Penumbra reloaded.</summary>
        public void Update(Settings cfg)
        {
            var map = new Dictionary<string, string>();
            if (cfg.ArtMinimap) foreach (var (g, f) in Minimap) map[g] = Path.Combine(_dir, f);
            var key = string.Join("|", map.Keys.OrderBy(k => k));

            var now = Environment.TickCount64;
            if (key == _applied && now < _next) return;
            _next = now + (key == _applied ? 30000 : 3000);

            var pi = KingdomHeartsPlugin.Pi;
            if (map.Count == 0)
            {
                if (_applied.Length > 0 || _applied == "?") Remove();
                _applied = ""; Status = "Off: the game's minimap (or your own mods) shows instead.";
                return;
            }
            var missing = map.Values.Where(p => !File.Exists(p)).ToList();
            if (missing.Count > 0) { Status = "Missing art files: " + string.Join(", ", missing.Select(Path.GetFileName)) + ". Rebuild Blitz HUD."; return; }

            try
            {
                int result;
                try
                {
                    _suffix = ".V5";
                    result = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll" + _suffix).InvokeFunc(Tag, map, string.Empty, Priority);
                }
                catch
                {
                    _suffix = "";
                    result = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll" + _suffix).InvokeFunc(Tag, map, string.Empty, Priority);
                }
                if (result == 0 || result == 1)
                {
                    _applied = key;
                    Status = "Blitz Radar minimap applied through Penumbra. Change zones or relog if the old look is still cached.";
                }
                else Status = $"Penumbra refused the Blitz art (code {result}).";
            }
            catch (Exception ex) { Status = "Waiting for Penumbra: " + ex.Message; }
        }

        private void Remove()
        {
            try
            {
                KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll" + (_suffix ?? ".V5")).InvokeFunc(Tag, Priority);
            }
            catch { /* Penumbra not loaded: nothing to remove */ }
        }

        public void Dispose() { if (_applied.Length > 0) Remove(); }
    }
}
