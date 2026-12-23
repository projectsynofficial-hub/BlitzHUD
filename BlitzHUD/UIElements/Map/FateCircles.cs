using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// Every FATE's circle in red, whatever picture the game draws it with (small ones and special ones have their own
    /// ring and glow). A FATE's circle is known by where it is: a big round picture with the FATE's own icon in the
    /// middle. The usual two pictures are handled by AreaMapFrame; this has the rest.
    /// </summary>
    internal sealed unsafe class FateCircles
    {
        private readonly record struct Pic(nint Node, Vector2 Centre, float Size, MinimapPointerArt.Source Src, uint Icon);
        private readonly record struct Look(byte Mr, byte Mg, byte Mb, short Ar, short Ag, short Ab);

        private static readonly Vector3 Red = new(255, 36, 31);
        private static readonly Regex IconFile = new(@"/(\d{6})(?:_hr1)?\.tex$", RegexOptions.Compiled);
        private static readonly Dictionary<string, Vector3> _colours = new();   // what colour each picture is by itself
        private static readonly HashSet<string> _logged = new();

        private readonly List<nint> _owners = new();
        private readonly List<Pic> _pics = new();
        private readonly Dictionary<nint, (Look Was, Look Ours)> _red = new();
        private readonly HashSet<uint> _icons = new();

        /// <summary>Right before the map draws.</summary>
        public void Update(AtkUnitBase* a, bool on)
        {
            _pics.Clear(); _icons.Clear();
            if (on)
            {
                var fm = FateManager.Instance();
                if (fm != null)
                    foreach (var f in fm->Fates.AsSpan())
                    {
                        if (f.Value == null) continue;
                        if (f.Value->IconId != 0) _icons.Add(f.Value->IconId);
                        if (f.Value->MapIconId != 0) _icons.Add(f.Value->MapIconId);
                    }
                _icons.Remove(60496);   // the usual fill itself, not an icon
            }
            if (_icons.Count == 0 && _red.Count == 0) return;

            _owners.Clear();
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Walk(m->NodeList[i], true);

            var now = new HashSet<nint>();
            foreach (var icon in _pics)
            {
                if (!_icons.Contains(icon.Icon)) continue;
                foreach (var p in _pics)
                {
                    if (p.Node == icon.Node || _icons.Contains(p.Icon) || p.Icon is 60443 or 60421 || p.Icon != 0 && p.Icon / 1000 != 60) continue;   // (not you, the party or a quest)
                    if (p.Icon == 0 && !p.Src.File.Contains("areamap") && !p.Src.File.Contains("navimap")) continue;
                    if (Usual(p.Src) || p.Size < icon.Size * 1.4f || Vector2.Distance(p.Centre, icon.Centre) > 3f) continue;
                    now.Add(p.Node);
                    Paint((AtkResNode*)p.Node, p.Src);
                }
            }
            // anything that isn't one any more gets its own colours back, unless the game has already given it new ones
            foreach (var p in _pics)
                if (!now.Contains(p.Node) && _red.Remove(p.Node, out var r) && Read((AtkResNode*)p.Node) == r.Ours) Write((AtkResNode*)p.Node, r.Was);
        }

        private static bool Usual(MinimapPointerArt.Source s) =>
            s.File.EndsWith("/060496.tex") || s.File.EndsWith("/060496_hr1.tex") || (s.File.Contains("areamap") && s.U == 252 && s.V == 32 && s.W == 40 && s.H == 40);

        private void Walk(AtkResNode* n, bool shown)
        {
            if (n == null || _owners.Count > 5) return;
            shown &= n->IsVisible();
            if (n->Type == NodeType.Image)
            {
                if (!shown && !_red.ContainsKey((nint)n)) return;
                var src = default(MinimapPointerArt.Source); uint icon = 0;
                foreach (var s in MinimapPointerArt.SourcesOf(n)) { src = s; if (IconFile.Match(s.File) is { Success: true } hit) icon = uint.Parse(hit.Groups[1].Value); break; }
                if (src.File == null && !_red.ContainsKey((nint)n)) return;
                if (src.File == null) src.File = "";
                var (c, scale) = Place(n);
                _pics.Add(new Pic((nint)n, shown && src.File != "" ? c : new Vector2(float.MinValue), MathF.Max(n->Width, n->Height) * scale, src, icon));
                return;
            }
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            _owners.Add((nint)n);
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) Walk(cm->NodeList[j], shown);
            _owners.RemoveAt(_owners.Count - 1);
        }

        /// <summary>Middle of a picture in the window, and how big it's shown.</summary>
        private (Vector2, float) Place(AtkResNode* n)
        {
            var up = _owners.Count - 1;
            var p = new Vector2(n->Width / 2f, n->Height / 2f); var scale = 1f;
            for (var q = n; q != null;)
            {
                var o = new Vector2(q->OriginX, q->OriginY);
                var v = (p - o) * new Vector2(q->ScaleX, q->ScaleY);
                var (s, c) = MathF.SinCos(q->Rotation);
                p = new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c) + o + new Vector2(q->X, q->Y);
                scale *= q->ScaleX;
                var next = q->ParentNode;
                if (up >= 0 && (next == null || (nint)next == _owners[up])) { next = (AtkResNode*)_owners[up]; up--; }
                q = next;
            }
            return (p, scale);
        }

        private void Paint(AtkResNode* n, MinimapPointerArt.Source src)
        {
            var from = ColourOf(src);
            var have = Read(n);
            (byte M, short A) One(float w, float f)
            {
                var m = Math.Clamp(w * 85f / MathF.Max(f, 1f), 0f, 255f);
                return ((byte)m, (short)MathF.Round(w - f * m / 100f));
            }
            var (r, g, b) = (One(Red.X, from.X), One(Red.Y, from.Y), One(Red.Z, from.Z));
            var ours = new Look(r.M, g.M, b.M, r.A, g.A, b.A);
            if (_red.TryGetValue((nint)n, out var was) && have == was.Ours && ours == was.Ours) return;
            // the game may give it its own colour again at any time: that's then what it goes back to
            _red[(nint)n] = (_red.ContainsKey((nint)n) && have == was.Ours ? was.Was : have, ours);
            Write(n, ours);
            Log(src, have, from);
        }

        private static Look Read(AtkResNode* n) => new(n->MultiplyRed, n->MultiplyGreen, n->MultiplyBlue, n->AddRed, n->AddGreen, n->AddBlue);

        private static void Write(AtkResNode* n, Look l)
        {
            n->MultiplyRed = l.Mr; n->MultiplyGreen = l.Mg; n->MultiplyBlue = l.Mb;
            n->MultiplyRed_2 = l.Mr; n->MultiplyGreen_2 = l.Mg; n->MultiplyBlue_2 = l.Mb;
            n->AddRed = l.Ar; n->AddGreen = l.Ag; n->AddBlue = l.Ab;
            n->AddRed_2 = l.Ar; n->AddGreen_2 = l.Ag; n->AddBlue_2 = l.Ab;
        }

        /// <summary>The average colour of the picture's solid parts, read from the game's file once.</summary>
        private static Vector3 ColourOf(MinimapPointerArt.Source s)
        {
            var key = $"{s.File} {s.U},{s.V} {s.W}x{s.H}";
            if (_colours.TryGetValue(key, out var c)) return c;
            c = new Vector3(60, 170, 230);   // if it can't be read: the game's own cyan
            try
            {
                var tex = KingdomHeartsPlugin.Dm.GetFile<Lumina.Data.Files.TexFile>(s.File);
                if (tex != null)
                {
                    int w = tex.Header.Width, h = tex.Header.Height, k = s.File.Contains("_hr1") ? 2 : 1;
                    var px = tex.ImageData;   // B8G8R8A8
                    double r = 0, g = 0, b = 0, sum = 0;
                    for (var y = s.V * k; y < Math.Min(h, (s.V + s.H) * k); y++)
                        for (var x = s.U * k; x < Math.Min(w, (s.U + s.W) * k); x++)
                        {
                            var i = (y * w + x) * 4;
                            double al = px[i + 3];
                            if (al < 24) continue;
                            b += px[i] * al; g += px[i + 1] * al; r += px[i + 2] * al; sum += al;
                        }
                    if (sum > 0) c = new Vector3((float)(r / sum), (float)(g / sum), (float)(b / sum));
                }
            }
            catch { /* the cyan will do */ }
            return _colours[key] = c;
        }

        /// <summary>Each kind of circle once, so the next odd one can be looked up.</summary>
        private static void Log(MinimapPointerArt.Source s, Look was, Vector3 colour)
        {
            var line = $"fate circle: {s.File} {s.U},{s.V} {s.W}x{s.H}, was mult {was.Mr},{was.Mg},{was.Mb} add {was.Ar},{was.Ag},{was.Ab}, picture colour {colour.X:0},{colour.Y:0},{colour.Z:0}";
            if (!_logged.Add($"{s.File} {s.U},{s.V}")) return;
            try
            {
                var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "MapColour");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "circle-log.txt"), $"{DateTime.Now:HH:mm:ss}  {line}{Environment.NewLine}");
            }
            catch { /* logging only */ }
        }
    }
}
