using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The map looks done properly: the map pictures themselves are redrawn, not tinted. Each map file the
    /// big map or minimap shows is read from the game, turned into a two-tone slate blue by its brightness (light
    /// ground pale blue, dark edges deep blue, tan and green alike), and swapped in through one Penumbra temporary
    /// mod. A tint can only scale each colour channel, which is why tan stayed tan; this doesn't have that limit.
    /// The work happens off the game thread, once per map, and is kept. The game holds on to a map picture it has already
    /// loaded, so every town and field map is done ahead of time in the background: otherwise the first look at one is tan.
    /// </summary>
    internal sealed class MapRecolorArt : IDisposable
    {
        private const string Tag = "BlitzHUD.MapColour";
        private const int Priority = 9002;
        private readonly Dictionary<string, string> _done = new();        // game path -> file on disk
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

        /// <summary>Framework thread: make sure this map file gets redrawn (1 bright blue, 2 Blue Blitz, 3 Final Fantasy X).</summary>
        public void Want(string gamePath, int style)
        {
            if (string.IsNullOrEmpty(gamePath) || !gamePath.StartsWith("ui/map/")) return;
            SetStyle(style);
            bool ready;
            lock (_done)
            {
                ready = _done.ContainsKey(gamePath);
                if (!ready && (_failed.Contains(gamePath) || !_working.Add(gamePath))) return;
            }
            if (ready)
            {
                // it's made, but the game is showing its own: Penumbra wasn't there yet, or was restarted since
                if (Environment.TickCount64 - _handedAt > (_registered ? 60_000 : 5_000) && (!_registered || _again.Add(gamePath))) Register();
                return;
            }
            Status = $"Redrawing {gamePath}...";
            var made = _style;
            Task.Run(() =>
            {
                var ok = MakeOne(gamePath, style, made, out var err);
                KingdomHeartsPlugin.Fw.RunOnFrameworkThread(() =>
                {
                    if (made != _style) return;   // the look was changed meanwhile
                    if (!ok) { Status = $"Couldn't redraw {gamePath}: {err}"; return; }
                    Register();
                });
            });
        }

        private static string Home => Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour");
        private static readonly string[] Current = { "", "1v6", "2v6", "3v10" };   // each look's folder: a new number means they're all made again

        /// <summary>Is this one of the traced Final Fantasy X maps (the ones that get the grid)?</summary>
        public static bool Traced(string disk) =>
            disk.Replace('\\', '/').Contains("/MapColour/3v10/", StringComparison.OrdinalIgnoreCase)
            && !disk.Contains("ui_map_region", StringComparison.OrdinalIgnoreCase) && !disk.Contains("ui_map_world", StringComparison.OrdinalIgnoreCase);
        private string Folder => Path.Combine(Home, _style);

        /// <summary>Which look a picture on disk was made for (its folder says), or 0 when it isn't one of ours.</summary>
        public static int StyleOf(string disk)
        {
            var d = disk.Replace('\\', '/'); var i = d.LastIndexOf("/MapColour/", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return 0;
            var rest = d[(i + 11)..];
            return rest.Length > 1 && rest[1] == 'v' && rest[0] is >= '1' and <= '3' ? rest[0] - '0' : 2;   // (straight in the folder: from before there were several looks)
        }

        /// <summary>The picture that ought to be showing for this map: "" for the game's own, null while ours isn't ready.</summary>
        public string? Wanted(string gamePath)
        {
            if (_style == "") return "";
            lock (_done) return _registered && _done.TryGetValue(gamePath, out var f) ? f : null;
        }

        /// <summary>Framework thread: change the look. What's been made for each is kept, so changing back is instant.</summary>
        private void SetStyle(int style)
        {
            var st = Current[Math.Clamp(style, 1, 3)];
            if (st == _style) return;
            var before = _registered;
            lock (_done) { _done.Clear(); _failed.Clear(); _working.Clear(); }
            _again.Clear();
            _style = st; _allFor = "";
            try
            {
                Directory.CreateDirectory(Folder);
                // from earlier versions
                foreach (var f in Directory.GetFiles(Home, "ui_map_*.tex")) { try { File.Delete(f); } catch { /* still showing: next time */ } }
                foreach (var d in Directory.GetDirectories(Home)) if (Array.IndexOf(Current, Path.GetFileName(d)) < 1) { try { Directory.Delete(d, true); } catch { } }
                lock (_done)
                    foreach (var f in Directory.GetFiles(Folder, "ui_map_*.tex"))
                    {
                        var game = GamePathOf(Path.GetFileName(f));
                        if (game.StartsWith("ui/map/") && new FileInfo(f).Length > 80) _done[game] = f;
                    }
            }
            catch { /* made again as they're needed */ }
            int have; lock (_done) have = _done.Count;
            if (have > 0) Register(); else if (before) Remove();
        }

        private bool MakeOne(string gamePath, int style, string made, out string err)
        {
            string? file = null; err = "";
            try { file = Make(gamePath, Path.Combine(Home, made), style); }
            catch (Exception ex) { err = ex.Message; }
            lock (_done)
            {
                if (made != _style) return false;
                _working.Remove(gamePath);
                if (file == null) _failed.Add(gamePath); else _done[gamePath] = file;
            }
            return file != null;
        }

        private string _allFor = "";
        private volatile bool _stop;

        /// <summary>
        /// Framework thread: get all of these ready, quietly, one at a time. They're handed to Penumbra a couple of dozen
        /// at a time, since each hand-over makes it look through everything again.
        /// </summary>
        public void Prepare(List<string> paths, int style)
        {
            SetStyle(style);
            if (_allFor == _style) return;
            _allFor = _style;
            var made = _style;
            var thread = new System.Threading.Thread(() =>
            {
                int fresh = 0, total = 0;
                foreach (var path in paths)
                {
                    if (_stop || made != _style) return;
                    lock (_done) if (_done.ContainsKey(path) || _failed.Contains(path) || !_working.Add(path)) continue;
                    if (MakeOne(path, style, made, out _)) { fresh++; total++; }
                    if (fresh >= 24) { fresh = 0; HandOver(made); }
                    System.Threading.Thread.Sleep(200);
                }
                if (fresh > 0) HandOver(made);
                if (total > 0) KingdomHeartsPlugin.Fw.RunOnFrameworkThread(() => { if (made == _style) Status = $"All the maps are ready ({total} new)."; });
            }) { IsBackground = true, Priority = System.Threading.ThreadPriority.Lowest, Name = "Blitz HUD maps" };
            thread.Start();
        }

        private void HandOver(string made) => KingdomHeartsPlugin.Fw.RunOnFrameworkThread(() => { if (!_stop && made == _style) Register(); });

        private long _handedAt;
        private readonly HashSet<string> _again = new();

        private void Register()
        {
            _handedAt = Environment.TickCount64;
            Dictionary<string, string> map;
            lock (_done) map = new Dictionary<string, string>(_done);
            try
            {
                int result;
                try { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5").InvokeFunc(Tag, map, string.Empty, Priority); }
                catch { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll").InvokeFunc(Tag, map, string.Empty, Priority); }
                _registered = result == 0 || result == 1;
                Status = _registered ? $"Map colours ready ({map.Count} map pictures)." : $"Penumbra refused the map colours (code {result}).";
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
            lock (_done) { _done.Clear(); _failed.Clear(); _working.Clear(); }
            _style = _allFor = "";   // (they stay on disk: turning it back on uses them again)
        }

        public void Dispose() { _stop = true; }   // left in Penumbra on unload, and picked up again from disk on the next load

        /// <summary>ui_map_f1f3_00_f1f300_m.tex back to ui/map/f1f3/00/f1f300_m.tex.</summary>
        public static string GamePathOf(string fileName)
        {
            var p = fileName.Split('_');
            if (p.Length < 6 || p[0] != "ui" || p[1] != "map") return fileName;
            return $"ui/map/{p[2]}/{p[3]}/{string.Join("_", p, 4, p.Length - 4)}";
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
            (float r, float g, float b) dark = style != 1 ? (32, 50, 70) : (18, 40, 92);
            (float r, float g, float b) light0 = style != 1 ? (168, 192, 208) : (125, 175, 238);
            (float r, float g, float b) mid = ((dark.r + light0.r) / 2f, (dark.g + light0.g) / 2f, (dark.b + light0.b) / 2f);   // sea and shading: as you picked
            (float r, float g, float b) light = style != 1 ? (208, 228, 240) : (160, 205, 250);                                  // land: brighter
            (float r, float g, float b) At(float l)
            {
                var k = Math.Clamp((l - lo) / (hi - lo), 0f, 1f);
                var (a0, a1, f) = k < 0.5f ? (dark, mid, k * 2f) : (mid, light, (k - 0.5f) * 2f);
                return (a0.r + (a1.r - a0.r) * f, a0.g + (a1.g - a0.g) * f, a0.b + (a1.b - a0.b) * f);
            }
            var solid = w % 4 == 0 && h % 4 == 0;
            for (var i = 3; solid && i < w * h * 4; i += 4) solid = px[i] == 255;
            // Final Fantasy X: flat ground on black (MapGrid draws the grid over it). A map that isn't painted the usual way (the region
            // and world maps) can't be read like that, so it gets the Blue Blitz look, colours and all
            if (style == 3)
            {
                Func<int, int, (float r, float g, float b)> pixel;
                var ground = gamePath.StartsWith("ui/map/region") || gamePath.StartsWith("ui/map/world") || !solid ? null : MapTrace.Ground(Half(lum, w, h, lo, hi), w / 2, h / 2, MapHints.For(gamePath, w / 2, h / 2));
                if (ground != null) pixel = (x, y) => FinalFantasy(ground, w, h, x, y);
                else pixel = (x, y) =>
                {
                    var c = At(lum[y * w + x]);
                    return (Math.Clamp(c.r * 1.21f - 122, 0, 255), Math.Clamp(c.g * 1.32f - 90, 0, 255), Math.Clamp(c.b * 1.56f - 55, 0, 255));
                };
                var f = new byte[80 + (solid ? w * h / 2 : w * h * 4)];
                if (solid) PackAny(f, 80, w, h, pixel);
                else for (var i = 0; i < w * h; i++) { var c = pixel(i % w, i / w); var d = 80 + i * 4; f[d] = (byte)c.b; f[d + 1] = (byte)c.g; f[d + 2] = (byte)c.r; f[d + 3] = px[i * 4 + 3]; }
                return Save(f, w, h, solid, dir, gamePath);
            }
            byte[] o;
            if (solid)
            {
                // the game's own compact format (BC1): an eighth of the size
                o = new byte[80 + w * h / 2];
                Pack(o, 80, w, h, lum, At);
            }
            else
            {
                o = new byte[80 + w * h * 4];
                for (var i = 0; i < w * h; i++)
                {
                    var c = At(lum[i]); var d = 80 + i * 4;
                    o[d] = (byte)c.b; o[d + 1] = (byte)c.g; o[d + 2] = (byte)c.r; o[d + 3] = px[i * 4 + 3];
                }
            }
            return Save(o, w, h, solid, dir, gamePath);
        }

        private static string Save(byte[] o, int w, int h, bool solid, string dir, string gamePath)
        {
            BitConverter.GetBytes(0x00800000u).CopyTo(o, 0);
            BitConverter.GetBytes(solid ? 0x3420u : 0x1450u).CopyTo(o, 4);
            BitConverter.GetBytes((ushort)w).CopyTo(o, 8);
            BitConverter.GetBytes((ushort)h).CopyTo(o, 10);
            BitConverter.GetBytes((ushort)1).CopyTo(o, 12);
            o[14] = 1; o[15] = 1;
            BitConverter.GetBytes(80u).CopyTo(o, 28);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, gamePath.Replace('/', '_'));
            // written beside it first, so a half-written one is never picked up
            File.WriteAllBytes(file + ".new", o);
            File.Move(file + ".new", file, true);
            return file;
        }

        /// <summary>Brightness from 0 (the map's darkest) to 1 (its lightest), at half size.</summary>
        private static float[] Half(float[] lum, int w, int h, float lo, float hi)
        {
            int hw = w / 2, hh = h / 2; var t = new float[hw * hh];
            for (var y = 0; y < hh; y++)
                for (var x = 0; x < hw; x++)
                {
                    var i = y * 2 * w + x * 2;
                    float K(float l) => Math.Clamp((l - lo) / (hi - lo), 0f, 1f);
                    t[y * hw + x] = (K(lum[i]) + K(lum[i + 1]) + K(lum[i + w]) + K(lum[i + w + 1])) / 4f;
                }
            return t;
        }

        // measured from a picture of Final Fantasy X's own map
        private static readonly (float r, float g, float b) FfGround = (93, 108, 163);

        private static (float r, float g, float b) FinalFantasy(float[] ground, int w, int h, int x, int y)
        {
            int hw = w / 2, hh = h / 2;
            float fx = Math.Clamp((x - 0.5f) / 2f, 0, hw - 1.001f), fy = Math.Clamp((y - 0.5f) / 2f, 0, hh - 1.001f);
            int ix = (int)fx, iy = (int)fy, i = iy * hw + ix; fx -= ix; fy -= iy;
            var s = (ground[i] * (1 - fx) + ground[i + 1] * fx) * (1 - fy) + (ground[i + hw] * (1 - fx) + ground[i + hw + 1] * fx) * fy;
            return (FfGround.r * s, FfGround.g * s, FfGround.b * s);
        }

        /// <summary>The same packing for any colours: each block's ends are its two most different ones.</summary>
        internal static void PackAny(byte[] o, int at, int w, int h, Func<int, int, (float r, float g, float b)> pixel)
        {
            var p = new Vector3[16];
            for (var by = 0; by < h; by += 4)
                for (var bx = 0; bx < w; bx += 4, at += 8)
                {
                    for (var k = 0; k < 16; k++) { var c = pixel(bx + (k & 3), by + (k >> 2)); p[k] = new Vector3(c.r, c.g, c.b); }
                    int a = 0, b = 0; float far = -1;
                    for (var k = 0; k < 16; k++) { var d = Vector3.DistanceSquared(p[k], p[0]); if (d > far) { far = d; a = k; } }
                    far = -1;
                    for (var k = 0; k < 16; k++) { var d = Vector3.DistanceSquared(p[k], p[a]); if (d > far) { far = d; b = k; } }
                    static ushort Short(Vector3 c) => (ushort)((int)MathF.Round(c.X * 31 / 255f) << 11 | (int)MathF.Round(c.Y * 63 / 255f) << 5 | (int)MathF.Round(c.Z * 31 / 255f));
                    static Vector3 Long(ushort c) => new((c >> 11) * 255f / 31, (c >> 5 & 63) * 255f / 63, (c & 31) * 255f / 31);
                    ushort c0 = Short(p[a]), c1 = Short(p[b]);
                    if (c0 < c1) (c0, c1) = (c1, c0);
                    o[at] = (byte)c0; o[at + 1] = (byte)(c0 >> 8); o[at + 2] = (byte)c1; o[at + 3] = (byte)(c1 >> 8);
                    if (c0 == c1) continue;
                    var e0 = Long(c0); var e = Long(c1) - e0; var len = e.LengthSquared(); uint bits = 0;
                    for (var k = 0; k < 16; k++)
                        bits |= ((int)MathF.Round(Math.Clamp(Vector3.Dot(p[k] - e0, e) / len, 0f, 1f) * 3f) switch { 0 => 0u, 1 => 2u, 2 => 3u, _ => 1u }) << (k * 2);
                    BitConverter.GetBytes(bits).CopyTo(o, at + 4);
                }
        }

        /// <summary>
        /// Packs the picture four by four pixels at a time: two end colours and, for each pixel, how far between them it is.
        /// All the colours lie along one run from dark to light, so a block's darkest and lightest are its ends. The ends
        /// are rounded outwards, which keeps soft shading smooth.
        /// </summary>
        internal static void Pack(byte[] o, int at, int w, int h, float[] lum, Func<float, (float r, float g, float b)> colour)
        {
            for (var by = 0; by < h; by += 4)
                for (var bx = 0; bx < w; bx += 4, at += 8)
                {
                    float min = 255, max = 0;
                    for (var y = 0; y < 4; y++) for (var x = 0; x < 4; x++) { var l = lum[(by + y) * w + bx + x]; min = MathF.Min(min, l); max = MathF.Max(max, l); }
                    var (a, b) = (colour(min), colour(max));
                    static int Up(float v, int top) => Math.Min(top, (int)MathF.Ceiling(v * top / 255f - 0.001f));
                    static int Down(float v, int top) => Math.Max(0, (int)MathF.Floor(v * top / 255f + 0.001f));
                    int r0 = Up(b.r, 31), g0 = Up(b.g, 63), b0 = Up(b.b, 31), r1 = Down(a.r, 31), g1 = Down(a.g, 63), b1 = Down(a.b, 31);
                    var c0 = (ushort)(r0 << 11 | g0 << 5 | b0); var c1 = (ushort)(r1 << 11 | g1 << 5 | b1);
                    o[at] = (byte)c0; o[at + 1] = (byte)(c0 >> 8); o[at + 2] = (byte)c1; o[at + 3] = (byte)(c1 >> 8);
                    if (c0 <= c1) continue;   // one flat colour
                    float R0 = r0 * 255f / 31, G0 = g0 * 255f / 63, B0 = b0 * 255f / 31, dr = r1 * 255f / 31 - R0, dg = g1 * 255f / 63 - G0, db = b1 * 255f / 31 - B0;
                    var len = dr * dr + dg * dg + db * db; uint bits = 0;
                    for (var y = 0; y < 4; y++)
                        for (var x = 0; x < 4; x++)
                        {
                            var p = colour(lum[(by + y) * w + bx + x]);
                            var step = (int)MathF.Round(Math.Clamp(((p.r - R0) * dr + (p.g - G0) * dg + (p.b - B0) * db) / len, 0f, 1f) * 3f);
                            bits |= (step switch { 0 => 0u, 1 => 2u, 2 => 3u, _ => 1u }) << ((y * 4 + x) * 2);
                        }
                    BitConverter.GetBytes(bits).CopyTo(o, at + 4);
                }
        }
    }
}
