using System;
using System.Collections.Generic;
using System.IO;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// FFX look for the minimap: the game's own player-arrow picture is swapped for FFX's yellow pointer in a pink
    /// ring, through a Penumbra temporary mod (the same way the minimap frame art is applied). The game keeps
    /// placing, sizing and turning it exactly as before; only the picture is different.
    /// The picture's file is read from the arrow itself, and new files are made at that file's exact size.
    /// </summary>
    internal sealed unsafe class MinimapPointerArt : IDisposable
    {
        private const string Tag = "BlitzHUD.Pointer";
        private const int Priority = 9001;
        private string _applied = "";
        private string _lastList = "";
        private Source _lastPick;
        private long _next;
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
                    var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "PointerArt");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "pointer-log.txt"), $"{DateTime.Now:HH:mm:ss}  {value}  [{Why}]{Environment.NewLine}");
                }
                catch { /* logging only */ }
            }
        }
        public bool Applied => _applied != "";

        /// <summary>What the arrow is drawn from: the game file, and the rectangle of it the arrow uses (in that file's own pixels).</summary>
        public struct Source
        {
            public string File;           // the game path, e.g. ui/uld/navimap_hr1.tex or ui/icon/060000/060443_hr1.tex
            public string Disk;           // when Penumbra already sends that path to a file on disk: that file
            public int U, V, W, H;        // the arrow's rectangle, as the parts list gives it (standard-resolution pixels)
            public bool Valid => File != null && File.Length > 0 && W > 0 && H > 0;
            public string Key => $"{File}|{U},{V},{W},{H}";
        }

        /// <summary>
        /// Every image the player pin is drawn with that's showing right now: its file and part rectangle. The pin
        /// holds more than one picture (a glow, the arrow...), so the arrow is picked from these by its pixels.
        /// A file that Penumbra already redirects to a file on disk (Blitz HUD's own minimap art) comes back as
        /// that disk path; it's turned back into the game path it stands for.
        /// </summary>
        /// <summary>What the last look at the pin found (for the log).</summary>
        public static string Why = "";

        public static List<Source> SourcesOf(AtkResNode* pin)
        {
            var list = new List<Source>();
            if (pin == null) { Why = "no player pin on the minimap"; return list; }
            Collect(pin, list, 0);
            Why = list.Count == 0 ? $"pin (type {(ushort)pin->Type}) shows no file images" : string.Join(" | ", list.ConvertAll(x => x.Key));
            return list;
        }

        private static void Collect(AtkResNode* n, List<Source> list, int depth)
        {
            if (n == null || depth > 3 || !n->IsVisible() || n->Color.A == 0) return;
            if (n->Type == NodeType.Image)
            {
                var img = (AtkImageNode*)n;
                if (img->PartsList == null || img->PartId >= img->PartsList->PartCount) return;
                var part = img->PartsList->Parts[img->PartId];
                var asset = part.UldAsset;
                if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource || asset->AtkTexture.Resource == null) return;
                var handle = asset->AtkTexture.Resource->TexFileResourceHandle;
                if (handle == null) return;
                var file = ((FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle*)handle)->FileName.ToString().Replace('\\', '/');
                var disk = "";
                if (file.Contains(":/") || file.StartsWith("/"))   // redirected to a file on disk
                {
                    disk = file;
                    file = GamePathFor(Path.GetFileName(file).ToLowerInvariant());
                }
                list.Add(new Source { File = file.ToLowerInvariant(), Disk = disk, U = part.U, V = part.V, W = part.Width, H = part.Height });
                return;
            }
            if ((ushort)n->Type >= 1000 && ((AtkComponentNode*)n)->Component != null)
            {
                var cm = &((AtkComponentNode*)n)->Component->UldManager;
                for (var i = 0; i < cm->NodeListCount; i++) Collect(cm->NodeList[i], list, depth + 1);
            }
            for (var c = n->ChildNode; c != null; c = c->PrevSiblingNode) Collect(c, list, depth + 1);
        }

        /// <summary>The game path of the file a picture was loaded from, whether or not it's showing right now.</summary>
        public static string FileOf(AtkUldAsset* asset)
        {
            if (asset->AtkTexture.TextureType != TextureType.Resource || asset->AtkTexture.Resource == null) return "";
            var handle = asset->AtkTexture.Resource->TexFileResourceHandle;
            if (handle == null) return "";
            var file = ((FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle*)handle)->FileName.ToString().Replace('\\', '/');
            return (file.Contains(":/") || file.StartsWith("/") ? GamePathFor(Path.GetFileName(file).ToLowerInvariant()) : file).ToLowerInvariant();
        }

        /// <summary>The game path a redirected file stands for, from its file name.</summary>
        public static string GamePathFor(string name)
        {
            if (name.StartsWith("navimap")) return "ui/uld/" + name;
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(\d{6})(_hr1)?\.tex$");
            if (m.Success) { var id = int.Parse(m.Groups[1].Value); return $"ui/icon/{id / 1000 * 1000:D6}/{name}"; }
            if (name.StartsWith("ui_map_")) return MapRecolorArt.GamePathOf(name);
            return name;
        }

        /// <summary>A file Blitz HUD made itself (the pointer or a redrawn map): what the game shows once a swap is in.</summary>
        public static bool IsOurs(Source s) =>
            s.Disk != "" && s.Disk.Replace('\\', '/').Contains("/pluginConfigs/", StringComparison.OrdinalIgnoreCase)
            && (s.Disk.Contains("/PointerArt/", StringComparison.OrdinalIgnoreCase) || s.Disk.Contains("/MapColour/", StringComparison.OrdinalIgnoreCase));

        /// <summary>The arrow among the pin's pictures: the one with the most solid blue (your arrow is cyan), else the most solid pixels.</summary>
        private static Source PickArrow(List<Source> list, bool ourMinimapArt)
        {
            Source best = default; var bestScore = -1.0;
            foreach (var c in list)
            {
                if (!ReadPixels(c.File, c.Disk, ourMinimapArt, out var px, out var w, out var h, out _)) continue;
                var scale = 1f;
                if (c.File.Contains("_hr1") && c.U + c.W <= w / 2 + 1) scale = 2f;   // parts are in standard-resolution pixels
                int rx = (int)(c.U * scale), ry = (int)(c.V * scale), rw = (int)(c.W * scale), rh = (int)(c.H * scale);
                if (rx + rw > w || ry + rh > h) continue;
                double blue = 0, solid = 0;
                for (var y = 0; y < rh; y++)
                for (var x = 0; x < rw; x++)
                {
                    var i = ((ry + y) * w + rx + x) * 4;
                    if (px[i + 3] < 160) continue;
                    solid++;
                    if (px[i] > px[i + 2] + 40) blue++;   // B well above R
                }
                var score = blue * 1000 + solid;
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return best;
        }

        private const string Made = "v2";   // a new number when the pointer is drawn differently: the game keeps showing the old one from the same file

        // measured from eight pictures of Final Fantasy X's minimap, as parts of the 32-pixel box: the ring is 15% of the map across
        // everywhere, its line under a twenty-fifth of that, and the arrow a bit over half the ring long
        internal const float RingR = 0.369f, RingW = 0.030f, Tip = 0.225f, Back = 0.175f, Side = 0.139f;

        /// <summary>Framework thread. A valid source: swap that picture (only the arrow's rectangle of it). Invalid: take the swap off.</summary>
        public void Update(List<Source> found, bool ourMinimapArt)
        {
            if (found.Exists(f => IsOurs(f) && f.Disk.Replace('\\', '/').Contains("/PointerArt/" + Made + "/", StringComparison.OrdinalIgnoreCase)))   // our pointer is what's showing (also after a plugin reload): nothing to do
            {
                if (_applied == "") { _applied = "(showing)"; Status = "FFX pointer showing."; }
                return;
            }
            // one from an earlier version of the plugin: made again from the game's own arrow
            found = found.ConvertAll(f => { if (IsOurs(f)) f.Disk = ""; return f; });
            var listKey = found.Count == 0 ? "" : string.Join(";", found.ConvertAll(x => x.Key)) + (ourMinimapArt ? "|art" : "");
            if (listKey != "" && listKey == _applied && Environment.TickCount64 < _next) return;
            var src = listKey == "" ? default : (listKey == _lastList ? _lastPick : PickArrow(found, ourMinimapArt));
            _lastList = listKey; _lastPick = src;
            var key = src.Valid ? listKey : "";
            var now = Environment.TickCount64;
            if (key == _applied && now < _next) return;
            _next = now + (key == _applied ? 30000 : 3000);
            if (key == "") { if (_applied != "") Remove(); _applied = ""; Status = "Not swapped: " + (found.Count == 0 ? Why : "none of the pin's pictures could be read"); return; }

            try
            {
                var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "PointerArt", Made);
                Directory.CreateDirectory(dir);
                var map = new Dictionary<string, string>();
                var hrFile = src.File.Contains("_hr1.tex");
                var basePath = src.File.Replace("_hr1.tex", ".tex");
                var notes = new List<string>();
                int baseW = 0;
                foreach (var hr in new[] { false, true })
                {
                    var game = hr ? basePath.Replace(".tex", "_hr1.tex") : basePath;
                    var disk = src.Disk != "" ? Path.Combine(Path.GetDirectoryName(src.Disk)!, Path.GetFileName(game)) : "";
                    if (!ReadPixels(game, disk, ourMinimapArt, out var px, out var w, out var h, out var from)) { notes.Add($"{game}: not found"); continue; }
                    if (!hr) baseW = w;
                    var scale = hr ? (baseW > 0 ? w / (float)baseW : 2f) : 1f;   // parts are in standard-resolution pixels
                    var rx = (int)MathF.Round(src.U * scale); var ry = (int)MathF.Round(src.V * scale);
                    var rw = (int)MathF.Round(src.W * scale); var rh = (int)MathF.Round(src.H * scale);
                    if (rx < 0 || ry < 0 || rw < 4 || rh < 4 || rx + rw > w || ry + rh > h) { notes.Add($"{game}: arrow rectangle outside the picture"); continue; }
                    var angle = TipAngle(px, w, rx, ry, rw, rh);   // which way the original arrow points in its rectangle
                    var art = Pointer(rw, rh, angle);
                    for (var y = 0; y < rh; y++)
                    for (var x = 0; x < rw; x++)
                    {
                        var si = (y * rw + x) * 4; var di = ((ry + y) * w + rx + x) * 4;
                        px[di] = art[si + 2]; px[di + 1] = art[si + 1]; px[di + 2] = art[si]; px[di + 3] = art[si + 3];   // RGBA into BGRA
                    }
                    var file = Path.Combine(dir, Path.GetFileName(game));
                    File.WriteAllBytes(file, Tex(px, w, h));
                    map[game] = file;
                    notes.Add($"{game} ({from}, arrow {rw}x{rh} at {rx},{ry}, tip {angle * 180f / MathF.PI:0} deg)");
                }
                if (map.Count == 0) { Status = "Couldn't make the pointer: " + string.Join("; ", notes); return; }
                int result;
                try { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5").InvokeFunc(Tag, map, string.Empty, Priority); }
                catch { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll").InvokeFunc(Tag, map, string.Empty, Priority); }
                if (result == 0 || result == 1) { _applied = key; Status = "Swapped: " + string.Join("; ", notes) + ". Change zones if the old arrow still shows."; }
                else Status = $"Penumbra refused the pointer (code {result}). " + string.Join("; ", notes);
            }
            catch (Exception ex) { Status = "Waiting for Penumbra: " + ex.Message; }
        }

        /// <summary>
        /// The picture as BGRA. If it's one of the minimap sheets Blitz HUD already swaps in (the square radar art),
        /// start from that so the rest of the sheet stays ours; otherwise the game's own file.
        /// </summary>
        private static bool ReadPixels(string game, string disk, bool ourMinimapArt, out byte[] px, out int w, out int h, out string from)
        {
            px = Array.Empty<byte>(); w = h = 0; from = "game";
            var ours = disk != "" && File.Exists(disk) ? disk : Path.Combine(KingdomHeartsPlugin.TemplateLocation, "PenumbraArt", Path.GetFileName(game));
            if ((disk != "" || ourMinimapArt) && File.Exists(ours))
            {
                var b = File.ReadAllBytes(ours);
                if (b.Length > 80 && BitConverter.ToUInt32(b, 4) == 0x1450)
                {
                    w = BitConverter.ToUInt16(b, 8); h = BitConverter.ToUInt16(b, 10);
                    if (b.Length >= 80 + w * h * 4) { px = b.AsSpan(80, w * h * 4).ToArray(); from = "Blitz HUD art"; return true; }
                }
            }
            var tex = KingdomHeartsPlugin.Dm.GetFile<Lumina.Data.Files.TexFile>(game);
            if (tex == null) return false;
            w = tex.Header.Width; h = tex.Header.Height;
            var data = tex.ImageData;
            if (data == null || data.Length < w * h * 4) return false;
            px = data.AsSpan(0, w * h * 4).ToArray();
            return true;
        }

        private void Remove()
        {
            try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5").InvokeFunc(Tag, Priority); }
            catch
            {
                try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll").InvokeFunc(Tag, Priority); }
                catch { /* Penumbra not loaded */ }
            }
        }

        public void Dispose() { }   // left in Penumbra on unload: the next load registers it again, so the arrow doesn't flick back to the old one

        /// <summary>FFX's pointer, pointing up like the game's arrow: a yellow triangle in a pink ring, smoothed (4x4 samples a pixel). RGBA.</summary>
        /// <summary>
        /// The direction the original arrow points in its own picture: from the middle of its shape to the
        /// solid pixel farthest from that middle (an arrow's tip). Radians, clockwise from straight up.
        /// </summary>
        private static float TipAngle(byte[] bgra, int stride, int rx, int ry, int rw, int rh)
        {
            double sx = 0, sy = 0, sa = 0;
            for (var y = 0; y < rh; y++)
            for (var x = 0; x < rw; x++)
            {
                if (bgra[((ry + y) * stride + rx + x) * 4 + 3] < 128) continue;
                sx += x; sy += y; sa += 1;
            }
            if (sa < 4) return 0f;
            float cx = (float)(sx / sa), cy = (float)(sy / sa);
            float best = -1, bx = cx, by = cy;
            for (var y = 0; y < rh; y++)
            for (var x = 0; x < rw; x++)
            {
                if (bgra[((ry + y) * stride + rx + x) * 4 + 3] < 128) continue;
                var d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                if (d > best) { best = d; bx = x; by = y; }
            }
            return MathF.Atan2(bx - cx, -(by - cy));
        }

        /// <summary>
        /// FFX's field-map pointer, as in the game: a thin magenta ring, and inside it a
        /// long, narrow yellow triangle centred on the middle (no outline, nothing filled behind it). It points the
        /// way the original arrow pointed in its picture. RGBA, smoothed (4x4 samples a pixel).
        /// </summary>
        private static byte[] Pointer(int w, int h, float angle)
        {
            var px = new byte[w * h * 4];
            var s = Math.Min(w, h);
            float cx = w / 2f, cy = h / 2f;
            var ringR = s * RingR;
            var ringW = MathF.Max(1.1f, s * RingW);
            var (sn, cs) = MathF.SinCos(angle);
            (float x, float y) Turn(float dx, float dy) => (cx + dx * cs - dy * sn, cy + dx * sn + dy * cs);   // clockwise on screen
            var tip = Turn(0, -s * Tip);
            var bl = Turn(-s * Side, s * Back);
            var br = Turn(s * Side, s * Back);
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (var sy = 0; sy < 4; sy++)
                for (var sx = 0; sx < 4; sx++)
                {
                    var fx = x + (sx + .5f) / 4f; var fy = y + (sy + .5f) / 4f;
                    var d = MathF.Sqrt((fx - cx) * (fx - cx) + (fy - cy) * (fy - cy));
                    if (Inside(fx, fy, tip, bl, br, out _)) { r += 228; g += 212; b += 62; a += 1; }                 // FFX yellow
                    else if (MathF.Abs(d - ringR) < ringW / 2f)
                    {
                        var mid = 1f - MathF.Abs(d - ringR) / (ringW / 2f);                                          // brighter along the middle
                        r += 215 + 30 * mid; g += 95 + 60 * mid; b += 215 + 30 * mid; a += 1;                        // magenta-pink
                    }
                }
                var i = (y * w + x) * 4;
                if (a <= 0) continue;
                px[i] = (byte)Math.Min(255, r / a); px[i + 1] = (byte)Math.Min(255, g / a); px[i + 2] = (byte)Math.Min(255, b / a);
                px[i + 3] = (byte)Math.Min(255, a / 16f * 255f);
            }
            return px;
        }

        private static bool Inside(float x, float y, (float x, float y) a, (float x, float y) b, (float x, float y) c, out float dist)
        {
            float E(float px, float py, (float x, float y) p, (float x, float y) q)
            {
                var ex = q.x - p.x; var ey = q.y - p.y; var len = MathF.Sqrt(ex * ex + ey * ey);
                return ((px - p.x) * ey - (py - p.y) * ex) / len;   // distance to the edge, positive inside (clockwise winding)
            }
            var d1 = E(x, y, a, b); var d2 = E(x, y, b, c); var d3 = E(x, y, c, a);
            var inside = (d1 >= 0 && d2 >= 0 && d3 >= 0) || (d1 <= 0 && d2 <= 0 && d3 <= 0);
            dist = MathF.Min(MathF.Abs(d1), MathF.Min(MathF.Abs(d2), MathF.Abs(d3)));
            return inside;
        }

        /// <summary>An uncompressed B8G8R8A8 .tex: the game's 80-byte header, then the pixels.</summary>
        internal static byte[] Tex(byte[] rgba, int w, int h)   // rgba: B8G8R8A8 pixels
        {
            var o = new byte[80 + w * h * 4];
            BitConverter.GetBytes(0x00800000u).CopyTo(o, 0);   // attribute: 2D texture
            BitConverter.GetBytes(0x1450u).CopyTo(o, 4);       // format: B8G8R8A8
            BitConverter.GetBytes((ushort)w).CopyTo(o, 8);
            BitConverter.GetBytes((ushort)h).CopyTo(o, 10);
            BitConverter.GetBytes((ushort)1).CopyTo(o, 12);    // depth
            o[14] = 1; o[15] = 1;                              // one mip level, one array layer (as the game's own files)
            BitConverter.GetBytes(80u).CopyTo(o, 28);          // the only mip starts after the header
            Buffer.BlockCopy(rgba, 0, o, 80, w * h * 4);   // already B8G8R8A8
            return o;
        }
    }

    /// <summary>
    /// The party member dot (game icon 060421) made invisible: MapMarkerLooks draws a small pointer over it instead.
    /// The files sit in their own "clear" folder, so a map still holding an older picture can be told apart.
    /// </summary>
    internal sealed class PartyPointerArt
    {
        private const string Tag = "BlitzHUD.PartyPointer";
        private const int Priority = 9001;
        private const string Icon = "ui/icon/060000/060421";
        private bool _on;
        private long _next;

        /// <summary>Framework thread. plainSeen: an unswapped dot is on the map, so try again now and then.</summary>
        public void Update(bool on, bool plainSeen)
        {
            if (!on) { if (_on) Remove(); return; }
            var now = Environment.TickCount64;
            if (now < _next || (_on && !plainSeen)) return;
            _next = now + (_on ? 30000 : 3000);
            try
            {
                var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "PointerArt", "clear");
                Directory.CreateDirectory(dir);
                var map = new Dictionary<string, string>();
                foreach (var (end, size) in new[] { (".tex", 32), ("_hr1.tex", 64) })   // the icon's own two sizes
                {
                    var file = Path.Combine(dir, "060421" + end);
                    var tex = MinimapPointerArt.Tex(new byte[size * size * 4], size, size);
                    if (!File.Exists(file) || new FileInfo(file).Length != tex.Length || !File.ReadAllBytes(file).AsSpan().SequenceEqual(tex)) File.WriteAllBytes(file, tex);
                    map[Icon + end] = file;
                }
                int result;
                try { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5").InvokeFunc(Tag, map, string.Empty, Priority); }
                catch { result = KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll").InvokeFunc(Tag, map, string.Empty, Priority); }
                _on = result is 0 or 1;
                if (_on) _next = now + 30000;
            }
            catch { /* Penumbra not loaded yet: try again shortly */ }
        }

        public void Remove()
        {
            _on = false;
            try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5").InvokeFunc(Tag, Priority); }
            catch
            {
                try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll").InvokeFunc(Tag, Priority); }
                catch { /* Penumbra not loaded */ }
            }
        }
    }
}
