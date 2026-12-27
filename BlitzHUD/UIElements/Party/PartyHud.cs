using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Party
{
    /// <summary>
    /// Restyles the party list as Blitzball team stat strips. The game's list stays where it is (made transparent),
    /// so clicking a row still targets that member; each row is matched to the real party data by name and
    /// redrawn on top: job icon in a sphere badge, white outlined name, orange numbers with teal labels on a
    /// team-blue strip with a royal underline, angled HP bar, thin MP bar, cast bar and status icons.
    /// </summary>
    public sealed unsafe class PartyHud : IDisposable
    {
        private bool _hid;
        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);
        private static readonly Vector4 Unit = new(0.35f, 0.86f, 0.78f, 1f);
        private static readonly Vector4 Royal = new(0.16f, 0.24f, 0.95f, 1f);
        private static readonly Vector4 Steel = new(0.62f, 0.74f, 0.88f, 1f);
        private static readonly Vector4 Gold = new(1.00f, 0.82f, 0.25f, 1f);
        private static readonly Vector4 Cyan = new(0.55f, 0.88f, 1.00f, 1f);
        private static readonly Vector4 Violet = new(0.70f, 0.55f, 1.00f, 1f);

        private sealed class Member
        {
            public string Name = "", World = "";
            public int Level;
            public uint Hp, MaxHp, Mp, MaxMp, JobId, EntityId;
            public StatusList? Statuses;
            public IBattleChara? Chara;
            public bool Away;          // in another area (the game sends no HP/job/level for them)
            public bool Afk;           // online status "Away from Keyboard" (only known while they're in your area)
            public bool Cutscene;      // watching a cutscene
            public string Zone = "";
            public bool Off;           // logged out
            public bool Cross;         // on another world, in a party made across worlds
            public bool Sheet;         // the numbers are off their Commsphere profile
        }

        /// <summary>
        /// Logged out: the game keeps them on its list with nothing filled in, and its own list of the party says who's online.
        /// Anybody standing in front of you is, whatever that says.
        /// </summary>
        private static bool LoggedOut(ulong content, uint entity, uint place, uint maxHp, bool here)
        {
            if (here || content == 0) return false;
            try
            {
                var list = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyPartyMember.Instance();
                var of = list == null ? null : list->GetEntryByContentId(content);
                if (of != null)
                {
                    var s = of->State;
                    if (s.HasFlag(FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus.Online)) return false;
                    if (s == 0 || (s & (FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus.Disconnected | FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus.OfflineExd)) != 0) return true;
                }
            }
            catch { /* the other signs, then */ }
            return entity is 0 or 0xE0000000 && place == 0 && maxHp == 0;
        }

        private static int CrossCount()
        {
            try { return FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.IsCrossRealmParty() ? FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.GetPartyMemberCount() : 0; }
            catch { return 0; }
        }

        /// <summary>A party from several worlds is kept somewhere else until you're all in the same place: who's in it, and what's known of them.</summary>
        private static void CrossWorld(List<Member> list)
        {
            try
            {
                var n = CrossCount();
                if (n == 0) return;
                var worlds = KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.World>();
                var mine = KingdomHeartsPlugin.Ot.LocalPlayer?.CurrentWorld.RowId ?? 0;
                for (uint i = 0; i < n; i++)
                {
                    var m = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.GetGroupMember(i);
                    if (m == null || m->NameString is not { Length: > 0 } name || !worlds.TryGetRow((uint)(ushort)m->HomeWorld, out var home)) continue;
                    var world = home.Name.ToString();
                    if (list.Exists(x => x.Name == name && (x.World == "" || x.World == world))) continue;
                    if (Near(name, world) is { } near) { list.Add(near); continue; }
                    var now = (uint)(ushort)m->CurrentWorld;
                    list.Add(new Member
                    {
                        Name = name, World = world, Level = Math.Clamp((int)m->Level, 0, 999), JobId = m->ClassJobId, EntityId = m->EntityId, Away = true, Cross = true,
                        Off = LoggedOut(m->ContentId, m->EntityId, now, 0, false),
                        Zone = now != 0 && now != mine && worlds.TryGetRow(now, out var there) ? "on " + there.Name.ToString() : "",
                    });
                }
            }
            catch (Exception e) { KingdomHeartsPlugin.Pl.Debug("cross-world party: " + e.Message); }
        }

        /// <summary>In character, their HP, MP and level are what their Commsphere profile says.</summary>
        private static void Dress(Member m)
        {
            if (m.Away || Utilities.RpStats.Of(m.Name, m.World) is not { } s) return;
            if (s.HasHp) (m.Hp, m.MaxHp, m.Sheet) = ((uint)s.Hp, (uint)s.MaxHp, true);
            if (s.HasMp) (m.Mp, m.MaxMp) = ((uint)s.Mp, (uint)s.MaxMp);
            if (s.Level >= 0) m.Level = s.Level;
        }

        // last known job and level per member, so away members still show their job
        private static readonly Dictionary<string, (uint job, int level)> Known = new();

        public void Dispose() => Restore();

        private static AtkUnitBase* Addon() => (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_PartyList", 1).Address;

        private static void SetHidden(AtkUnitBase* a, bool hidden)
        {
            if (a == null || a->RootNode == null) return;
            var alpha = (byte)(hidden ? 0 : 255);
            a->RootNode->Color.A = alpha;
            a->RootNode->Alpha_2 = alpha;
        }

        private void Restore()
        {
            if (!_hid) return;
            SetHidden(Addon(), false);
            _hid = false;
        }

        private static bool ChainVisible(AtkResNode* n)
        {
            for (var p = n; p != null; p = p->ParentNode) if (!p->IsVisible()) return false;
            return true;
        }

        private static float ChainScale(AtkResNode* n)
        {
            var s = 1f;
            for (var p = n; p != null; p = p->ParentNode) s *= p->ScaleX;
            return s;
        }

        private static string NodeText(AtkTextNode* t) => Dalamud.Memory.MemoryHelper.ReadSeString(&t->NodeText).TextValue;

        /// <summary>Everyone in the party (or just you when solo), from the game's party data.</summary>
        private static List<Member> Members()
        {
            var list = new List<Member>();
            foreach (var m in KingdomHeartsPlugin.Party)
            {
                if (m == null) continue;
                var mem = new Member
                {
                    Name = m.Name.TextValue, World = m.World.ValueNullable?.Name.ToString() ?? "", Level = m.Level, Hp = m.CurrentHP, MaxHp = m.MaxHP, Mp = m.CurrentMP, MaxMp = m.MaxMP,
                    JobId = m.ClassJob.RowId, EntityId = m.EntityId, Statuses = m.Statuses, Chara = m.GameObject as IBattleChara,
                };
                if (mem.MaxHp == 0)
                {
                    mem.Away = true;
                    mem.Off = LoggedOut((ulong)m.ContentId, m.EntityId, m.Territory.RowId, m.MaxHP, m.GameObject != null);
                    try { mem.Zone = m.Territory.Value.PlaceName.Value.Name.ToString(); } catch { mem.Zone = ""; }
                    if (Known.TryGetValue(mem.Name, out var k)) { if (mem.JobId == 0) mem.JobId = k.job; if (mem.Level == 0) mem.Level = k.level; }
                }
                else if (mem.JobId > 0) Known[mem.Name] = (mem.JobId, mem.Level);
                mem.Afk = IsAfk(m.GameObject);
                mem.Cutscene = InCutscene(m.GameObject, m.Territory.RowId);
                list.Add(mem);
            }
            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me != null && list.All(x => x.EntityId != me.EntityId))
                list.Add(new Member
                {
                    Name = me.Name.TextValue, World = me.HomeWorld.ValueNullable?.Name.ToString() ?? "", Level = me.Level, Hp = me.CurrentHp, MaxHp = me.MaxHp, Mp = me.CurrentMp, MaxMp = me.MaxMp,
                    JobId = me.ClassJob.RowId, EntityId = me.EntityId, Statuses = me.StatusList, Chara = me, Afk = IsAfk(me),
                });
            CrossWorld(list);
            foreach (var m in list) Dress(m);
            return list;
        }

        /// <summary>Watching a cutscene: their online status says so, or (in a duty) the game has hidden them from the zone they're in.</summary>
        private static bool InCutscene(Dalamud.Game.ClientState.Objects.Types.IGameObject? o, uint territory)
        {
            try
            {
                if (o is ICharacter c) return c.OnlineStatus.Value.Name.ToString().Contains("Cutscene", StringComparison.OrdinalIgnoreCase);
                return o == null && territory != 0 && territory == KingdomHeartsPlugin.Cs.TerritoryType
                       && KingdomHeartsPlugin.Cond[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty];
            }
            catch { return false; }
        }

        private static bool IsAfk(Dalamud.Game.ClientState.Objects.Types.IGameObject? o)
        {
            try { return o is ICharacter c && c.OnlineStatus.RowId == 17; }   // 17 = Away from Keyboard
            catch { return false; }
        }

        /// <summary>Visible member rows of the game's list: screen rect + the member in that row.
        /// Rows are matched by name first. A row whose name can't be matched (a name the game cut short,
        /// an unusual name, a cross-world player) still counts if it shows a level: it gets the next party
        /// member nobody's row has claimed yet, so no one goes missing and rows stay evenly spaced.</summary>
        private static List<(Vector2 min, Vector2 max, Member m, int slot)> Rows(AtkUnitBase* a, List<Member> members, out float scale)
        {
            scale = 0f;
            // the game's own count of who's in the list: a row past it is left over from someone who's gone, whatever it still says.
            // Each row also has the area that takes your clicks, which sits lower than the row itself
            var list = (FFXIVClientStructs.FFXIV.Client.UI.AddonPartyList*)a;
            var clicks = new Dictionary<nint, nint>();
            for (var i = 0; i < Math.Clamp(Math.Max(list->MemberCount, CrossCount()), 0, 8); i++) clicks[(nint)list->PartyMembers[i].PartyMemberComponent] = (nint)list->PartyMembers[i].Collision;
            for (var i = 0; i < Math.Clamp(list->TrustCount, 0, 8); i++) clicks[(nint)list->TrustMembers[i].PartyMemberComponent] = (nint)list->TrustMembers[i].Collision;
            var rows = new List<(Vector2 min, Vector2 max, Member? m, int slot, string text)>();
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null || (ushort)n->Type < 1000 || !ChainVisible(n)) continue;
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp == null) continue;
                nint click = 0;
                if (clicks.Count > 0 && !clicks.TryGetValue((nint)comp, out click)) continue;

                Member? who = null; int slot = 0; var rowText = "";
                var cm = &comp->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++)
                {
                    var c = cm->NodeList[j];
                    if (c == null || c->Type != NodeType.Text) continue;
                    var text = NodeText((AtkTextNode*)c);
                    if (text.Length < 2) continue;
                    if (LevelText.IsMatch(text) && rowText == "") { rowText = text; slot = SlotFrom(text); }
                    if (who != null) continue;
                    who = members.Where(x => x.Name.Length > 0 && text.Contains(x.Name)).OrderByDescending(x => x.Name.Length).FirstOrDefault()
                          ?? members.FirstOrDefault(x => Abbrev(x.Name).Any(text.Contains))
                          ?? members.FirstOrDefault(x => Cut(text) is { Length: >= 4 } cut && x.Name.StartsWith(cut, StringComparison.OrdinalIgnoreCase));
                    if (who != null && slot == 0) slot = SlotFrom(text);
                }
                if (who == null && rowText == "") continue;   // not a member row (buttons, headers...)
                var sc = ChainScale(n);
                if (scale <= 0f) scale = sc;
                var min = Utilities.Scr.At(n);
                var size = new Vector2(n->Width * sc, n->Height * sc);
                // drawn in the middle of where it's clicked, so pointing at someone is pointing at them
                var area = (AtkResNode*)click;
                if (area != null && area->Height > 20 && area->Y > -40 && area->Y < 60)
                {
                    min.Y += (area->Y + (area->Height - 38f) / 2f) * sc;
                    size.Y = area->Height * sc;
                }
                rows.Add((min, min + size, who, slot, rowText));
            }
            rows = rows.OrderBy(r => r.min.Y).ToList();

            // a member can only be in one row: later duplicates lose their match
            var used = new HashSet<Member>();
            for (var i = 0; i < rows.Count; i++)
                if (rows[i].m != null && !used.Add(rows[i].m!)) rows[i] = rows[i] with { m = null };

            // rows nobody matched: next unclaimed party member in party order, else the name read off the row
            var spare = new Queue<Member>(members.Where(x => !used.Contains(x)));
            var result = new List<(Vector2 min, Vector2 max, Member m, int slot)>();
            foreach (var r in rows)
            {
                var who = r.m;
                if (who == null && spare.Count > 0) who = spare.Dequeue();
                if (who == null && RowName.Match(r.text) is { Success: true } mm) who = FromWorld(mm.Groups[1].Value.Trim());
                if (who != null) result.Add((r.min, r.max, who, r.slot));
            }
            return result;
        }

        private static readonly System.Text.RegularExpressions.Regex LevelText =
            new(@"Lv\s*\d+", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>A name the game shortened with "..." (long names in a narrow list): the part before the dots.</summary>
        private static string Cut(string text)
        {
            var i = text.IndexOf("...", StringComparison.Ordinal);
            if (i < 0) i = text.IndexOf('\u2026');
            if (i < 0) return "";
            var head = text[..i];
            var lv = LevelText.Match(head);
            if (lv.Success) head = head[(lv.Index + lv.Length)..];
            return new string(head.Where(ch => ch < '\uE000' || ch > '\uF8FF').ToArray()).Trim();
        }

        // "Lv92 Alex Ward" / "Lv 92 A. Ward" (with any slot glyphs around it)
        private static readonly System.Text.RegularExpressions.Regex RowName =
            new(@"Lv\s*\d+\s*([A-Z][A-Za-z'\-]*\.?\s[A-Z][A-Za-z'\-]*\.?)", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>A party member the party data doesn't list: filled from the player nearby, else shown as away.</summary>
        private static Member FromWorld(string name)
        {
            if (Near(name, null) is { } near) { Dress(near); return near; }
            var away = new Member { Name = name, Away = true, Zone = "" };
            if (Known.TryGetValue(name, out var k)) { away.JobId = k.job; away.Level = k.level; }
            return away;
        }

        /// <summary>Somebody standing nearby, by name (as the game may shorten it) and world, if that's known.</summary>
        private static Member? Near(string name, string? world)
        {
            foreach (var o in KingdomHeartsPlugin.Ot)
            {
                if (o is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) continue;
                var n = pc.Name.TextValue;
                if (n != name && (world != null || !Abbrev(n).Contains(name))) continue;
                var home = pc.HomeWorld.ValueNullable?.Name.ToString() ?? "";
                if (world != null && home != world) continue;
                if (pc.ClassJob.RowId > 0) Known[n] = (pc.ClassJob.RowId, pc.Level);
                return new Member
                {
                    Name = n, World = home, Level = pc.Level, Hp = pc.CurrentHp, MaxHp = pc.MaxHp, Mp = pc.CurrentMp, MaxMp = pc.MaxMp,
                    JobId = pc.ClassJob.RowId, EntityId = pc.EntityId, Statuses = pc.StatusList, Chara = pc, Afk = IsAfk(pc),
                };
            }
            return null;
        }

        /// <summary>The game's abbreviated name styles: "A. Ward", "Alex W.", "A. W.".</summary>
        private static IEnumerable<string> Abbrev(string name)
        {
            var parts = name.Split(' ');
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0) yield break;
            yield return $"{parts[0][0]}. {parts[1]}";
            yield return $"{parts[0]} {parts[1][0]}.";
            yield return $"{parts[0][0]}. {parts[1][0]}.";
        }

        /// <summary>The party slot number glyph the game puts before the level (private-use digits), if present.</summary>
        private static int SlotFrom(string text)
        {
            foreach (var ch in text)
            {
                if (ch >= '\uE090' && ch <= '\uE097') return ch - '\uE090' + 1;   // boxed 1-8 party numbers
                if (ch >= '\u2460' && ch <= '\u2467') return ch - '\u2460' + 1;   // circled 1-8 fallback
            }
            return 0;
        }

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text, float o = 1.1f)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(0.02f, 0.03f, 0.08f, 0.95f));
            dl.AddText(f, size, p + new Vector2(-o, 0), dark, text); dl.AddText(f, size, p + new Vector2(o, 0), dark, text);
            dl.AddText(f, size, p + new Vector2(0, -o), dark, text); dl.AddText(f, size, p + new Vector2(0, o + .4f), dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        private static float TextW(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

        private static float Pair(ImDrawListPtr dl, float x, float y, float size, string num, string unit, float alpha = 1f)
        {
            Outlined(dl, new Vector2(x, y), size, Num with { W = alpha }, num, 1f);
            x += TextW(num, size) + 2;
            var us = size * .64f;
            Outlined(dl, new Vector2(x, y + size - us - size * .08f), us, Unit with { W = alpha }, unit, .8f);
            return x + TextW(unit, us);
        }

        public void Draw()
        {
            var cfg = Cfg;
            var a = Addon();
            if (!cfg.PartyEnabled) { Restore(); return; }
            if (a == null || !a->IsVisible || a->RootNode == null) return;
            SetHidden(a, true); _hid = true;
            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;

            var members = Members();
            var rows = Rows(a, members, out var scale);
            if (rows.Count == 0) { SetHidden(a, false); _hid = false; return; }   // couldn't read the list: show the game's own

            var dl = ImGui.GetBackgroundDrawList();
            var target = KingdomHeartsPlugin.Tm.Target?.EntityId ?? 0;
            var mouse = ImGui.GetMousePos();

            // "TEAM" header above the first row
            var first = rows[0];
            var fs = FontFor(MathF.Min(first.max.Y - first.min.Y, 46f), cfg);
            var header = AllianceLetters.Mine is char mine ? $"TEAM - ALLIANCE {mine}" : "TEAM";
            var screen = ImGui.GetMainViewport();
            float left = screen.Pos.X, right = screen.Pos.X + screen.Size.X;
            Utilities.OverlayYield.UnderPortraits(dl, new Vector2(left, first.min.Y - fs * 2f), new Vector2(right, first.min.Y + 4), () =>
            {
                Outlined(dl, new Vector2(first.min.X + 4, first.min.Y - fs * 1.2f), fs, Gold, header);
                dl.AddLine(new Vector2(first.min.X + 4, first.min.Y - fs * .12f), new Vector2(first.min.X + 4 + TextW(header, fs) + 30, first.min.Y - fs * .12f), U(Royal), 2f);
            });

            // The game puts rows 40 px apart (at 100 % size). Going by that, and not by the gaps between the rows showing right now,
            // keeps everything the same size alone, in a small party, and while a duty is still loading people in.
            var typical = 40f * (scale > 0f ? scale : 1f);
            var closest = typical;
            for (var i = 0; i + 1 < rows.Count; i++)
                if (rows[i + 1].min.Y - rows[i].min.Y is var gap && gap > typical * .5f) closest = MathF.Min(closest, gap);   // rows moved closer together by something else
            typical = closest;
            // profile numbers are measured against each other, not against real ones in the thousands
            float Top(bool sheet, Func<Member, uint> of) => MathF.Max(1f, rows.Where(r => r.m.Sheet == sheet).Select(r => (float)of(r.m)).DefaultIfEmpty(1f).Max());
            float topHp = Top(false, x => x.MaxHp), topMp = Top(false, x => x.MaxMp), topRpHp = Top(true, x => x.MaxHp), topRpMp = Top(true, x => x.MaxMp);
            var fitted = new List<(Vector2 min, Vector2 max, Member m, int slot)>();
            for (var i = 0; i < rows.Count; i++)
            {
                var (min, max, m, slot) = rows[i];
                max.Y = MathF.Min(max.Y, min.Y + typical - 2f);
                max.Y = MathF.Min(max.Y, min.Y + 46f * MathF.Max(.5f, (max.X - min.X) / 320f));   // never taller than a normal row
                fitted.Add((min, max, m, slot));
            }
            // members the game's list has no row for right now (it drops people watching a cutscene, and can miss ones on other
            // worlds): add them underneath
            var placed = new HashSet<string>(fitted.Select(r => r.m.Name));
            var missing = members.Where(x => (x.Cutscene || x.Cross || x.Off) && x.Name.Length > 0 && !placed.Contains(x.Name)).ToList();
            if (missing.Count > 0 && fitted.Count > 0)
            {
                var last = fitted[^1];
                var rh = last.max.Y - last.min.Y;
                var yy = last.min.Y;
                foreach (var mm in missing) { yy += typical; fitted.Add((new Vector2(last.min.X, yy), new Vector2(last.max.X, yy + rh), mm, 0)); }
            }

            // shared name column (like the match HUD: names right-aligned, strips start in one column)
            var h0 = fitted[0].max.Y - fitted[0].min.Y;
            var nameCol = fitted.Max(r => TextW(Shown(r.m.Name, cfg), NameSize(h0, cfg))) + 10f * (h0 / 44f);
            foreach (var (min, max, m, slot) in fitted)
            {
                var over = (max.Y - min.Y) * .6f;     // a cast bar above it, the times under its effects
                Utilities.OverlayYield.UnderPortraits(dl, new Vector2(left, min.Y - over), new Vector2(right, max.Y + over), () =>
                    DrawRow(dl, min, max, m, slot, m.EntityId == target, mouse.X >= min.X && mouse.X <= max.X && mouse.Y >= min.Y && mouse.Y <= max.Y, cfg, m.MaxHp / (m.Sheet ? topRpHp : topHp), m.MaxMp / (m.Sheet ? topRpMp : topMp), nameCol));
            }
        }

        /// <summary>First name only (Blitzball rosters use one name), unless turned off in settings.</summary>
        private static string Shown(string full, Settings cfg)
        {
            if (Utilities.Disguise.Of(full) is var other && other != full) return other;
            if (!cfg.PartyFirstNameOnly) return full;
            var i = full.IndexOf(' ');
            return i > 0 ? full[..i] : full;
        }

        private static float FontFor(float h, Settings cfg) => MathF.Min(18f * (h / 44f) * Math.Clamp(cfg.PartySize, .6f, 1.6f), h * .46f);
        private static float NameSize(float h, Settings cfg) => FontFor(h, cfg) * 1.0f;

        private static void DrawRow(ImDrawListPtr dl, Vector2 min, Vector2 max, Member m, int slot, bool targeted, bool hover, Settings cfg, float hpShare, float mpShare, float nameCol)
        {
            var h = max.Y - min.Y; var w = max.X - min.X;
            if (h < 10 || w < 40) return;
            var dead = m.MaxHp > 0 && m.Hp == 0;
            var fade = dead ? .55f : 1f;
            var s = h / 44f;                         // the game's rows are ~44 px tall at 100 %
            var fs = FontFor(h, cfg);

            // ---- layout:  Name | (job badge) HP  MP  LV   — the job badge is set into the strip's left end
            var numS = fs * .92f;
            var hpTxt = $"{m.Hp:N0}";
            var mpTxt = m.Mp.ToString();
            var lvTxt = m.Level.ToString();
            var showMp = !dead && m.MaxMp > 0 && cfg.PartyShowMp;
            float PairW(string n, float size, string u) => TextW(n, size) + 2 + TextW(u, size * .64f);
            var sh = numS + 6 * s;
            var gap = 10 * s;
            var barH = MathF.Max(3f, fs * .30f);
            var block = sh + 3 * s + barH + (showMp ? 2 * s + 2.5f * s : 0);
            var top = min.Y + MathF.Max(1f, (h - block) / 2f);

            // name, right-aligned into the shared column
            var colX = min.X + 4 * s + nameCol;
            var name = Shown(m.Name, cfg);
            while (name.Length > 3 && TextW(name, fs) > nameCol - 6 * s) name = name[..^2] + "…";
            Outlined(dl, new Vector2(colX - 6 * s - TextW(name, fs), top + (sh - fs) / 2f - .5f * s), fs, new Vector4(.97f, .97f, 1f, fade), name);

            // badge geometry
            var br = sh * .78f * Math.Clamp(cfg.PartyIconScale, .6f, 1.4f);
            var bc = new Vector2(colX + br * .85f, top + sh / 2f);

            if (m.Away) { DrawAway(dl, m, slot, top, sh, bc, br, fs, numS, s, targeted, hover); return; }

            // stat strip behind the badge, only as long as its numbers
            var content = PairW(hpTxt, numS, "HP") + gap + (dead ? TextW("KO", numS) : showMp ? PairW(mpTxt, numS * .8f, "MP") : 0) + gap + PairW(lvTxt, numS * .8f, "LV")
                          + (m.Afk ? gap + TextW("AWAY", numS * .72f) : 0) + (m.Cutscene ? gap + TextW("CUTSCENE", numS * .72f) : 0);
            var sMin = new Vector2(bc.X, top);
            var sMax = new Vector2(bc.X + br + 6 * s + content + 10 * s, top + sh);
            var team = new Vector4(0.10f, 0.20f, 0.52f, (hover ? .92f : .80f) * fade);
            dl.AddRectFilled(sMin, sMax, U(team));
            if (targeted) dl.AddRect(sMin, sMax, U(Gold, .9f), 0, ImDrawFlags.None, 1.6f * s);
            dl.AddLine(new Vector2(sMin.X, sMax.Y - 1), new Vector2(sMax.X, sMax.Y - 1), U(Royal, fade), 2f * s);

            // job badge: navy sphere with steel ring (gold when targeted), job icon inside
            dl.AddCircleFilled(bc, br + 3 * s, U(targeted ? Gold : Steel, (targeted ? .35f : .2f) * fade), 28);
            dl.AddCircleFilled(bc, br, U(m.JobId > 0 ? AllianceHud.RoleTint(m.JobId) : new Vector4(.03f, .07f, .22f, 1f), fade), 28);   // tank blue / healer green / DPS red
            if (m.JobId > 0)
            {
                var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(62000 + m.JobId)).GetWrapOrEmpty();
                var ir = br * .80f;
                dl.AddImage(wrap.Handle, bc - new Vector2(ir), bc + new Vector2(ir), Vector2.Zero, Vector2.One, U(new Vector4(1, 1, 1, fade)));
            }
            dl.AddCircle(bc, br, U(targeted ? Gold : Steel, fade), 28, targeted ? 2.4f * s : 1.6f * s);
            if (slot > 0)
            {
                var sp = bc + new Vector2(-br * .95f, -br * .95f);
                dl.AddCircleFilled(sp + new Vector2(4 * s, 5 * s), 5.5f * s, U(new Vector4(.02f, .04f, .12f, .95f)), 12);
                Outlined(dl, sp + new Vector2(1.5f * s, -.5f * s), fs * .62f, Unit, slot.ToString(), .8f);
            }

            // numbers: HP, then MP (or KO), then LV
            var ny = sMin.Y + 3f * s;
            var after = Pair(dl, bc.X + br + 6 * s, ny, numS, hpTxt, "HP", fade);
            if (dead) { Outlined(dl, new Vector2(after + gap, ny), numS, new Vector4(1f, .35f, .3f, 1f), "KO"); after += gap + TextW("KO", numS); }
            else if (showMp) after = Pair(dl, after + gap, ny + numS * .14f, numS * .8f, mpTxt, "MP", fade);
            after = Pair(dl, after + gap, ny + numS * .14f, numS * .8f, lvTxt, "LV", fade);
            if (m.Afk) { Outlined(dl, new Vector2(after + gap, ny + numS * .2f), numS * .72f, Gold, "AWAY", .8f); after += gap + TextW("AWAY", numS * .72f); }
            if (m.Cutscene) Outlined(dl, new Vector2(after + gap, ny + numS * .2f), numS * .72f, Violet, "CUTSCENE", .8f);

            // HP bar under the strip, same width (angled, player-HUD blue; red-orange below 25 %)
            var hpF = m.MaxHp > 0 ? Math.Clamp(m.Hp / (float)m.MaxHp, 0f, 1f) : 0f;
            var by0 = sMax.Y + 3 * s; var by1 = by0 + barH;
            var slant = barH * .9f;
            // bar length follows this member's max HP relative to the party's highest (never under 35 %)
            var hx0 = bc.X + br * .4f;
            var fullLen = Math.Clamp(cfg.PartyStripWidth, 120f, 320f) * s;   // longest bar (the party member with the most max HP)
            var hx1 = hx0 + fullLen * Math.Clamp(cfg.PartyBarsByMaxHp ? hpShare : 1f, .35f, 1f);
            void Quad(float a0, float a1, uint c) => dl.AddQuadFilled(new Vector2(a0 + slant, by0), new Vector2(a1 + slant, by0), new Vector2(a1, by1), new Vector2(a0, by1), c);
            Quad(hx0, hx1 - slant, U(new Vector4(.02f, .05f, .14f, .9f * fade)));
            if (hpF > 0)
            {
                var fx = hx0 + (hx1 - slant - hx0) * hpF;
                Quad(hx0, fx, U(hpF < .25f ? new Vector4(1f, .40f, .22f, 1f) : new Vector4(.30f, .66f, 1f, 1f), fade));
                dl.AddLine(new Vector2(hx0 + slant, by0 + .8f), new Vector2(fx + slant * .9f, by0 + .8f), U(new Vector4(1, 1, 1, .45f * fade)), 1f);
            }
            dl.AddLine(new Vector2(hx0 + slant, by0 - .5f), new Vector2(hx1, by0 - .5f), U(Steel, .5f * fade), 1f);

            // thin violet MP bar under the HP bar
            if (m.MaxMp > 0 && cfg.PartyShowMp)
            {
                var mpF = Math.Clamp(m.Mp / (float)m.MaxMp, 0f, 1f);
                var mpY = by1 + 2 * s;
                var mx1 = hx0 + (fullLen - slant) * Math.Clamp(cfg.PartyBarsByMaxHp ? mpShare : 1f, .35f, 1f);
                dl.AddRectFilled(new Vector2(hx0, mpY), new Vector2(mx1, mpY + 2.5f * s), U(new Vector4(.02f, .05f, .14f, .9f * fade)));
                dl.AddRectFilled(new Vector2(hx0, mpY), new Vector2(hx0 + (mx1 - hx0) * mpF, mpY + 2.5f * s), U(Violet, fade));
            }

            // gold cast bar along the strip's top edge while casting
            if (cfg.PartyShowCast && m.Chara is { IsCasting: true } ch && ch.TotalCastTime > 0)
            {
                var cf = Math.Clamp(ch.CurrentCastTime / ch.TotalCastTime, 0f, 1f);
                var cy = sMin.Y - 3 * s;
                dl.AddRectFilled(new Vector2(sMin.X + sh * .4f, cy), new Vector2(sMax.X, cy + 2 * s), U(new Vector4(.05f, .05f, .1f, .8f)));
                dl.AddRectFilled(new Vector2(sMin.X + sh * .4f, cy), new Vector2(sMin.X + sh * .4f + (sMax.X - sMin.X - sh * .4f) * cf, cy + 2 * s), U(Gold));
            }

            // ---- status effects to the right of the row, like the game's list
            if (cfg.PartyShowStatuses && m.Statuses != null) DrawStatuses(dl, m.Statuses, new Vector2(MathF.Max(sMax.X, hx0 + fullLen) + 12 * s, min.Y + h * .12f), h * .62f, s, fs);   // right after this member's stats
        }

        /// <summary>A member in another area: dimmed badge (last known job, dashed ring, arrow) and the zone they're in.</summary>
        private static void DrawAway(ImDrawListPtr dl, Member m, int slot, float top, float sh, Vector2 bc, float br, float fs, float numS, float s, bool targeted, bool hover)
        {
            var zone = m.Off ? "Offline" : m.Cutscene ? "Watching a cutscene" : string.IsNullOrWhiteSpace(m.Zone) ? "another area" : m.Zone;
            var tagS = numS * .72f;
            var tag = m.Off || m.Cutscene ? "" : m.Afk ? "AWAY" : "";
            var content = (tag.Length > 0 ? TextW(tag, tagS) + 8 * s : 0) + TextW(zone, numS * .9f) + (m.Level > 0 ? 10 * s + TextW(m.Level.ToString(), numS * .8f) + 2 + TextW("LV", numS * .8f * .64f) : 0);
            var sMin = new Vector2(bc.X, top);
            var sMax = new Vector2(bc.X + br + 6 * s + content + 12 * s, top + sh);

            // muted strip with a dashed underline (not on the pitch right now)
            dl.AddRectFilled(sMin, sMax, U(new Vector4(0.08f, 0.12f, 0.26f, hover ? .80f : .62f)));
            if (targeted) dl.AddRect(sMin, sMax, U(Gold, .7f), 0, ImDrawFlags.None, 1.4f * s);
            for (var x = sMin.X; x < sMax.X; x += 9 * s)
                dl.AddLine(new Vector2(x, sMax.Y - 1), new Vector2(MathF.Min(x + 5 * s, sMax.X), sMax.Y - 1), U(Royal, .8f), 2f * s);

            // badge: dimmed job icon, dashed steel ring
            dl.AddCircleFilled(bc, br, U(new Vector4(.03f, .06f, .16f, 1f)), 28);
            if (m.JobId > 0)
            {
                var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(62000 + m.JobId)).GetWrapOrEmpty();
                var ir = br * .80f;
                dl.AddImage(wrap.Handle, bc - new Vector2(ir), bc + new Vector2(ir), Vector2.Zero, Vector2.One, U(new Vector4(.75f, .8f, .95f, .45f)));
            }
            const int dashes = 14;
            for (var i = 0; i < dashes; i++)
            {
                var a0 = i * MathF.Tau / dashes; var a1 = a0 + MathF.Tau / dashes * .55f;
                dl.PathArcTo(bc, br, a0, a1, 4);
                dl.PathStroke(U(Steel, .75f), ImDrawFlags.None, 1.5f * s);
            }
            // small "away" arrow on the badge (pointing out of the circle)
            var ap = bc + new Vector2(br * .72f, -br * .72f);
            dl.AddCircleFilled(ap, 5.5f * s, U(new Vector4(.02f, .04f, .12f, .95f)), 12);
            dl.AddTriangleFilled(ap + new Vector2(-2.5f * s, 2.5f * s), ap + new Vector2(3f * s, -3f * s), ap + new Vector2(3f * s, 1.5f * s), U(Unit));
            dl.AddTriangleFilled(ap + new Vector2(-2.5f * s, 2.5f * s), ap + new Vector2(3f * s, -3f * s), ap + new Vector2(-1.5f * s, -3f * s), U(Unit));
            if (slot > 0)
            {
                var sp = bc + new Vector2(-br * .95f, -br * .95f);
                dl.AddCircleFilled(sp + new Vector2(4 * s, 5 * s), 5.5f * s, U(new Vector4(.02f, .04f, .12f, .95f)), 12);
                Outlined(dl, sp + new Vector2(1.5f * s, -.5f * s), fs * .62f, Unit, slot.ToString(), .8f);
            }

            // AWAY  Zone Name   92 LV
            var x0 = bc.X + br + 6 * s; var ny = sMin.Y + 3f * s;
            if (tag.Length > 0) { Outlined(dl, new Vector2(x0, ny + numS * .2f), tagS, Gold, tag, .8f); x0 += TextW(tag, tagS) + 8 * s; }
            Outlined(dl, new Vector2(x0, ny + numS * .05f), numS * .9f, new Vector4(.78f, .86f, 1f, 1f), zone, .9f);
            x0 += TextW(zone, numS * .9f);
            if (m.Level > 0) Pair(dl, x0 + 10 * s, ny + numS * .14f, numS * .8f, m.Level.ToString(), "LV", .7f);
        }

        private static void DrawStatuses(ImDrawListPtr dl, StatusList statuses, Vector2 p, float ih, float s, float fs)
        {
            var me = KingdomHeartsPlugin.Ot.LocalPlayer?.EntityId ?? 0;
            var iw = ih * 24f / 32f;
            var x = p.X; var shown = 0;
            var list = new List<(uint icon, float time, bool mine, bool debuff)>();
            foreach (var st in statuses)
            {
                if (st == null || st.StatusId == 0) continue;
                var data = st.GameData.Value;
                if (data.Icon == 0) continue;
                list.Add((data.Icon + (data.MaxStacks > 0 && st.Param > 1 ? (uint)st.Param - 1 : 0), st.RemainingTime, st.SourceId == me, data.StatusCategory == 2));
            }
            list.Sort((a, b) => a.mine != b.mine ? (a.mine ? -1 : 1) : a.debuff != b.debuff ? (a.debuff ? -1 : 1) : 0);
            foreach (var (icon, time, mine, _) in list)
            {
                if (shown++ >= Math.Clamp(Cfg.PartyMaxStatuses, 1, 20)) break;
                var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(icon)).GetWrapOrEmpty();
                dl.AddImage(wrap.Handle, new Vector2(x, p.Y), new Vector2(x + iw, p.Y + ih), Vector2.Zero, Vector2.One, 0xffffffff);
                if (mine) dl.AddLine(new Vector2(x + 1, p.Y + ih + 1.2f), new Vector2(x + iw - 1, p.Y + ih + 1.2f), U(Cyan), 1.6f * s);
                if (time > 0.05f)
                {
                    var t = time >= 60 ? $"{MathF.Ceiling(time / 60f)}m" : $"{MathF.Ceiling(time)}";
                    var ts = fs * .78f;
                    Outlined(dl, new Vector2(x + (iw - TextW(t, ts)) / 2f, p.Y + ih + 1.5f * s), ts, mine ? Cyan : new Vector4(.95f, .95f, 1f, 1f), t, .8f);
                }
                x += iw + 2 * s;
            }
        }
    }
}
