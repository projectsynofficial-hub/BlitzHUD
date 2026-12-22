using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// FFX slate-blue maps done properly: the map pictures themselves are redrawn, not tinted. Each map file the
    /// big map or minimap shows is read from the game, turned into a two-tone slate blue by its brightness (light
    /// ground pale blue, dark edges deep blue, tan and green alike), and swapped in through one Penumbra temporary
    /// mod. A tint can only scale each colour channel, which is why tan stayed tan; this doesn't have that limit.
    /// The work happens off the game thread, once per map; the last dozen maps are kept.
    /// </summary>
    internal sealed class MapRecolorArt : IDisposable
    {
        private const string Tag = "BlitzHUD.MapColour";
        private const int Priority = 9002;
        private const int Keep = 12;
        private readonly Dictionary<string, string> _done = new();        // game path -> file on disk
        private readonly List<string> _order = new();
        private readonly HashSet<string> _working = new();
        private readonly HashSet<string> _failed = new();
        private bool _registered;
        private string _style = "";
        private string _status = "";
        public string Status
        {
            get => _status;
            private set
            {
                if (value == _status) return;
                _status = value;
                try
                {
                    var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "map-log.txt"), $"{DateTime.Now:HH:mm:ss}  {value}{Environment.NewLine}");
                }
                catch { /* logging only */ }
            }
        }

        /// <summary>True once this game path has been swapped (so the node tint must stay off for it).</summary>
        public bool IsSwapped(string gamePath) { lock (_done) return _registered && _done.ContainsKey(gamePath); }

        /// <summary>Framework thread: make sure this map file gets redrawn (style 2 = FFX slate, 1 = bright blue).</summary>
        public void Want(string gamePath, int style)
        {
            if (string.IsNullOrEmpty(gamePath) || !gamePath.StartsWith("ui/map/")) return;
            var st = style + "v4";   // v3: back to the picture that gave the look you picked (older files are redrawn)
            if (!_loaded) LoadSaved(st);
            if (st != _style)   // a different look: start over
            {
                lock (_done) { _done.Clear(); _order.Clear(); }
                _failed.Clear();
                _style = st;
                Remove();
            }
            lock (_done) { if (_done.ContainsKey(gamePath)) return; }
            if (_working.Contains(gamePath) || _failed.Contains(gamePath)) return;
            _working.Add(gamePath);
            Status = $"Redrawing {gamePath}...";
            var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour");
            Task.Run(() =>
            {
                string? file = null; string err = "";
                try { file = Make(gamePath, dir, style); }
                catch (Exception ex) { err = ex.Message; }
                KingdomHeartsPlugin.Fw.RunOnFrameworkThread(() =>
                {
                    _working.Remove(gamePath);
                    if (file == null) { _failed.Add(gamePath); Status = $"Couldn't redraw {gamePath}: {err}"; return; }
                    lock (_done)
                    {
                        _done[gamePath] = file;
                        _order.Remove(gamePath); _order.Add(gamePath);
                        while (_order.Count > Keep)
                        {
                            var old = _order[0]; _order.RemoveAt(0);
                            if (_done.Remove(old, out var f)) { try { File.Delete(f); } catch { } }
                        }
                    }
                    try { File.WriteAllText(Path.Combine(dir, "style.txt"), st); } catch { }
                    Register();
                });
            });
        }

        private void Register()
        {
            Dictionary<string, string> map;
            lock (_done) map = new Dictionary<string, string>(_done);
            try
            {
                int result;
                try { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5").InvokeFunc(Tag, map, string.Empty, Priority); }
                catch { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll").InvokeFunc(Tag, map, string.Empty, Priority); }
                _registered = result == 0 || result == 1;
                Status = _registered ? $"Map colours ready ({map.Count} map pictures). They show after your next zone change or teleport." : $"Penumbra refused the map colours (code {result}).";
            }
            catch (Exception ex) { _registered = false; Status = "Waiting for Penumbra: " + ex.Message; }
        }

        private void Remove()
        {
            _registered = false;
            try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5").InvokeFunc(Tag, Priority); }
            catch
            {
                try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll").InvokeFunc(Tag, Priority); }
                catch { /* Penumbra not loaded */ }
            }
        }

        /// <summary>Framework thread: take every swapped map off (FFX look turned off).</summary>
        public void Clear()
        {
            if (_style == "" && !_registered) return;
            Remove();
            lock (_done) { _done.Clear(); _order.Clear(); }
            _failed.Clear();
            _style = "";
        }

        public void Dispose() { }   // left in Penumbra on unload, and picked up again from disk on the next load

        /// <summary>ui_map_f1f3_00_f1f300_m.tex back to ui/map/f1f3/00/f1f300_m.tex.</summary>
        public static string GamePathOf(string fileName)
        {
            var p = fileName.Split('_');
            if (p.Length < 6 || p[0] != "ui" || p[1] != "map") return fileName;
            return $"ui/map/{p[2]}/{p[3]}/{string.Join("_", p, 4, p.Length - 4)}";
        }

        private bool _loaded;

        /// <summary>Framework thread, first use: the maps redrawn in earlier sessions (same look) are put straight back.</summary>
        private void LoadSaved(string style)
        {
            _loaded = true;
            try
            {
                var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour");
                var mark = Path.Combine(dir, "style.txt");
                if (!File.Exists(mark) || File.ReadAllText(mark).Trim() != style) return;
                lock (_done)
                    foreach (var f in Directory.GetFiles(dir, "ui_map_*.tex"))
                    {
                        var game = GamePathOf(Path.GetFileName(f));
                        if (!game.StartsWith("ui/map/")) continue;
                        _done[game] = f; _order.Add(game);
                    }
                _style = style;
                if (_done.Count > 0) Register();
            }
            catch { /* nothing saved */ }
        }

        /// <summary>Background thread: read the game's map picture, redraw it in two-tone blue, write it as a .tex.</summary>
        private static string? Make(string gamePath, string dir, int style)
        {
            var tex = KingdomHeartsPlugin.Dm.GetFile<Lumina.Data.Files.TexFile>(gamePath);
            if (tex == null) throw new Exception("not in the game files");
            int w = tex.Header.Width, h = tex.Header.Height;
            var px = tex.ImageData;   // B8G8R8A8
            if (px == null || px.Length < w * h * 4) throw new Exception("couldn't decode");

            // brightness of every solid pixel, then the 4th and 96th percentile as the dark and light ends
            var lum = new float[w * h];
            var hist = new int[256];
            for (var i = 0; i < w * h; i++)
            {
                var b = px[i * 4]; var g = px[i * 4 + 1]; var r = px[i * 4 + 2];
                var l = 0.299f * r + 0.587f * g + 0.114f * b;
                lum[i] = l;
                if (px[i * 4 + 3] > 16) hist[(int)l]++;
            }
            var total = hist.Sum();
            float Pct(float q) { var t = total * q; var acc = 0; for (var i = 0; i < 256; i++) { acc += hist[i]; if (acc >= t) return i; } return 255; }
            var lo = Pct(0.04f); var hi = Math.Max(lo + 8, Pct(0.96f));

            // FFX look: the deep blue you picked in game (measured from your screenshot: dark ~1,2,84, middle ~54,110,161,
            // light ~65,141,209 on screen; the game draws the map a little darker, so these are set slightly brighter).
            // Bright blue: navy to sky blue.
            // the exact picture from the build you liked: pale grey-blue, which the map tint then deepens on screen
            (float r, float g, float b) dark = style == 2 ? (32, 50, 70) : (18, 40, 92);
            (float r, float g, float b) light0 = style == 2 ? (168, 192, 208) : (125, 175, 238);
            (float r, float g, float b) mid = ((dark.r + light0.r) / 2f, (dark.g + light0.g) / 2f, (dark.b + light0.b) / 2f);   // sea and shading: as you picked
            (float r, float g, float b) light = style == 2 ? (208, 228, 240) : (160, 205, 250);                                  // land: brighter
            var o = new byte[80 + w * h * 4];
            BitConverter.GetBytes(0x00800000u).CopyTo(o, 0);
            BitConverter.GetBytes(0x1450u).CopyTo(o, 4);
            BitConverter.GetBytes((ushort)w).CopyTo(o, 8);
            BitConverter.GetBytes((ushort)h).CopyTo(o, 10);
            BitConverter.GetBytes((ushort)1).CopyTo(o, 12);
            o[14] = 1; o[15] = 1;
            BitConverter.GetBytes(80u).CopyTo(o, 28);
            for (var i = 0; i < w * h; i++)
            {
                var t = Math.Clamp((lum[i] - lo) / (hi - lo), 0f, 1f);
                var (a0, a1, k) = t < 0.5f ? (dark, mid, t * 2f) : (mid, light, (t - 0.5f) * 2f);
                var d = 80 + i * 4;
                o[d] = (byte)(a0.b + (a1.b - a0.b) * k);
                o[d + 1] = (byte)(a0.g + (a1.g - a0.g) * k);
                o[d + 2] = (byte)(a0.r + (a1.r - a0.r) * k);
                o[d + 3] = px[i * 4 + 3];
            }
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, gamePath.Replace('/', '_'));
            File.WriteAllBytes(file, o);
            return file;
        }
    }
}
