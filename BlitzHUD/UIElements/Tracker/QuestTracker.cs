using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Tracker
{
    /// <summary>
    /// Restyles the game's quest tracker (_ToDoList) and the "Current Main Scenario Quest" banner (ScenarioTree).
    /// The game's own list is made fully transparent but stays in place, so hovering and clicking still work;
    /// we read its text every frame and draw a Blitzball-broadcast version exactly on top of it.
    /// Move it with the game's HUD Layout as usual.
    /// </summary>
    public sealed unsafe class QuestTracker : IDisposable
    {
        private const float BasePx = 20f;
        private IFontHandle? _font;
        private bool _hidTodo, _hidScenario;
        private string? _msqTitle;   // the MSQ name read from the banner, so the list can give it the MSQ icon

        private struct Line
        {
            public string Text;
            public Vector2 Pos;     // node top-left on screen
            public Vector2 Size;    // node size on screen
            public float Px;        // font size on screen
            public int Align;       // 0 left, 1 centre, 2 right
            public bool Title;      // gold quest/duty title
            public bool Dim;        // greyed (completed / inactive)
            public bool Button;     // the text of a clickable button (FATE "Level Sync" and the like)
            public Vector2 BtnMin, BtnMax;   // that button's box on screen
        }

        private (Vector2 Off, float H, float Px)? _syncAt;   // where the game had its Level Sync button (its middle, from the FATE's name)
        private readonly List<(Vector2 Min, Vector2 Max, string What)> _rp = new();   // where the roleplay quest was drawn this frame: it's ours too
        private (Vector2 Min, Vector2 Max)? _unsync;   // where the Unsync button was drawn this frame (it's ours, so we take its click)

        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        /// <summary>Are you level synced to the FATE you're in?</summary>
        private static bool Synced()
        {
            var fm = FFXIVClientStructs.FFXIV.Client.Game.Fate.FateManager.Instance();
            return fm != null && fm->CurrentFate != null && fm->SyncedFateId != 0 && fm->SyncedFateId == fm->CurrentFate->FateId;
        }

        /// <summary>The game's own command for ending level sync.</summary>
        private static void Unsync()
        {
            var ui = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
            if (ui == null) return;
            var cmd = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString("/levelsync off");
            if (cmd == null) return;
            try { ui->ProcessChatBoxEntry(cmd, 0, false); }
            finally { cmd->Dtor(true); }
        }

        /// <summary>A small invisible window over the Unsync button, so clicking it doesn't fall through to the game.</summary>
        private void UnsyncClick()
        {
            if (_unsync is not { } b) return;
            ImGui.SetNextWindowPos(b.Min);
            ImGui.SetNextWindowSize(b.Max - b.Min);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            if (ImGui.Begin("##BlitzFateUnsync", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
                                                 ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove))
            {
                ImGui.SetCursorPos(Vector2.Zero);
                var clicked = ImGui.InvisibleButton("##unsync", b.Max - b.Min);
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (clicked) Unsync();
            }
            ImGui.End();
            ImGui.PopStyleVar(2);
        }

        /// <summary>The FATE you're in right now: its name and progress (0-100), read from the game.</summary>
        private static (string Name, int Progress)? CurrentFate()
        {
            var fm = FFXIVClientStructs.FFXIV.Client.Game.Fate.FateManager.Instance();
            if (fm == null || fm->CurrentFate == null) return null;
            var f = fm->CurrentFate;
            string name;
            try { name = Dalamud.Memory.MemoryHelper.ReadSeString(&f->Name).TextValue.Trim(); } catch { return null; }
            return (name, Math.Clamp((int)f->Progress, 0, 100));
        }

        public void Dispose()
        {
            Restore("_ToDoList", ref _hidTodo);
            Restore("ScenarioTree", ref _hidScenario);
            _font?.Dispose();
        }

        // ------------------------------------------------------------------ reading the game's list

        private static AtkUnitBase* Addon(string name) => (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;

        private static void SetHidden(AtkUnitBase* a, bool hidden)
        {
            if (a == null || a->RootNode == null) return;
            var alpha = (byte)(hidden ? 0 : 255);
            a->RootNode->Color.A = alpha;
            a->RootNode->Alpha_2 = alpha;
        }

        private static void Restore(string name, ref bool hid)
        {
            if (!hid) return;
            SetHidden(Addon(name), false);
            hid = false;
        }

        private static float ChainScale(AtkResNode* n)
        {
            var s = 1f;
            for (var p = n; p != null; p = p->ParentNode) s *= p->ScaleX;
            return s;
        }

        private static bool ChainVisible(AtkResNode* n)
        {
            for (var p = n; p != null; p = p->ParentNode)
                if (!p->IsVisible()) return false;
            return true;
        }

        private static void Collect(AtkUldManager* m, float outerScale, List<Line> lines, AtkResNode* button = null)
        {
            if (m == null || m->NodeList == null) return;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || !ChainVisible(n)) continue;

                if (n->Type == NodeType.Text)
                {
                    var t = (AtkTextNode*)n;
                    if (n->Color.A == 0 || t->TextColor.A == 0) continue;
                    var text = Dalamud.Memory.MemoryHelper.ReadSeString(&t->NodeText).TextValue.Replace("\r", "").Trim();
                    if (text.Length == 0) continue;

                    var sc = ChainScale(n) * outerScale;
                    var c = t->TextColor;
                    var align = (t->AlignmentFontType & 0x0F) switch { 2 or 5 or 8 => 2, 1 or 4 or 7 => 1, _ => 0 };
                    lines.Add(new Line
                    {
                        Text = text,
                        Pos = Utilities.Scr.At(n),
                        Size = new Vector2(n->Width * sc, n->Height * sc),
                        Px = MathF.Max(8f, t->FontSize * sc),
                        Align = align,
                        Title = (c.R > 170 && c.G > 120 && c.B < 150)                                         // gold title text
                                || (t->EdgeColor.R > 120 && t->EdgeColor.B < 90 && t->EdgeColor.R > t->EdgeColor.B + 50), // or gold/brown glow
                        Dim = c.R < 170 && c.G < 170 && c.B < 170 && Math.Abs(c.R - c.B) < 30, // grey
                        Button = button != null || text == "Level Sync",
                        BtnMin = button != null ? Utilities.Scr.At((AtkResNode*)button) : default,
                        BtnMax = button != null ? Utilities.Scr.At((AtkResNode*)button) + new Vector2(button->Width, button->Height) * ChainScale(button) * outerScale : default,
                    });
                }
                else if ((ushort)n->Type >= 1000)
                {
                    var comp = ((AtkComponentNode*)n)->Component;
                    if (comp == null) continue;
                    var kind = comp->GetComponentType();
                    if (kind == ComponentType.GaugeBar) continue;   // the FATE gauge: we draw our own
                    Collect(&comp->UldManager, ChainScale(n) * outerScale, lines, kind == ComponentType.Button ? n : button);
                }
            }
        }

        private static List<Line>? Read(AtkUnitBase* a)
        {
            if (a == null || !a->IsVisible || a->RootNode == null) return null;
            var lines = new List<Line>();
            Collect(&a->UldManager, 1f, lines);
            if (lines.Count == 0) return null;
            // quest titles use a larger font than objectives: mark those as titles too
            var smallest = lines.Min(l => l.Px);
            for (var i = 0; i < lines.Count; i++)
                if (lines[i].Px > smallest + 0.5f) { var l = lines[i]; l.Title = true; lines[i] = l; }
            return lines.OrderBy(l => l.Pos.Y).ThenBy(l => l.Pos.X).ToList();
        }

        // ------------------------------------------------------------------ drawing

        private static readonly Vector4 Gold = new(1.00f, 0.82f, 0.25f, 1f);
        private static readonly Vector4 Cyan = new(0.55f, 0.88f, 1.00f, 1f);
        private static readonly Vector4 Body = new(0.90f, 0.95f, 1.00f, 1f);
        private static readonly Vector4 Grey = new(0.62f, 0.66f, 0.76f, 1f);
        private static readonly Vector4 Navy = new(0.02f, 0.05f, 0.16f, 1f);

        public void Draw()
        {
            var cfg = Cfg;
            var todo = Addon("_ToDoList");
            var scen = Addon("ScenarioTree");

            _unsync = null; _rp.Clear();

            // hide / restore the game's own art (it stays clickable while transparent)
            if (cfg.TrackerEnabled) { SetHidden(todo, true); _hidTodo = todo != null; } else Restore("_ToDoList", ref _hidTodo);
            if (cfg.MsqBannerEnabled) { SetHidden(scen, true); _hidScenario = scen != null; } else Restore("ScenarioTree", ref _hidScenario);

            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;
            var scenLines = cfg.MsqBannerEnabled ? Read(scen) : null;
            var todoLines = cfg.TrackerEnabled ? Read(todo) : null;
            if (todoLines == null && RpQuest.On && cfg.TrackerEnabled && todo != null && todo->IsVisible) todoLines = new List<Line>();
            if (todoLines == null && scenLines == null) return;

            if (_font == null) _font = KingdomHeartsPlugin.Pi.UiBuilder.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, BasePx));
            if (!_font.Available) return;

            Dalamud.Interface.Utility.ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().Pos);
            ImGui.SetNextWindowSize(ImGui.GetMainViewport().Size);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav;
            using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            if (ImGui.Begin("##NovaQuestTracker", flags))
            {
                var dl = ImGui.GetWindowDrawList();
                var start = dl.VtxBuffer.Size; var istart = dl.IdxBuffer.Size;
                if (scenLines != null) DrawBanner(dl, scenLines, cfg);
                if (todoLines != null) { if (RpQuest.On) Roleplay(todo, todoLines, cfg); DrawTodo(dl, todoLines, cfg); }
                Utilities.OverlayYield.Apply(dl, start, istart);   // fade what's under an open right-click menu or tooltip
            }
            ImGui.End();
            UnsyncClick();
            RoleplayClick();
        }

        /// <summary>Small invisible windows over the roleplay quest, so it can be clicked like the game's own: it opens the map on it.</summary>
        private void RoleplayClick()
        {
            for (var i = 0; i < _rp.Count; i++)
            {
                var (min, max, what) = _rp[i];
                if (max.X - min.X < 2 || max.Y - min.Y < 2) continue;
                ImGui.SetNextWindowPos(min);
                ImGui.SetNextWindowSize(max - min);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
                if (ImGui.Begin($"##BlitzRoleplayQuest{i}", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
                                                            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove))
                {
                    ImGui.SetCursorPos(Vector2.Zero);
                    var clicked = ImGui.InvisibleButton("##rp", max - min);
                    if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (clicked) RpQuest.Open(what);
                }
                ImGui.End();
                ImGui.PopStyleVar(2);
            }
        }

        private float Measure(string s, float px)
        {
            using (_font!.Push()) return ImGui.CalcTextSize(s).X * px / BasePx;
        }

        /// <summary>Word-wraps to the node width with our font, keeping the game's alignment.</summary>
        private List<(string text, float w)> Wrap(string text, float px, float width)
        {
            var result = new List<(string, float)>();
            foreach (var para in text.Split('\n'))
            {
                var cur = ""; var curW = 0f;
                foreach (var word in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var test = cur.Length == 0 ? word : cur + " " + word;
                    var tw = Measure(test, px);
                    if (cur.Length > 0 && tw > width) { result.Add((cur, curW)); cur = word; curW = Measure(word, px); }
                    else { cur = test; curW = tw; }
                }
                if (cur.Length > 0) result.Add((cur, curW));
            }
            return result;
        }

        private float DrawText(ImDrawListPtr dl, Line l, Vector4 col, float scale, float alpha, out float left, out float right)
        {
            var px = l.Px * scale;
            var width = MathF.Max(l.Size.X, 40f);
            var rows = Wrap(l.Text, px, width + 8f);
            var lh = px * 1.18f;
            var y = l.Pos.Y + MathF.Max(0f, (l.Size.Y - rows.Count * lh) / 2f);   // keep it centred in the game's box
            left = float.MaxValue; right = float.MinValue;
            var c = ImGui.GetColorU32(col with { W = col.W * alpha });
            var sh = ImGui.GetColorU32(new Vector4(0, 0, 0, 0.85f * alpha));
            var font = _font!;
            foreach (var (t, w) in rows)
            {
                var x = l.Align switch { 2 => l.Pos.X + l.Size.X - w, 1 => l.Pos.X + (l.Size.X - w) / 2f, _ => l.Pos.X };
                using (font.Push())
                {
                    var f = ImGui.GetFont();
                    dl.AddText(f, px, new Vector2(x + 1, y + 1), sh, t);
                    dl.AddText(f, px, new Vector2(x, y), c, t);
                }
                left = MathF.Min(left, x); right = MathF.Max(right, x + w);
                y += lh;
            }
            return y;
        }

        /// <summary>The Main Scenario image: the path in settings, else Textures\Tracker\msq.png next to the plugin. Null if neither exists (always null for regular quests).</summary>
        private static string? IconPath(bool msq)
        {
            if (!msq) return null;   // regular quests always use the drawn water sphere
            var p = Cfg.TrackerMsqIconPath;
            if (!string.IsNullOrWhiteSpace(p) && System.IO.File.Exists(p)) return p;
            var def = System.IO.Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Tracker", "msq.png");
            return System.IO.File.Exists(def) ? def : null;
        }

        private static readonly string?[] _iconPath = new string?[2];
        private static long _iconCheckedAt = -10000;

        /// <summary>Draws a quest icon: the user's image if one is set up, otherwise our drawn icon (sphere, or the gold star sphere for the MSQ).</summary>
        private static void Icon(ImDrawListPtr dl, Vector2 c, float r, float a, bool msq, bool ours = false)
        {
            // Commsphere's own mark on Commsphere's quest
            if (ours && RpQuest.Picture is { Length: > 0 } pic && System.IO.File.Exists(pic) && ImageDrawing.GetSharedTexture(pic).GetWrapOrDefault() is { } mark)
            {
                var h = r * 1.35f;
                dl.AddCircleFilled(c, h, ImGui.GetColorU32(new Vector4(0.45f, 0.9f, 1f, 0.22f * a)), 20);
                dl.AddImage(mark.Handle, c - new Vector2(h), c + new Vector2(h), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, a)));
                return;
            }
            // re-check the files every 2 s so a newly dropped-in image shows up without reloading
            var now = Environment.TickCount64;
            if (now - _iconCheckedAt > 2000) { _iconPath[0] = IconPath(false); _iconPath[1] = IconPath(true); _iconCheckedAt = now; }

            var path = _iconPath[msq ? 1 : 0];
            if (path != null)
            {
                var wrap = ImageDrawing.GetSharedTexture(path).GetWrapOrDefault();
                if (wrap != null)
                {
                    var size = r * 2f * Math.Clamp(Cfg.TrackerIconScale, 0.5f, 2.5f) * (msq ? 1.15f : 1f);
                    var aspect = wrap.Height > 0 ? (float)wrap.Width / wrap.Height : 1f;
                    var half = aspect >= 1f ? new Vector2(size / 2f, size / 2f / aspect) : new Vector2(size / 2f * aspect, size / 2f);
                    if (Cfg.TrackerIconGlow)
                    {
                        var glow = msq ? new Vector4(1f, 0.82f, 0.3f, 0.28f * a) : new Vector4(0.55f, 0.88f, 1f, 0.22f * a);
                        dl.AddCircleFilled(c, MathF.Max(half.X, half.Y) + 2f, ImGui.GetColorU32(glow), 20);
                    }
                    dl.AddImage(wrap.Handle, c - half, c + half, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, a)));
                    return;
                }
            }
            if (msq) StarSphere(dl, c, r * 1.15f, a); else Sphere(dl, c, r, a);
        }

        /// <summary>Main Scenario fallback: a gold sphere carrying the four-point Solution Nine star, cyan rim.</summary>
        private static void StarSphere(ImDrawListPtr dl, Vector2 c, float r, float a)
        {
            dl.AddCircleFilled(c, r + 2f, ImGui.GetColorU32(new Vector4(1f, 0.8f, 0.3f, 0.28f * a)), 20);                // warm glow
            dl.AddCircleFilled(c, r, ImGui.GetColorU32(new Vector4(0.86f, 0.58f, 0.10f, a)), 20);                          // gold body
            dl.AddCircleFilled(c + new Vector2(-r * 0.15f, -r * 0.15f), r * 0.78f, ImGui.GetColorU32(new Vector4(1f, 0.80f, 0.28f, a)), 20);
            dl.AddCircle(c, r, ImGui.GetColorU32(new Vector4(0.55f, 0.88f, 1f, 0.95f * a)), 20, 1.4f);                     // cyan rim
            var s = r * 0.72f; var w = r * 0.2f;                                                                                // four-point star
            var star = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, a));
            dl.AddQuadFilled(c + new Vector2(0, -s), c + new Vector2(w, 0), c + new Vector2(0, s), c + new Vector2(-w, 0), star);
            dl.AddQuadFilled(c + new Vector2(-s, 0), c + new Vector2(0, -w), c + new Vector2(s, 0), c + new Vector2(0, w), star);
            dl.AddCircleFilled(c, w * 0.9f, ImGui.GetColorU32(new Vector4(0.85f, 0.97f, 1f, a)), 12);
        }

        private static void Sphere(ImDrawListPtr dl, Vector2 c, float r, float a)
        {
            dl.AddCircleFilled(c, r + 1.5f, ImGui.GetColorU32(new Vector4(0.6f, 0.9f, 1f, 0.25f * a)), 16);   // glow
            dl.AddCircleFilled(c, r, ImGui.GetColorU32(new Vector4(0.10f, 0.45f, 0.95f, a)), 16);
            dl.AddCircleFilled(c + new Vector2(-r * 0.3f, -r * 0.3f), r * 0.45f, ImGui.GetColorU32(new Vector4(0.85f, 0.97f, 1f, 0.9f * a)), 12);
            dl.AddCircle(c, r, ImGui.GetColorU32(Gold with { W = 0.9f * a }), 16, 1.2f);
        }

        /// <summary>
        /// The roleplay quest goes first, where the game has the story's. The story's own is left out while it's on, and the rest
        /// move down to make room.
        /// </summary>
        private void Roleplay(AtkUnitBase* a, List<Line> lines, Settings cfg)
        {
            var story = _msqTitle == null ? -1 : lines.FindIndex(l => l.Title && l.Text == _msqTitle);
            Line title, body; float top;
            var k = lines.FindIndex(l => l.Title && !IsTime(l.Text) && !l.Button);
            if (k >= 0)
            {
                title = lines[k];
                body = lines.Skip(k + 1).FirstOrDefault(l => !l.Title && !l.Button && l.Px > 1);
                top = lines[k].Pos.Y;
            }
            else
            {
                // no quests of the game's at all: where its list would be
                var w = (a->RootNode != null ? a->RootNode->Width : 300) * a->Scale;
                title = default; body = default; top = a->Y + 8 + Scr.Off.Y;
                title = title with { Pos = new Vector2(a->X, top) + new Vector2(Scr.Off.X, 0), Size = new Vector2(w - 30, 22), Px = 16f, Align = 2, Title = true };
            }
            if (body.Px <= 1) body = title with { Px = title.Px * .86f, Title = false, Pos = title.Pos + new Vector2(0, title.Size.Y + 4) };
            // the story's comes out, and what was under it closes up
            var gone = 0f;
            if (story >= 0)
            {
                var end = story + 1;
                while (end < lines.Count && !lines[end].Title) end++;
                gone = end < lines.Count ? lines[end].Pos.Y - lines[story].Pos.Y : 0;
                var from = lines[story].Pos.Y;
                lines.RemoveRange(story, end - story);
                for (var i = 0; i < lines.Count; i++) if (lines[i].Pos.Y > from) lines[i] = lines[i] with { Pos = lines[i].Pos - new Vector2(0, gone) };
            }
            var rows = Wrap(RpQuest.Line, body.Px * cfg.TrackerTextScale, MathF.Max(body.Size.X, 40f) + 8f).Count();
            var name = title with { Text = RpQuest.Name, Title = true, Dim = false, Button = false, Pos = new Vector2(title.Pos.X, top) };
            var under = body with { Text = RpQuest.Line, Title = false, Dim = false, Button = false, Pos = new Vector2(body.Pos.X, top + title.Size.Y + 4), Size = new Vector2(body.Size.X, rows * body.Px * cfg.TrackerTextScale * 1.18f + 2) };
            var tall = under.Pos.Y + under.Size.Y + 14 - top;
            for (var i = 0; i < lines.Count; i++) if (lines[i].Pos.Y >= top - 1) lines[i] = lines[i] with { Pos = lines[i].Pos + new Vector2(0, tall) };
            lines.Insert(0, under);
            lines.Insert(0, name);
        }

        private void DrawTodo(ImDrawListPtr dl, List<Line> lines, Settings cfg)
        {
            var scale = cfg.TrackerTextScale;
            var mouse = ImGui.GetMousePos();

            // the FATE you're in is laid out on its own (name, level and time, progress), so take its lines out first
            var fate = CurrentFate();
            if (fate != null)
            {
                var at = lines.FindIndex(l => l.Title && !IsTime(l.Text) && string.Equals(l.Text.Trim(), fate.Value.Name, StringComparison.OrdinalIgnoreCase));
                if (at >= 0)
                {
                    var end = at + 1;
                    while (end < lines.Count && (!lines[end].Title || lines[end].Button || IsTime(lines[end].Text))) end++;
                    DrawFate(dl, lines.GetRange(at, end - at), fate.Value.Progress, cfg, mouse);
                    lines.RemoveRange(at, end - at);
                }
            }

            // group into blocks: a gold title and the lines under it
            var blocks = new List<List<Line>>();
            foreach (var l in lines)
            {
                if (l.Title || blocks.Count == 0) blocks.Add(new List<Line>());
                blocks[^1].Add(l);
            }

            foreach (var block in blocks)
            {
                var min = new Vector2(block.Min(l => l.Pos.X), block.Min(l => l.Pos.Y));
                var max = new Vector2(block.Max(l => l.Pos.X + l.Size.X), block.Max(l => l.Pos.Y + l.Size.Y));
                var right = block.Count(l => l.Align == 2) >= block.Count / 2f;   // the game's list is right-aligned by default
                var hover = mouse.X >= min.X && mouse.X <= max.X + 28 && mouse.Y >= min.Y - 4 && mouse.Y <= max.Y + 4;

                // measure where the text actually is (the game's text boxes are much wider than the words)
                float textL = float.MaxValue, textR = float.MinValue;
                foreach (var l in block)
                {
                    var px = l.Px * scale;
                    foreach (var (_, tw) in Wrap(l.Text, px, MathF.Max(l.Size.X, 40f) + 8f))
                    {
                        var lx = l.Align switch { 2 => l.Pos.X + l.Size.X - tw, 1 => l.Pos.X + (l.Size.X - tw) / 2f, _ => l.Pos.X };
                        textL = MathF.Min(textL, lx); textR = MathF.Max(textR, lx + tw);
                    }
                }
                if (textL > textR) { textL = min.X; textR = max.X; }

                // broadcast strip: solid behind the words, short fade past the start of the text
                var op = Math.Clamp(cfg.TrackerPanelOpacity, 0f, 1f) * (hover ? 1.35f : 1f);
                var fadeW = 26f;
                var solid = ImGui.GetColorU32(Navy with { W = Math.Min(0.95f, op) });
                var clear = ImGui.GetColorU32(Navy with { W = 0f });
                var y0 = min.Y - 4; var y1 = max.Y + 4;
                Vector2 pMin, pMax;
                if (right)
                {
                    pMin = new Vector2(textL - 10 - fadeW, y0); pMax = new Vector2(textR + 28, y1);
                    dl.AddRectFilledMultiColor(pMin, new Vector2(textL - 10, y1), clear, solid, solid, clear);
                    dl.AddRectFilled(new Vector2(textL - 10, y0), pMax, solid);
                }
                else
                {
                    pMin = new Vector2(textL - 28, y0); pMax = new Vector2(textR + 10 + fadeW, y1);
                    dl.AddRectFilled(pMin, new Vector2(textR + 10, y1), solid);
                    dl.AddRectFilledMultiColor(new Vector2(textR + 10, y0), pMax, solid, clear, clear, solid);
                }
                // thin edge rule on the text side
                var edgeX = right ? pMax.X : pMin.X;
                dl.AddLine(new Vector2(edgeX, pMin.Y + 2), new Vector2(edgeX, pMax.Y - 2), ImGui.GetColorU32(Cyan with { W = hover ? 0.9f : 0.45f }), 2f);

                foreach (var l in block)
                {
                    if (l.Button) { DrawButton(dl, l, scale, mouse); continue; }
                    var col = l.Title ? Gold : l.Dim ? Grey : Body;
                    var bottom = DrawText(dl, l, col, scale, 1f, out var tl, out var tr);
                    if (tl > tr) continue;
                    if (RpQuest.On && ReferenceEquals(block[0].Text, lines[0].Text)) _rp.Add((new Vector2(tl - 20, l.Pos.Y), new Vector2(tr + 20, bottom + 2), l.Title ? "title" : "objective"));
                    if (l.Title)
                    {
                        // gold underline and a little sphere where the game's quest icon sits
                        var uy = bottom - l.Px * scale * 0.08f;
                        dl.AddLine(new Vector2(right ? tl - 14 : tl, uy), new Vector2(right ? tr : tr + 14, uy), ImGui.GetColorU32(Gold with { W = 0.55f }), 1f);
                        var ours = RpQuest.On && ReferenceEquals(l.Text, lines[0].Text);
                        var msq = ours || _msqTitle != null && l.Text == _msqTitle;
                        var r = l.Px * scale * (msq ? 0.5f : 0.33f);   // the Main Scenario comet ball is half again as big as a regular quest's sphere
                        var cy = l.Pos.Y + l.Size.Y / 2f;
                        Icon(dl, new Vector2(right ? tr + r + 6 : tl - r - 6, cy), r, 1f, msq, ours);
                    }
                    else
                    {
                        // small cyan diamond where the game's arrow sits
                        var d = l.Px * scale * 0.2f;
                        var cy = l.Pos.Y + MathF.Min(l.Size.Y, l.Px * scale * 1.18f) / 2f;
                        var cx = right ? tr + d + 7 : tl - d - 7;
                        var dc = ImGui.GetColorU32((l.Dim ? Grey : Cyan) with { W = 0.9f });
                        dl.AddQuadFilled(new Vector2(cx, cy - d), new Vector2(cx + d, cy), new Vector2(cx, cy + d), new Vector2(cx - d, cy), dc);
                    }
                }
            }
        }

        /// <summary>A countdown on its own ("14:01"), with or without the game's clock symbol in front.</summary>
        private static bool IsTime(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^\W*\d{1,3}:\d{2}\W*$");

        /// <summary>
        /// The FATE you're in, on one strip: its name, then level on the left and time left on the right, then the
        /// progress bar under them. The Level Sync button stays where the game has it, as the game takes the click.
        /// </summary>
        private void DrawFate(ImDrawListPtr dl, List<Line> block, int progress, Settings cfg, Vector2 mouse)
        {
            var scale = cfg.TrackerTextScale;
            var title = block[0];
            var time = ""; var infoPx = 0f;
            var info = new List<string>(); var buttons = new List<Line>();
            foreach (var l in block.Skip(1))
            {
                if (l.Button) buttons.Add(l);
                else if (IsTime(l.Text)) time = System.Text.RegularExpressions.Regex.Match(l.Text, @"\d{1,3}:\d{2}").Value;
                else if (!l.Text.EndsWith('%')) { info.Add(l.Text.Replace('\n', ' ')); infoPx = infoPx == 0 ? l.Px : MathF.Min(infoPx, l.Px); }   // (the bar has the percent)
            }
            // Level Sync turns into Unsync once you're synced, in the very same spot
            if (buttons.Count > 0)
            {
                var g = buttons[0];
                var box = g.BtnMax.X > g.BtnMin.X;
                var gw = Measure(g.Text, g.Px * scale);
                var gx = g.Align switch { 2 => g.Pos.X + g.Size.X - gw / 2f, 1 => g.Pos.X + g.Size.X / 2f, _ => g.Pos.X + gw / 2f };
                var (g0, g1) = box ? (g.BtnMin.Y, g.BtnMax.Y) : (g.Pos.Y, g.Pos.Y + g.Size.Y);
                _syncAt = (new Vector2(gx, (g0 + g1) / 2f) - title.Pos, g1 - g0, g.Px);
            }
            else if (Synced())
            {
                // (synced before we ever saw the button: where the game puts it, worked out from the name)
                (Vector2 Off, float H, float Px) s = _syncAt ?? (new Vector2(title.Size.X - title.Px * 4.4f, title.Size.Y / 2f + title.Px * 3.7f), title.Px * 1.4f, title.Px * 0.85f);
                var mid = title.Pos + s.Off;
                var half = new Vector2(Measure("Unsync", s.Px * scale) + s.Px * scale * 2.2f, MathF.Max(s.Px * scale * 1.6f, s.H)) / 2f;
                _unsync = (mid - half, mid + half);
                buttons.Add(new Line { Text = "Unsync", Px = s.Px, Align = 1, Button = true, Pos = mid - half, Size = half * 2f, BtnMin = mid - half, BtnMax = mid + half });
            }
            if (infoPx == 0) infoPx = title.Px * 0.9f;
            infoPx *= scale;

            // where the name really is
            var tpx = title.Px * scale;
            var rows = Wrap(title.Text, tpx, MathF.Max(title.Size.X, 40f) + 8f);
            var tw = rows.Count > 0 ? rows.Max(x => x.w) : 0f;
            var right = title.Align == 2;
            var tl = title.Align switch { 2 => title.Pos.X + title.Size.X - tw, 1 => title.Pos.X + (title.Size.X - tw) / 2f, _ => title.Pos.X };
            var tr = tl + tw;
            var th = rows.Count * tpx * 1.18f;
            var titleBottom = title.Pos.Y + MathF.Max(0f, (title.Size.Y - th) / 2f) + th;

            // level and time share a row when they fit
            var first = info.Count > 0 ? info[0] : "";
            var timeW = time != "" ? Measure(time, infoPx) : 0f;
            var wide = MathF.Max(150f * scale, Measure(first, infoPx) + timeW + 18f * scale);
            foreach (var s in info.Skip(1)) wide = MathF.Max(wide, Measure(s, infoPx));
            float x0, x1;
            if (right) { x1 = tr; x0 = MathF.Min(tl, tr - wide); } else { x0 = tl; x1 = MathF.Max(tr, tl + wide); }

            var lh = infoPx * 1.18f;
            var infoRows = Math.Max(info.Count, time != "" ? 1 : 0);
            var barH = MathF.Max(8f, 9f * scale);
            var need = infoRows * lh + 5f + barH;
            var top = titleBottom + 5f;
            var bottom = top + need;
            float BtnTop(Line l) { var a = l.BtnMax.X > l.BtnMin.X ? l.BtnMin.Y : l.Pos.Y; var b = l.BtnMax.X > l.BtnMin.X ? l.BtnMax.Y : l.Pos.Y + l.Size.Y; var h = MathF.Max(l.Px * scale * 1.6f, b - a); return (a + b) / 2f - h / 2f; }
            float BtnBottom(Line l) { var a = l.BtnMax.X > l.BtnMin.X ? l.BtnMin.Y : l.Pos.Y; var b = l.BtnMax.X > l.BtnMin.X ? l.BtnMax.Y : l.Pos.Y + l.Size.Y; return a + b - BtnTop(l); }
            if (buttons.Count > 0)
            {
                // the room between the name and the button: sit in the middle of it, never under the button
                var room = buttons.Min(BtnTop) - 5f - bottom;
                top += room < 0 ? MathF.Max(room, -4f) : MathF.Min(room / 2f, 5f);
                bottom = MathF.Max(top + need, buttons.Max(BtnBottom));
            }

            // one strip behind all of it
            var y0 = title.Pos.Y - 4f; var y1 = bottom + 6f;
            var hover = mouse.X >= x0 - 28 && mouse.X <= x1 + 28 && mouse.Y >= y0 && mouse.Y <= y1;
            var op = Math.Clamp(cfg.TrackerPanelOpacity, 0f, 1f) * (hover ? 1.35f : 1f);
            var solid = ImGui.GetColorU32(Navy with { W = Math.Min(0.95f, op) });
            var clear = ImGui.GetColorU32(Navy with { W = 0f });
            const float fade = 26f;
            if (right)
            {
                dl.AddRectFilledMultiColor(new Vector2(x0 - 10 - fade, y0), new Vector2(x0 - 10, y1), clear, solid, solid, clear);
                dl.AddRectFilled(new Vector2(x0 - 10, y0), new Vector2(x1 + 28, y1), solid);
            }
            else
            {
                dl.AddRectFilled(new Vector2(x0 - 28, y0), new Vector2(x1 + 10, y1), solid);
                dl.AddRectFilledMultiColor(new Vector2(x1 + 10, y0), new Vector2(x1 + 10 + fade, y1), solid, clear, clear, solid);
            }
            var edge = right ? x1 + 28 : x0 - 28;
            dl.AddLine(new Vector2(edge, y0 + 2), new Vector2(edge, y1 - 2), ImGui.GetColorU32(Cyan with { W = hover ? 0.9f : 0.45f }), 2f);

            // the name, with the same ball and underline as a quest
            DrawText(dl, title, Gold, scale, 1f, out _, out _);
            var uy = titleBottom - tpx * 0.08f;
            dl.AddLine(new Vector2(right ? tl - 14 : tl, uy), new Vector2(right ? tr : tr + 14, uy), ImGui.GetColorU32(Gold with { W = 0.55f }), 1f);
            var r = tpx * 0.33f;
            Icon(dl, new Vector2(right ? tr + r + 6 : tl - r - 6, title.Pos.Y + title.Size.Y / 2f), r, 1f, false);

            // level on the left, time left on the right, anything else the FATE says under them
            using (_font!.Push())
            {
                var f = ImGui.GetFont();
                var sh = ImGui.GetColorU32(new Vector4(0, 0, 0, 0.85f));
                void Put(string s, float x, float y, Vector4 col)
                {
                    dl.AddText(f, infoPx, new Vector2(x + 1, y + 1), sh, s);
                    dl.AddText(f, infoPx, new Vector2(x, y), ImGui.GetColorU32(col), s);
                }
                for (var i = 0; i < info.Count; i++) Put(info[i], x0, top + i * lh, Body);
                if (time != "") Put(time, x1 - timeW, top, Body);
            }

            var by = top + infoRows * lh + 5f;
            FateBar(dl, new Vector2(x0, by), new Vector2(x1, by + barH), progress, scale);
            foreach (var l in buttons) DrawButton(dl, l, scale, mouse);
        }

        /// <summary>The FATE progress gauge: a thin Blitzball meter, cyan to gold, with the percent at its end.</summary>
        private void FateBar(ImDrawListPtr dl, Vector2 g0, Vector2 g1, int progress, float scale)
        {
            var h = MathF.Max(8f, 9f * scale);
            var y = (g0.Y + g1.Y) / 2f - h / 2f;
            var label = $"{progress}%";
            var px = 15f * scale;
            var lw = Measure(label, px);
            var a = new Vector2(g0.X, y);
            var b = new Vector2(MathF.Max(g0.X + 60f, g1.X - lw - 10f), y + h);
            dl.AddRectFilled(a - new Vector2(2), b + new Vector2(2), ImGui.GetColorU32(new Vector4(0.6f, 0.7f, 0.85f, 0.9f)), h);
            dl.AddRectFilled(a, b, ImGui.GetColorU32(Navy with { W = 0.95f }), h);
            var fill = a.X + (b.X - a.X) * progress / 100f;
            if (progress > 0)
                dl.AddRectFilledMultiColor(a + new Vector2(1, 1), new Vector2(MathF.Max(a.X + 2, fill - 1), b.Y - 1),
                    ImGui.GetColorU32(Cyan), ImGui.GetColorU32(progress >= 100 ? Gold : Cyan with { W = 0.85f }),
                    ImGui.GetColorU32(new Vector4(0.1f, 0.45f, 0.9f, 1f)), ImGui.GetColorU32(new Vector4(0.1f, 0.45f, 0.9f, 1f)));
            dl.AddLine(new Vector2(a.X + h / 2, a.Y + 2), new Vector2(b.X - h / 2, a.Y + 2), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.3f)), 1f);
            using (_font!.Push())
            {
                var f = ImGui.GetFont();
                var tp = new Vector2(b.X + 8f, y + h / 2f - px * 0.6f);
                dl.AddText(f, px, tp + new Vector2(1, 1), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.85f)), label);
                dl.AddText(f, px, tp, ImGui.GetColorU32(progress >= 100 ? Gold : Body), label);
            }
        }

        /// <summary>A button from the game's list (Level Sync): a raised blue plate under its words, brighter on hover. The game's own button underneath still takes the click.</summary>
        private void DrawButton(ImDrawListPtr dl, Line l, float scale, Vector2 mouse)
        {
            var px = l.Px * scale;
            var tw = Measure(l.Text, px);
            var bMin = l.BtnMax.X > l.BtnMin.X ? l.BtnMin : l.Pos;
            var bMax = l.BtnMax.X > l.BtnMin.X ? l.BtnMax : l.Pos + l.Size;
            // hug the words: centred on where the game puts them, with padding
            var cx = l.Align switch { 2 => l.Pos.X + l.Size.X - tw / 2f, 1 => l.Pos.X + l.Size.X / 2f, _ => l.Pos.X + tw / 2f };
            var cy = (bMin.Y + bMax.Y) / 2f;
            var w = tw + px * 2.2f;
            var h = MathF.Max(px * 1.6f, bMax.Y - bMin.Y);
            var a = new Vector2(cx - w / 2f, cy - h / 2f);
            var b = new Vector2(cx + w / 2f, cy + h / 2f);
            var hov = mouse.X >= MathF.Min(a.X, bMin.X) && mouse.X <= MathF.Max(b.X, bMax.X) && mouse.Y >= MathF.Min(a.Y, bMin.Y) && mouse.Y <= MathF.Max(b.Y, bMax.Y);
            var down = hov && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            var top = hov ? new Vector4(0.30f, 0.60f, 1f, 0.98f) : new Vector4(0.18f, 0.42f, 0.90f, 0.95f);
            var bot = hov ? new Vector4(0.10f, 0.30f, 0.75f, 0.98f) : new Vector4(0.06f, 0.20f, 0.58f, 0.95f);
            if (down) (top, bot) = (bot, top);
            var r = h / 2f;
            dl.AddRectFilled(a + new Vector2(0, 2), b + new Vector2(0, 2), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.45f)), r);
            dl.AddRectFilled(a, b, ImGui.GetColorU32(bot), r);
            dl.AddRectFilled(a + new Vector2(2, 2), new Vector2(b.X - 2, cy), ImGui.GetColorU32(top), r, ImDrawFlags.RoundCornersTop);
            dl.AddRect(a, b, ImGui.GetColorU32((hov ? Gold : Cyan) with { W = 0.95f }), r, ImDrawFlags.None, 1.6f);
            using (_font!.Push())
            {
                var f = ImGui.GetFont();
                var tp = new Vector2(cx - tw / 2f, cy - px * 0.6f + (down ? 1 : 0));
                dl.AddText(f, px, tp + new Vector2(1, 1), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.85f)), l.Text);
                dl.AddText(f, px, tp, ImGui.GetColorU32(hov ? Gold : new Vector4(1, 1, 1, 1)), l.Text);
            }
        }

        private void DrawBanner(ImDrawListPtr dl, List<Line> lines, Settings cfg)
        {
            var scale = cfg.TrackerTextScale;
            var big = lines.OrderByDescending(l => l.Px).First();
            _msqTitle = big.Text;
            var header = lines.FirstOrDefault(l => l.Px < big.Px - 0.5f);

            // lay the banner out from its content (the game's text boxes are far wider than the words)
            var tPx = big.Px * scale; var hPx = (header.Text != null ? header.Px : big.Px * .8f) * scale;
            var ours = RpQuest.On;
            var title = ours ? RpQuest.Name : big.Text; var head = ours ? RpQuest.Called : header.Text ?? "";
            var tW = Measure(title, tPx); var hW = head.Length > 0 ? Measure(head, hPx) : 0f;
            var iconR = MathF.Min(13f, tPx * .72f);
            var padX = 10f; var padY = 6f;
            var textW = MathF.Max(tW, hW);
            var w = padX + iconR * 2 + 10 + textW + padX + 4;
            var hgt = padY + (head.Length > 0 ? hPx * 1.15f : 0) + tPx * 1.2f + padY;

            // keep it anchored to the right edge of the game's banner (the tracker column is right-aligned)
            var anchorR = lines.Max(l => l.Pos.X + l.Size.X);
            var top = lines.Min(l => l.Pos.Y) - 2;
            var min = new Vector2(anchorR - w, top);
            var max = new Vector2(anchorR, top + hgt);
            var op = Math.Clamp(cfg.TrackerPanelOpacity + 0.25f, 0f, 0.95f);
            if (ours) _rp.Add((min, max, "banner"));
            const float r = 4f;

            // panel: royal-to-navy gradient, silver frame, gold top rule, cyan bottom rule
            dl.AddRectFilled(min + new Vector2(2, 3), max + new Vector2(2, 3), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), r);
            dl.AddRectFilledMultiColor(min, max,
                ImGui.GetColorU32(new Vector4(0.10f, 0.16f, 0.52f, op)), ImGui.GetColorU32(new Vector4(0.03f, 0.06f, 0.24f, op)),
                ImGui.GetColorU32(new Vector4(0.01f, 0.03f, 0.14f, op)), ImGui.GetColorU32(new Vector4(0.05f, 0.09f, 0.34f, op)));
            dl.AddRect(min, max, ImGui.GetColorU32(new Vector4(0.75f, 0.78f, 0.90f, 0.55f)), r, ImDrawFlags.None, 1f);
            dl.AddLine(new Vector2(min.X + 3, min.Y + 1), new Vector2(max.X - 3, min.Y + 1), ImGui.GetColorU32(Gold with { W = 0.95f }), 2f);
            dl.AddLine(new Vector2(min.X + 3, max.Y - 1), new Vector2(max.X - 3, max.Y - 1), ImGui.GetColorU32(Cyan with { W = 0.5f }), 1f);

            // icon centred vertically on the left, text block beside it (header over title, both left-aligned)
            var ic = new Vector2(min.X + padX + iconR, (min.Y + max.Y) / 2f);
            Icon(dl, ic, iconR, 1f, true, ours);
            var tx = ic.X + iconR + 10;
            var ty = min.Y + padY;
            var sh = ImGui.GetColorU32(new Vector4(0, 0, 0, .85f));
            using (_font!.Push())
            {
                var f = ImGui.GetFont();
                if (head.Length > 0)
                {
                    dl.AddText(f, hPx, new Vector2(tx + 1, ty + 1), sh, head);
                    dl.AddText(f, hPx, new Vector2(tx, ty), ImGui.GetColorU32(Cyan), head);
                    ty += hPx * 1.15f;
                }
                dl.AddText(f, tPx, new Vector2(tx + 1, ty + 1), sh, title);
                dl.AddText(f, tPx, new Vector2(tx, ty), ImGui.GetColorU32(Gold), title);
            }
        }
    }
}
