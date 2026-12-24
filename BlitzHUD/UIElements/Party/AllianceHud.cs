using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Party
{
    /// <summary>
    /// The two alliance lists (24-player raids) as small Blitzball team cards to match the party strips:
    /// a job badge in a navy sphere and an angled team-blue HP bar per player, under a white "ALLIANCE B/C" caption
    /// with a royal underline. The game's lists stay in place (transparent) so clicking a player still targets them.
    /// </summary>
    public sealed unsafe class AllianceHud : IDisposable
    {
        private static readonly string[] Lists = { "_AllianceList1", "_AllianceList2" };
        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);
        private static readonly Vector4 Royal = new(0.16f, 0.24f, 0.95f, 1f);
        private static readonly Vector4 Steel = new(0.62f, 0.74f, 0.88f, 1f);
        private static readonly Vector4 Gold = new(1.00f, 0.82f, 0.25f, 1f);
        private readonly bool[] _hid = new bool[2];
        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        public void Dispose() { for (var i = 0; i < 2; i++) Show(i); }

        private static AtkUnitBase* Addon(int i) => (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(Lists[i], 1).Address;

        private static void SetAlpha(AtkUnitBase* a, byte alpha)
        {
            if (a == null || a->RootNode == null) return;
            a->RootNode->Color.A = alpha; a->RootNode->Alpha_2 = alpha;
        }

        private void Show(int i) { if (!_hid[i]) return; SetAlpha(Addon(i), 255); _hid[i] = false; }

        private static float ChainScale(AtkResNode* n) { var s = 1f; for (var p = n; p != null; p = p->ParentNode) s *= p->ScaleX; return s; }

        /// <summary>The eight member cells of a list, in reading order (left to right, top to bottom).</summary>
        private static List<(Vector2 min, Vector2 max)> Cells(AtkUnitBase* a)
        {
            var found = new List<(Vector2 min, Vector2 max)>();
            var m = a->UldManager;
            for (var i = 0; i < m.NodeListCount; i++)
            {
                var n = m.NodeList[i];
                if (n == null || (int)n->Type < 1000) continue;   // member cells are components
                var s = ChainScale(n);
                var w = n->Width * s; var h = n->Height * s;
                if (w < 30 || h < 12 || w > 400 || h > 90) continue;
                var p = new Vector2(n->ScreenX, n->ScreenY);
                found.Add((p, p + new Vector2(w, h)));
            }
            if (found.Count == 0) return found;
            // keep the most common cell size (drops buttons and other parts)
            var size = found.GroupBy(c => ((int)MathF.Round(c.max.X - c.min.X), (int)MathF.Round(c.max.Y - c.min.Y)))
                            .OrderByDescending(g => g.Count()).First().Key;
            return found.Where(c => (int)MathF.Round(c.max.X - c.min.X) == size.Item1 && (int)MathF.Round(c.max.Y - c.min.Y) == size.Item2)
                        .OrderBy(c => MathF.Round(c.min.Y / 4f)).ThenBy(c => c.min.X).Take(8).ToList();
        }

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        private static readonly Dictionary<uint, byte> Roles = new();

        /// <summary>Badge background by role, kept dark so the job icon still reads: tanks blue, healers green, DPS red.</summary>
        public static Vector4 RoleTint(uint job, float alpha = 1f)
        {
            if (!Roles.TryGetValue(job, out var role))
            {
                try { role = KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRow(job).Role; } catch { role = 0; }
                Roles[job] = role;
            }
            return role switch
            {
                1 => new Vector4(.05f, .13f, .46f, alpha),   // tank
                4 => new Vector4(.04f, .27f, .13f, alpha),   // healer
                2 or 3 => new Vector4(.36f, .06f, .08f, alpha),   // melee / ranged DPS
                _ => new Vector4(.03f, .07f, .22f, alpha),
            };
        }

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(.02f, .03f, .08f, .95f * col.W));
            foreach (var o in new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, -1), new Vector2(0, 1.3f) }) dl.AddText(f, size, p + o, dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        public void Draw()
        {
            var cfg = Cfg;
            var gm = GroupManager.Instance();
            AllianceLetters.Update();
            for (var li = 0; li < 2; li++)
            {
                var a = Addon(li);
                if (!cfg.AllianceEnabled || a == null || !a->IsVisible || a->RootNode == null || gm == null || KingdomHeartsPlugin.Gui.GameUiHidden) { Show(li); continue; }
                // only when this alliance really has players (the game keeps the list "visible" but empty otherwise)
                var any = false;
                for (var k = li * 8; k < li * 8 + 8 && k < gm->MainGroup.AllianceMembers.Length; k++)
                {
                    var id = gm->MainGroup.AllianceMembers[k].EntityId;
                    if (id != 0 && id != 0xE0000000) { any = true; break; }
                }
                if (!any) { Show(li); continue; }
                var cells = Cells(a);
                if (cells.Count == 0) { Show(li); continue; }
                SetAlpha(a, 0); _hid[li] = true;

                var dl = ImGui.GetBackgroundDrawList();
                var min = cells.Aggregate(new Vector2(float.MaxValue), (acc, c) => Vector2.Min(acc, c.min));
                var max = cells.Aggregate(new Vector2(float.MinValue), (acc, c) => Vector2.Max(acc, c.max));
                var ch = cells[0].max.Y - cells[0].min.Y; var s = ch / 24f;

                // caption: the letter the game shows for this list (it isn't always B and C: if you're in B, the lists are A and C)
                var letter = AllianceLetters.Of(li);
                var title = letter is char l ? $"ALLIANCE {l}" : "ALLIANCE";
                var fs = MathF.Max(11f, 13f * s);
                var ty = min.Y - fs - 4 * s;
                var list = li;
                Utilities.OverlayYield.UnderPortraits(dl, new Vector2(min.X - 12 * s, ty - 6 * s), max + new Vector2(12 * s), () =>
                {
                    Outlined(dl, new Vector2(min.X + 2 * s, ty), fs, new Vector4(.97f, .97f, 1f, 1f), title);
                    dl.AddLine(new Vector2(min.X, min.Y - 2 * s), new Vector2(max.X, min.Y - 2 * s), U(Royal), 2f * s);

                    var target = KingdomHeartsPlugin.Tm.Target?.EntityId ?? 0;
                    for (var i = 0; i < cells.Count; i++)
                    {
                        var idx = list * 8 + i;
                        if (idx >= gm->MainGroup.AllianceMembers.Length) break;
                        var mem = gm->MainGroup.AllianceMembers[idx];
                        DrawCell(dl, cells[i].min, cells[i].max, mem.EntityId, mem.ClassJob, mem.CurrentHP, mem.MaxHP, mem.EntityId != 0 && mem.EntityId == target, s);
                    }
                });
            }
        }

        private static void DrawCell(ImDrawListPtr dl, Vector2 min, Vector2 max, uint id, byte job, uint hp, uint maxHp, bool targeted, float s)
        {
            var h = max.Y - min.Y; var w = max.X - min.X;
            var empty = id == 0 || id == 0xE0000000 || maxHp == 0;
            var dead = !empty && hp == 0;
            var fade = empty ? .35f : dead ? .55f : 1f;

            // badge
            var br = h * .46f;
            var bc = new Vector2(min.X + br + 1 * s, min.Y + h / 2f);
            // HP bar: angled, team blue (red-orange under 25 %), starts under the badge
            var barH = MathF.Max(4f, h * .38f); var slant = barH * .9f;
            var x0 = bc.X + br * .3f; var x1 = max.X - 2 * s;
            var y1 = bc.Y + barH / 2f; var y0 = y1 - barH;
            void Quad(float a0, float a1, uint c) => dl.AddQuadFilled(new Vector2(a0 + slant, y0), new Vector2(a1 + slant, y0), new Vector2(a1, y1), new Vector2(a0, y1), c);
            Quad(x0, x1 - slant, U(new Vector4(.02f, .05f, .14f, .9f * fade)));
            if (!empty && hp > 0)
            {
                var f = Math.Clamp(hp / (float)maxHp, 0f, 1f);
                var fx = x0 + (x1 - slant - x0) * f;
                var low = f < .25f;
                var top = low ? new Vector4(1f, .55f, .30f, 1f) : new Vector4(.55f, .82f, 1f, 1f);
                var bot = low ? new Vector4(.75f, .18f, .10f, 1f) : new Vector4(.12f, .30f, .85f, 1f);
                var ym = (y0 + y1) / 2f; var sm = slant / 2f;   // two bands: light top, deep bottom
                dl.AddQuadFilled(new Vector2(x0 + slant, y0), new Vector2(fx + slant, y0), new Vector2(fx + sm, ym), new Vector2(x0 + sm, ym), U(top, fade));
                dl.AddQuadFilled(new Vector2(x0 + sm, ym), new Vector2(fx + sm, ym), new Vector2(fx, y1), new Vector2(x0, y1), U(bot, fade));
            }
            dl.AddLine(new Vector2(x0, y1 + 1), new Vector2(x1 - slant, y1 + 1), U(Royal, fade), 1.5f * s);
            if (targeted) dl.AddQuad(new Vector2(x0 + slant, y0), new Vector2(x1, y0), new Vector2(x1 - slant, y1), new Vector2(x0, y1), U(Gold, .9f), 1.4f * s);

            // job badge in a navy sphere, steel ring (gold when targeted)
            dl.AddCircleFilled(bc, br, U(empty ? new Vector4(.03f, .07f, .22f, 1f) : RoleTint(job), fade), 24);
            if (!empty && job > 0)
            {
                var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(62000u + job)).GetWrapOrEmpty();
                var ir = br * .80f;
                dl.AddImage(wrap.Handle, bc - new Vector2(ir), bc + new Vector2(ir), Vector2.Zero, Vector2.One, U(new Vector4(1, 1, 1, dead ? .45f : 1f)));
            }
            dl.AddCircle(bc, br, U(targeted ? Gold : Steel, fade), 24, targeted ? 2f * s : 1.3f * s);
            if (dead)
            {
                var fs = MathF.Max(9f, h * .42f);
                Outlined(dl, new Vector2(x0 + slant + 4 * s, y0 - fs * .05f), fs, new Vector4(1f, .35f, .3f, 1f), "KO");
            }
        }
    }
}
