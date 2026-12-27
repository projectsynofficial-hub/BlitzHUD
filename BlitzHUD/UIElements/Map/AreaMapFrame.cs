using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The big map (M) in the Blitz HUD theme. The game's own window stays fully usable: its frame and
    /// buttons are tinted navy in place (so every button still works), the coordinates under the map are
    /// recoloured to the HUD's white-on-navy, and the window itself gets the Proto-Alphabet script band on its
    /// top edge and white corner brackets hugging its frame.
    /// </summary>
    public sealed unsafe class AreaMapFrame : IDisposable
    {
        private bool _tinted;
        private readonly Dictionary<nint, (ByteColor text, ByteColor edge)> _textWas = new();
        private readonly HashSet<nint> _notCoords = new();
        private nint _addon;

        public AreaMapFrame()
        {
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PreDraw, "AreaMap", OnPreDraw);
            KingdomHeartsPlugin.Lc.RegisterListener(AddonEvent.PreDraw, "_NaviMap", OnMiniPreDraw);
            KingdomHeartsPlugin.Cs.TerritoryChanged += PrepareZone;
            KingdomHeartsPlugin.Fw.RunOnFrameworkThread(() => PrepareZone(KingdomHeartsPlugin.Cs.TerritoryType));
        }

        /// <summary>The look the map pictures are made in. The minimap and the big map share them.</summary>
        private static int Look => Math.Clamp(Cfg.MinimapStyle, 0, 3);
        private int _look = -1;

        /// <summary>
        /// On entering a zone (during the loading screen), redraw all its maps straight away, so the blue
        /// versions are swapped in before the game loads them: no parchment or half-tinted map on arrival.
        /// </summary>
        private void PrepareZone(uint territory)
        {
            if (territory == 0) return;
            var style = Look;
            if (style == 0) return;
            try
            {
                var all = new List<string>();
                foreach (var m in KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Map>())
                {
                    var id = m.Id.ToString();
                    if (string.IsNullOrEmpty(id) || !id.Contains('/')) continue;
                    var path = $"ui/map/{id}/{id.Replace("/", "")}_m.tex";
                    if (m.TerritoryType.RowId == territory) _mapArt.Want(path, style);
                    if (Outdoors.IsMatch(id) && !all.Contains(path)) all.Add(path);
                }
                // and everywhere else you can look at from here: towns, fields, housing, and the region and world maps
                _mapArt.Prepare(all, style);
            }
            catch (Exception e) { KingdomHeartsPlugin.Pl.Debug("Map prepare: " + e.Message); }
        }

        private static readonly System.Text.RegularExpressions.Regex Outdoors = new(@"^(?:[a-z]\d[tfh]\d|region|world)/\d\d$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private bool _miniTinted;

        // the player marker on the minimap, read before the map draws (FFX look: we draw our own and hide the game's)
        private Vector2 _pinCentre;
        private float _pinScale = 1f;
        private bool _pinValid;
        private nint _pinHidden;
        private readonly MinimapPointerArt _pointerArt = new();
        private readonly MapRecolorArt _mapArt = new();
        private readonly PartyPointerArt _partyArt = new();
        private readonly MapMarkerLooks _miniLooks = new(), _bigLooks = new();   // party pointers and edge arrows
        public string MapColourStatus => _mapArt.Status;

        /// <summary>
        /// A map picture: ask for its file in the chosen look, colour it to match whichever one is showing, and when
        /// that's not the one it should be, have the game load it again (so a change of look shows right away).
        /// </summary>
        private void MapPicture(AtkResNode* n, int style)
        {
            var showing = 0;
            foreach (var src in MinimapPointerArt.SourcesOf(n))
            {
                if (!src.File.StartsWith("ui/map/")) continue;
                if (MapRecolorArt.Traced(src.Disk)) { _traced = true; _picture = (nint)n; }
                if (MinimapPointerArt.IsOurs(src)) showing = MapRecolorArt.StyleOf(src.Disk);
                if (style != 0) _mapArt.Want(src.File, style);
                var want = _mapArt.Wanted(src.File);
                if (want != null && !Same(want, showing == 0 ? "" : src.Disk)) Reload(src.File, want);
            }
            // Blue Blitz and bright blue are a redrawn picture WITH a tint on top. The Final Fantasy X one has its real colours, and the
            // tint looks wrong on the game's own parchment
            MiniColour(n, showing);
        }

        private nint _picture;
        private bool _traced;   // the map just looked at is a traced Final Fantasy X one, so it gets the grid
        private readonly MapGrid _miniGrid = new(), _bigGrid = new();
        private uint _sizeOf; private float _sizeFactor = 100f;

        private float SizeFactor()
        {
            var id = KingdomHeartsPlugin.Cs.MapId;
            if (id == _sizeOf) return _sizeFactor;
            _sizeOf = id; _sizeFactor = 100f;
            try { foreach (var m in KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Map>()) if (m.RowId == id) { if (m.SizeFactor > 0) _sizeFactor = m.SizeFactor; break; } } catch { /* 100 it is */ }
            return _sizeFactor;
        }

        // ---------- the minimap's own compass and frame ----------

        private readonly Dictionary<nint, byte> _dressing = new();   // the parts that are off, and how bright they were

        /// <summary>
        /// The parts of the minimap sheet that make up the compass and the frame, off or back on. The letters are the
        /// compass; there are two frames, one inside the other, and the inner one has the compass circle in it.
        /// </summary>
        private void Dressing(AtkUnitBase* a, bool compass, bool frame)
        {
            var nav = (FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)a;
            // the gear goes with the compass, + and - with the frame (the scroll wheel still zooms)
            Button((AtkComponentBase*)nav->LockNorthCheckbox, compass);
            Button((AtkComponentBase*)nav->ZoomInButton, frame);
            Button((AtkComponentBase*)nav->ZoomOutButton, frame);
            if (compass && frame && _dressing.Count == 0) return;
            var seen = new HashSet<nint>();
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Dressing(m->NodeList[i], compass, frame, seen, 0);
            if (_dressing.Count > seen.Count) foreach (var k in new List<nint>(_dressing.Keys)) if (!seen.Contains(k)) _dressing.Remove(k);   // the minimap was rebuilt
        }

        private readonly HashSet<nint> _buttonsOff = new();

        private void Button(AtkComponentBase* b, bool on)
        {
            if (b == null || b->OwnerNode == null) return;
            var n = (AtkResNode*)b->OwnerNode;
            if (!on)
            {
                if (n->IsVisible()) _buttonsOff.Add((nint)n);
                n->NodeFlags &= ~NodeFlags.Visible;
            }
            else if (_buttonsOff.Remove((nint)n)) n->NodeFlags |= NodeFlags.Visible;
        }

        private void Dressing(AtkResNode* n, bool compass, bool frame, HashSet<nint> seen, int depth)
        {
            if (n == null || depth > 4) return;
            if (n->Type == NodeType.Image)
            {
                var hide = DressingOf((AtkImageNode*)n) switch { 1 => !compass, 2 => !frame, 3 => !compass || !frame, _ => false };
                if (hide)
                {
                    if (n->Color.A != 0) _dressing[(nint)n] = n->Color.A;
                    n->Color.A = 0; n->Alpha_2 = 0; seen.Add((nint)n);
                }
                else if (_dressing.Remove((nint)n, out var was)) { n->Color.A = was; n->Alpha_2 = was; }
                return;
            }
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) Dressing(cm->NodeList[j], compass, frame, seen, depth + 1);
        }

        /// <summary>1 a compass letter, 2 the frame, 3 the inner frame with the circle, 0 anything else.</summary>
        private static int DressingOf(AtkImageNode* img)
        {
            if (img->PartsList == null || img->PartId >= img->PartsList->PartCount) return 0;
            var p = img->PartsList->Parts[img->PartId];
            if (p.UldAsset == null) return 0;
            var file = MinimapPointerArt.FileOf(p.UldAsset);
            if (!file.Contains("navimap") || file.Contains("mask")) return 0;
            var x = p.U + p.Width / 2; var y = p.V + p.Height / 2;
            if (p.Width >= 140 && p.Height >= 140) return x < 176 ? 3 : 2;
            return y >= 176 && x is >= 182 and <= 284 && p.Width <= 40 ? 1 : 0;   // N W E S along the bottom of the sheet
        }

        private static bool Same(string a, string b) =>
            a == "" || b == "" ? a == b : string.Equals(Tail(a), Tail(b), StringComparison.OrdinalIgnoreCase);

        private static string Tail(string path) { var p = path.Replace('\\', '/'); var i = p.LastIndexOf("/MapColour/", StringComparison.OrdinalIgnoreCase); return i < 0 ? p : p[i..]; }

        private readonly Dictionary<string, (string Want, long At, int Tries)> _reloads = new();

        /// <summary>
        /// Has the game load a map picture again. It keeps one copy for as long as anything shows it, so every node
        /// with it (minimap and big map) lets go first, then each asks for it anew and gets whatever is in place now.
        /// Tried a few times at most: Penumbra can need a moment to take over.
        /// </summary>
        private void Reload(string path, string want)
        {
            var now = Environment.TickCount64;
            var r = _reloads.GetValueOrDefault(path);
            if (r.Want != want) r = (want, now - 850, 0);
            if (r.Tries >= 6 || now - r.At < 900) { _reloads[path] = r; return; }
            _reloads[path] = (want, now, r.Tries + 1);
            var assets = new List<nint>();
            foreach (var name in new[] { "_NaviMap", "AreaMap" })
            {
                var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                if (a == null) continue;
                var m = &a->UldManager;
                for (var i = 0; i < m->NodeListCount; i++) Showing(m->NodeList[i], path, assets, 0);
            }
            foreach (var x in assets) ((AtkUldAsset*)x)->AtkTexture.ReleaseTexture();
            foreach (var x in assets) ((AtkUldAsset*)x)->AtkTexture.LoadTexture(path, 1);
        }

        private static void Showing(AtkResNode* n, string path, List<nint> assets, int depth)
        {
            if (n == null || depth > 5) return;
            if (n->Type == NodeType.Image)
            {
                var img = (AtkImageNode*)n;
                if (img->PartsList == null || img->PartId >= img->PartsList->PartCount) return;
                var asset = img->PartsList->Parts[img->PartId].UldAsset;
                if (asset != null && !assets.Contains((nint)asset) && MinimapPointerArt.FileOf(asset) == path) assets.Add((nint)asset);
                return;
            }
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) Showing(cm->NodeList[j], path, assets, depth + 1);
        }

        public string PointerStatus => _pointerArt.Status;
        private long _pinAt;

        /// <summary>
        /// The minimap picture recoloured (only the map picture itself: markers, icons and the frame keep their
        /// colours). In the FFX look, your arrow also becomes FFX's yellow pointer in a pink ring.
        /// </summary>
        private void OnMiniPreDraw(AddonEvent type, AddonArgs args)
        {
            var a = (AtkUnitBase*)args.Addon.Address;
            _pinValid = false;
            if (a == null) return;
            var style = Cfg.MinimapStyle;   // 0 the game's parchment, 1 bright blue, 2 Blue Blitz, 3 Final Fantasy X
            if (Look != _look)
            {
                // the look was just changed: start on this zone's maps, then the rest
                _look = Look; _reloads.Clear();
                if (_look == 0) _mapArt.Clear();
                PrepareZone(KingdomHeartsPlugin.Cs.TerritoryType);
            }
            var nav = (FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)a;
            var img = (AtkResNode*)nav->MapImage;
            Light(((FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&nav->NaviMap)->PlayerCone, Cfg.MapLight);
            _traced = false;
            {
                if (img != null)
                {
                    MapPicture(img, style);
                }
                else { var m = &a->UldManager; for (var i = 0; i < m->NodeListCount; i++) Mini(m->NodeList[i], style, 0); }
            }
            _miniTinted = style != 0;
            var traced = _traced;
            Dressing(a, Cfg.MinimapCompass, Cfg.MinimapFrame);
            // FATE circles on the minimap: red, like the big map
            { var mm = &a->UldManager; for (var i = 0; i < mm->NodeListCount; i++) MiniCircles(mm->NodeList[i], style != 0, img, 0); }
            _miniCircles.Update(a, style != 0);

            var map = (FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&nav->NaviMap;
            var pin = (AtkResNode*)map->PlayerPin;
            var ffx = style >= 2 && Cfg.MinimapFfxPointer;
            // best: swap the arrow's own picture for FFX's pointer (the game still places and turns it)
            var found = ffx && pin != null ? MinimapPointerArt.SourcesOf(pin) : new List<MinimapPointerArt.Source>();
            // (nothing to read for a moment, as in a loading screen: leave the swap alone rather than take it off and put it back)
            if (!ffx || found.Count > 0) _pointerArt.Update(found, Cfg.ArtMinimap);
            _miniLooks.Squares = style == 3;
            _miniLooks.Ringed = style == 3;   // the way to your active quest as Final Fantasy X shows it: a red pointer in the ring
            _miniLooks.PerStep = style == 3 ? _miniGrid.PerStep : 0f;
            _miniLooks.Update(a, nav, style != 0, ffx);
            // how much of the picture shows: to the frame's inside edge, or to the picture's own edge without one
            if (style == 3 && traced) _miniGrid.Mini(nav, _miniLooks.MapTurn(nav), !Cfg.ArtMinimap, !Cfg.MinimapFrame ? 0.886f : Cfg.MinimapCompass ? 0.807f : 0.84f, SizeFactor(), _miniLooks.Covers);
            else _miniGrid.Off();
            _partyArt.Update(ffx, _miniLooks.SawPlainDot || _bigLooks.SawPlainDot);
            // nothing else is touched: until the swap is in, the game's own arrow shows as it always did
            _pinValid = false;
            if (_pinHidden != 0) { if (pin != null && (nint)pin == _pinHidden) TintPin(pin, false); _pinHidden = 0; }
        }

        private readonly Dictionary<nint, byte> _light = new();   // the lights that are off, and how bright they were

        /// <summary>The light that shows which way your camera faces.</summary>
        private void Light(AtkImageNode* cone, bool on)
        {
            if (cone == null) return;
            var n = (AtkResNode*)cone;
            if (on)
            {
                if (_light.Remove((nint)n, out var was)) { n->Color.A = was; n->Alpha_2 = was; }
                return;
            }
            if (n->Color.A != 0) _light[(nint)n] = n->Color.A;
            n->Color.A = 0; n->Alpha_2 = 0;
        }

        /// <summary>The arrow's pictures in FFX yellow (or back to normal).</summary>
        private static void TintPin(AtkResNode* pin, bool on)
        {
            pin->Color.A = 255;
            if ((ushort)pin->Type < 1000) { if (pin->Type == NodeType.Image) Set(pin, on, 100, 82, 18, 30, 22, 0); return; }
            var comp = ((AtkComponentNode*)pin)->Component;
            if (comp == null) return;
            var cm = &comp->UldManager;
            for (var i = 0; i < cm->NodeListCount; i++)
            {
                var n = cm->NodeList[i];
                if (n != null && n->Type == NodeType.Image) Set(n, on, 100, 82, 18, 30, 22, 0);
            }
        }

        private static void MiniColour(AtkResNode* n, int style)
        {
            if (style == 2) Set(n, true, 121, 132, 156, -122, -90, -55);         // FFX: pale grey-blue ground, deep slate everything else
            else if (style == 1) Set(n, true, 105, 137, 181, -117, -111, -55); // bright: sky-blue ground, navy ink
            else Set(n, false, 100, 100, 100, 0, 0, 0);
        }

        /// <summary>Fallback when the map picture isn't found by name: every large picture in the minimap.</summary>
        private static void Mini(AtkResNode* n, int style, int depth)
        {
            if (n == null || depth > 4) return;
            if (n->Type == NodeType.Image && n->Width >= 120 && n->Height >= 120) MiniColour(n, style);
            if ((ushort)n->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null) return;
                var cm = &comp->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++) Mini(cm->NodeList[j], style, depth + 1);
            }
        }

        /// <summary>FFX's pink ring around your (yellow) arrow, the size of the arrow's own box.</summary>
        private void DrawMiniPointer()
        {
            if (!_pinValid || KingdomHeartsPlugin.Gui.GameUiHidden || Environment.TickCount64 - _pinAt > 150) return;   // the minimap stopped drawing
            var dl = ImGui.GetBackgroundDrawList();
            dl.AddCircle(_pinCentre, _pinScale, ImGui.GetColorU32(new Vector4(1f, 0.55f, 0.85f, 1f)), 32, 2.4f);
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PreDraw, "AreaMap", OnPreDraw);
            KingdomHeartsPlugin.Lc.UnregisterListener(AddonEvent.PreDraw, "_NaviMap", OnMiniPreDraw);
            KingdomHeartsPlugin.Cs.TerritoryChanged -= PrepareZone;
            _pointerArt.Dispose();
            _partyArt.Remove();
            _mapArt.Dispose();
            _miniLooks.Squares = _bigLooks.Squares = _miniLooks.Ringed = _bigLooks.Ringed = false;
            var mini = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            if (mini != null) { var mm = &mini->UldManager; for (var i = 0; i < mm->NodeListCount; i++) MiniCircles(mm->NodeList[i], false, null, 0); }
            if (mini != null) _miniCircles.Update(mini, false);
            if (mini != null) Dressing(mini, true, true);
            if (mini != null) Light(((FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&((FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)mini)->NaviMap)->PlayerCone, true);
            if (mini != null) _miniLooks.Update(mini, (FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)mini, false, false);
            if (mini != null && _miniTinted)
            {
                var nav = (FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)mini;
                if (nav->MapImage != null) MiniColour((AtkResNode*)nav->MapImage, 0);
                else { var mm = &mini->UldManager; for (var i = 0; i < mm->NodeListCount; i++) Mini(mm->NodeList[i], 0, 0); }
            }
            if (mini != null && _pinHidden != 0)
            {
                var pin = (AtkResNode*)((FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&((FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)mini)->NaviMap)->PlayerPin;
                if (pin != null && (nint)pin == _pinHidden) TintPin(pin, false);
            }
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("AreaMap", 1).Address;
            if (a != null) _bigLooks.Update(a, null, false, false);
            if (a != null) Light(((FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&((FFXIVClientStructs.FFXIV.Client.UI.AddonAreaMap*)a)->AreaMap)->PlayerCone, true);
            if (a != null && _tinted) Apply(a, false, false);
        }

        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private void OnPreDraw(AddonEvent type, AddonArgs args)
        {
            var a = (AtkUnitBase*)args.Addon.Address;
            if (a == null) return;
            if (_addon != (nint)a) { _textWas.Clear(); _notCoords.Clear(); _exitWas.Clear(); _addon = (nint)a; }   // window rebuilt: forget old nodes
            var on = Cfg.MapWindowTheme;
            var map = Look != 0;
            _traced = false;
            Apply(a, on, map);
            var traced = _traced;
            _tinted = on || map;
            Light(((FFXIVClientStructs.FFXIV.Client.UI.Atk2DMap*)&((FFXIVClientStructs.FFXIV.Client.UI.AddonAreaMap*)a)->AreaMap)->PlayerCone, Cfg.MapLight);
            _bigLooks.Squares = _bigLooks.Ringed = Look == 3;
            _bigLooks.Update(a, null, false, Cfg.MinimapStyle >= 2 && Cfg.MinimapFfxPointer);
            if (Look == 3 && traced) _bigGrid.Big((FFXIVClientStructs.FFXIV.Client.UI.AddonAreaMap*)a, (AtkImageNode*)_picture, _bigLooks.Covers); else _bigGrid.Off();
        }

        private void Apply(AtkUnitBase* a, bool on, bool mapOn)
        {
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Walk(m->NodeList[i], on, mapOn, 0, Part.Window);
            _bigCircles.Update(a, mapOn);
            if (!on) { _textWas.Clear(); _notCoords.Clear(); }
        }

        private enum Part { Window, Button, Map }

        /// <summary>
        /// Frames take a navy tint; the gold buttons down the side (and the zoom slider) turn Blitz blue; the
        /// parchment map picture turns deep sea blue (the markers on it are small and keep their colours);
        /// the coordinates line is recoloured.
        /// </summary>
        private void Walk(AtkResNode* n, bool on, bool mapOn, int depth, Part part)
        {
            if (n == null || depth > 4) return;
            switch (n->Type)
            {
                case NodeType.NineGrid:
                    if (part == Part.Map) break;
                    if (part == Part.Button) Set(n, on, 45, 75, 140, 0, 10, 30); else Set(n, on, 28, 46, 112, 0, 0, 0);
                    break;
                case NodeType.Image:
                    if (part == Part.Button) Set(n, on, 45, 75, 140, 0, 10, 30);
                    // what a picture is goes by its file, not its size (FATE circles are big nodes too):
                    // the zone's map file (or our redrawn copy of it) is the map; other UI-sheet pictures are area circles
                    else if (part == Part.Map && IsMapFile(n)) MapPicture(n, mapOn ? Look : 0);   // the same pictures as the minimap
                    else if (part == Part.Map) AreaCircle(n, mapOn);
                    // worked out from the big map's own colours (light tan ~213,199,142, dark ~129,107,38) so its
                    // light ground and dark edges land on the same slate blues as the minimap
                    break;
                case NodeType.Text:
                    if (part != Part.Map) Coords((AtkTextNode*)n, on);
                    else ExitLabel((AtkTextNode*)n, mapOn);
                    break;
            }
            if ((ushort)n->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null) return;
                var kind = comp->GetComponentType();
                var next = part == Part.Map ? Part.Map
                    : kind == ComponentType.Map ? Part.Map
                    : kind is ComponentType.Button or ComponentType.CheckBox or ComponentType.RadioButton or ComponentType.Slider ? Part.Button
                    : part;
                var cm = &comp->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++) Walk(cm->NodeList[j], on, mapOn, depth + 1, next);
            }
        }

        /// <summary>Multiply (percent, 100 = unchanged) and add (-255..255) colour on a node; off puts it back to plain.</summary>
        private static void Set(AtkResNode* n, bool on, byte mr, byte mg, byte mb, short ar, short ag, short ab)
        {
            if (!on) { mr = mg = mb = 100; ar = ag = ab = 0; }
            n->MultiplyRed = mr; n->MultiplyGreen = mg; n->MultiplyBlue = mb;
            n->MultiplyRed_2 = mr; n->MultiplyGreen_2 = mg; n->MultiplyBlue_2 = mb;
            n->AddRed = ar; n->AddGreen = ag; n->AddBlue = ab;
            n->AddRed_2 = ar; n->AddGreen_2 = ag; n->AddBlue_2 = ab;
        }

        /// <summary>
        /// Is this picture the zone's map (or our redrawn copy of it)?
        /// </summary>
        private static bool IsMapFile(AtkResNode* n)
        {
            foreach (var src in MinimapPointerArt.SourcesOf(n))
                if (src.File.StartsWith("ui/map/") || (MinimapPointerArt.IsOurs(src) && src.Disk.Contains("MapColour", StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }

        /// <summary>
        /// FATE area circles in red. Found by looking at what the map is made of: a FATE circle is two
        /// pictures, the round fill (game icon 060496, which the game colours blue itself) and the dotted ring (the
        /// 40x40 spot at 252,32 on the area-map sheet). Only those two are recoloured; when the look is off they're
        /// left to the game, which puts its own blue back.
        /// </summary>
        private void AreaCircle(AtkResNode* n, bool on)
        {
            var mine = false;
            foreach (var src in MinimapPointerArt.SourcesOf(n))
            {
                var fill = src.File.EndsWith("/060496.tex") || src.File.EndsWith("/060496_hr1.tex");
                var ring = src.File.Contains("areamap") && src.U == 252 && src.V == 32 && src.W == 40 && src.H == 40;
                if (!fill && !ring) continue;
                if (!on) { if (_circles.Remove((nint)n)) { if (fill) Set(n, true, 0, 60, 100, 0, 48, 128); else Set(n, false, 100, 100, 100, 0, 0, 0); } return; }   // the game's own blue
                if (fill) Set(n, true, 100, 14, 12, 30, 0, 0);    // the white fill
                else Set(n, true, 255, 14, 12, 60, 0, 0);         // the cyan dots: red pushed up, green and blue down
                _circles.Add((nint)n); mine = true;
            }
            // the game reuses these pictures: one that stopped being a FATE circle mustn't stay red
            if (!mine && _circles.Remove((nint)n)) Set(n, false, 100, 100, 100, 0, 0, 0);
        }

        private readonly FateCircles _bigCircles = new(), _miniCircles = new();   // the ones drawn with other pictures
        private readonly HashSet<nint> _circles = new();   // the pictures that are red right now

        private void MiniCircles(AtkResNode* n, bool on, AtkResNode* mapImage, int depth)
        {
            if (n == null || depth > 5) return;
            if (n->Type == NodeType.Image && n != mapImage) AreaCircle(n, on);
            if ((ushort)n->Type >= 1000 && ((AtkComponentNode*)n)->Component != null)
            {
                var cm = &((AtkComponentNode*)n)->Component->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++) MiniCircles(cm->NodeList[j], on, mapImage, depth + 1);
            }
        }

        private readonly Dictionary<nint, ByteColor> _exitWas = new();

        /// <summary>
        /// The names by the arrows into the next areas (the game draws them in pale cyan, unlike the white place
        /// names): FFX green on the blue map.
        /// </summary>
        private void ExitLabel(AtkTextNode* t, bool on)
        {
            var key = (nint)t;
            if (!on)
            {
                if (_exitWas.Remove(key, out var was)) t->TextColor = was;
                return;
            }
            var cur = t->TextColor;
            var ours = cur.R == 120 && cur.G == 235 && cur.B == 120;
            var c = ours && _exitWas.TryGetValue(key, out var orig) ? orig : cur;   // the game re-colours labels when the map changes
            var cyan = c.B > c.R + 25 && c.G > c.R + 15;   // pale cyan, not white or gold
            if (!cyan) { _exitWas.Remove(key); return; }
            _exitWas[key] = c;
            t->TextColor = new ByteColor { R = 120, G = 235, B = 120, A = c.A };
        }

        /// <summary>"X: 15.9 Y: 14.2" under the map: bright white with a navy edge instead of map beige.</summary>
        private void Coords(AtkTextNode* t, bool on)
        {
            var key = (nint)t;
            if (!on)
            {
                if (_textWas.TryGetValue(key, out var was)) { t->TextColor = was.text; t->EdgeColor = was.edge; }
                return;
            }
            if (!_textWas.ContainsKey(key))
            {
                if (_notCoords.Contains(key)) return;
                string s;
                try { s = Dalamud.Memory.MemoryHelper.ReadSeString(&t->NodeText).TextValue; } catch { return; }
                if (!(s.Contains("X:") && s.Contains("Y:"))) { if (s.Length > 0) _notCoords.Add(key); return; }
                _textWas[key] = (t->TextColor, t->EdgeColor);
            }
            t->TextColor = new ByteColor { R = 236, G = 246, B = 255, A = 255 };
            t->EdgeColor = new ByteColor { R = 8, G = 22, B = 70, A = 255 };
        }

        private static ISharedImmediateTexture Tex(string name) =>
            ImageDrawing.GetSharedTexture(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "ChatFrame", name + ".png"));

        /// <summary>The dressing around the open map window, drawn behind everything of ours.</summary>
        public void Draw()
        {
            _miniGrid.Draw();
            DrawMiniPointer();
            _miniLooks.Area = _miniGrid.Area; _miniLooks.AreaRound = !Cfg.ArtMinimap; _bigLooks.Area = _bigGrid.Area;
            _miniLooks.Draw();
            _bigGrid.Draw();
            _bigLooks.Draw();
            if (!Cfg.MapWindowTheme || KingdomHeartsPlugin.Gui.GameUiHidden) return;
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("AreaMap", 1).Address;
            if (a == null || !a->IsVisible || a->RootNode == null) return;
            if (!WindowRect(a, out var min, out var max)) return;
            var dl = ImGui.GetBackgroundDrawList();
            uint Col(float r, float g, float b, float al) => ImGui.GetColorU32(new Vector4(r, g, b, al));

            // script band sitting on the frame's top edge, exactly as wide as the window
            const float tileW = 373f, tileH = 24f, gap = 12f;
            var bs = Math.Clamp(a->Scale, .6f, 1.4f) * .85f;
            var bh = tileH * bs;
            var top = min.Y - bh;
            var w = max.X - min.X;
            dl.PushClipRect(new Vector2(min.X, top), new Vector2(max.X, min.Y), true);
            dl.AddImage(Tex("script_band_plain").GetWrapOrEmpty().Handle, new Vector2(min.X, top), new Vector2(max.X, min.Y), Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
            var tw = tileW * bs;
            var count = Math.Max(1, (int)MathF.Floor(w / tw));
            var x0 = min.X + (w - count * tw + gap * bs) / 2f;
            var tex = Tex("script_band").GetWrapOrEmpty().Handle;
            for (var i = 0; i < count; i++)
                dl.AddImage(tex, new Vector2(x0 + i * tw, top), new Vector2(x0 + (i + 1) * tw, min.Y), Vector2.Zero, Vector2.One, Col(1, 1, 1, 1));
            dl.PopClipRect();

            // white corner brackets just outside the frame (the band's top counts as the frame's top)
            var bMin = new Vector2(min.X - 3, top - 3);
            var bMax = max + new Vector2(3, 3);
            var L = 22f; var bc = Col(0.88f, 0.95f, 1f, 1f); const float t = 2.5f;
            dl.AddLine(bMin, bMin + new Vector2(L, 0), bc, t);
            dl.AddLine(bMin, bMin + new Vector2(0, L), bc, t);
            dl.AddLine(new Vector2(bMax.X, bMin.Y), new Vector2(bMax.X - L, bMin.Y), bc, t);
            dl.AddLine(new Vector2(bMax.X, bMin.Y), new Vector2(bMax.X, bMin.Y + L), bc, t);
            dl.AddLine(new Vector2(bMin.X, bMax.Y), new Vector2(bMin.X + L, bMax.Y), bc, t);
            dl.AddLine(new Vector2(bMin.X, bMax.Y), new Vector2(bMin.X, bMax.Y - L), bc, t);
            dl.AddLine(bMax, bMax - new Vector2(L, 0), bc, t);
            dl.AddLine(bMax, bMax - new Vector2(0, L), bc, t);
        }

        /// <summary>Screen rectangle of the window's own frame (its window component), not the whole addon.</summary>
        private static bool WindowRect(AtkUnitBase* a, out Vector2 min, out Vector2 max)
        {
            min = max = default;
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || (ushort)n->Type < 1000 || !n->IsVisible()) continue;
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null || comp->GetComponentType() != ComponentType.Window) continue;
                var sc = 1f;
                for (var p = n; p != null; p = p->ParentNode) sc *= p->ScaleX;
                min = Utilities.Scr.At(n);
                max = min + new Vector2(n->Width * sc, n->Height * sc);
                if (max.X > min.X + 40 && max.Y > min.Y + 40) return true;
            }
            // no window frame found: the window's own box
            var root = a->RootNode;
            var s = a->Scale;
            min = Utilities.Scr.At(root);
            max = min + new Vector2(root->Width * s, root->Height * s);
            return max.X > min.X + 40 && max.Y > min.Y + 40;
        }
    }
}
