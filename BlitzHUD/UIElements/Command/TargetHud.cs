using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>
    /// Command menu (native art behind Hotbars 1-4), target HP gauge, lock-on reticles and target sounds.
    /// Behaviour ported from KH Command UI (Ria); all imagery redrawn in the Blitz HUD style.
    /// </summary>
    public sealed class TargetHud : IDisposable
    {
        private static CommandUiSettings Cfg => KingdomHeartsPlugin.Ui.Configuration.Command;
        private static void Save() => KingdomHeartsPlugin.Ui.Configuration.Save();

        private readonly NativeCommandMenu _menu;
        private readonly NativeTargetRedirect _redirect;
        private readonly PenumbraArt _art;
        public string ArtStatus => _art.Status;
        public void ReapplyArt() => _art.Reapply();
        private readonly TargetAudio? _audio;
        private readonly string _audioError = "";

        private bool? _ringApplied;
        private string _ringStatus = "Will apply at login.";
        private volatile bool _showBarsRequested;
        private Vector2 _screen;

        private bool _soundInit, _soundSuppressed;
        private ulong _soundTarget, _soundHover;
        private uint _soundTerritory;
        public string SoundStatus { get; private set; } = "Waiting for target changes.";

        private ulong _lastLock, _lastSoft, _lastTarget;
        private float _lockAge, _softAge, _lockSize, _softSize, _trail = 1;

        private static readonly Vector4 Gold = new(1.00f, 0.82f, 0.25f, 1f);
        private static readonly Vector4 Cyan = new(0.55f, 0.88f, 1.00f, 1f);
        private static readonly Vector4 Amber = new(1.00f, 0.62f, 0.22f, 1f);

        public TargetHud()
        {
            var dir = KingdomHeartsPlugin.TemplateLocation;
            _redirect = new NativeTargetRedirect(KingdomHeartsPlugin.Pi, dir);
            _art = new PenumbraArt(dir);
            _menu = new NativeCommandMenu(KingdomHeartsPlugin.Gui, KingdomHeartsPlugin.Lc, KingdomHeartsPlugin.Tp, Cfg, dir);
            try { _audio = new TargetAudio(Path.Combine(dir, "Sounds")); }
            catch (Exception ex) { _audioError = ex.Message; }
            if (Cfg.ShowCommand) _showBarsRequested = true;
            KingdomHeartsPlugin.Fw.Update += UpdateNativeGrids;
            KingdomHeartsPlugin.Fw.Update += UpdateTargetState;
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Fw.Update -= UpdateNativeGrids;
            KingdomHeartsPlugin.Fw.Update -= UpdateTargetState;
            var fw = KingdomHeartsPlugin.Fw;
            if (fw.IsInFrameworkUpdateThread) _menu.Dispose();
            else if (!fw.IsFrameworkUnloading) fw.RunOnFrameworkThread(_menu.Dispose).GetAwaiter().GetResult();
            _redirect.Dispose();
            _art.Dispose();
            _audio?.Dispose();
        }

        // ------------------------------------------------------------------ targets

        private static bool IsLive(IGameObject? a) =>
            a != null && a.IsValid() && a.IsTargetable && !a.IsDead && (a is not ICharacter c || c.MaxHp == 0 || c.CurrentHp > 0);

        private static IGameObject? Hard() { var t = KingdomHeartsPlugin.Tm.Target; return IsLive(t) ? t : null; }

        private static IGameObject? Soft(IGameObject? hard)
        {
            if (!Cfg.ShowSoftTarget) return null;
            var hover = KingdomHeartsPlugin.Tm.MouseOverTarget;
            if (IsLive(hover) && hover is IBattleNpc && hover.GameObjectId != hard?.GameObjectId) return hover;
            var soft = KingdomHeartsPlugin.Tm.SoftTarget;
            return IsLive(soft) && soft is IBattleNpc && soft.GameObjectId != hard?.GameObjectId ? soft : null;
        }

        // ------------------------------------------------------------------ framework thread

        private static unsafe bool SendNativeCommand(string text)
        {
            var ui = UIModule.Instance();
            if (ui == null) return false;
            var command = Utf8String.FromString(text);
            if (command == null) return false;
            try { ui->ProcessChatBoxEntry(command, 0, false); }
            finally { command->Dtor(true); }
            return true;
        }

        private void UpdateNativeGrids(IFramework _)
        {
            var cs = KingdomHeartsPlugin.Cs;
            // The old KH-style tray (art inserted into the hotbar windows) is retired: it covered the ability icons.
            // Running Update(false) removes any art left from earlier builds and puts the bars back where they were.
            var active = false;
            if (active && !KingdomHeartsPlugin.Gui.GameUiHidden && _showBarsRequested)
            {
                var shown = true;
                for (var n = 1; n <= 4; n++) shown &= SendNativeCommand($"/hotbar display {n} on");
                _showBarsRequested = !shown;
            }
            if (!KingdomHeartsPlugin.Gui.GameUiHidden || !active) _menu.Update(active, _screen);
        }

        private void UpdateTargetState(IFramework _)
        {
            _redirect.Update(Cfg.HideNativeArrow);
            _art.Update(KingdomHeartsPlugin.Ui.Configuration);
            var cs = KingdomHeartsPlugin.Cs;
            if (!cs.IsLoggedIn) { _ringApplied = null; ResetSound(); return; }
            // PvP: the target gauge and sounds work as usual; only the /targetring command is left alone there
            if (!cs.IsPvP && !KingdomHeartsPlugin.Gui.GameUiHidden && _ringApplied != Cfg.HideNativeRing)
            {
                _ringApplied = Cfg.HideNativeRing;
                try
                {
                    _ringStatus = SendNativeCommand(Cfg.HideNativeRing ? "/targetring off" : "/targetring on")
                        ? (Cfg.HideNativeRing ? "Native ring hidden." : "Native ring shown.")
                        : "Game UI not ready. Use Reapply or /targetring off.";
                }
                catch (Exception e) { _ringStatus = "Native ring command failed: " + e.Message; }
            }
            UpdateTargetSound(KingdomHeartsPlugin.Tm.Target);
        }

        private void ResetSound()
        {
            _soundInit = false; _soundTarget = _soundHover = 0;
            if (!_soundSuppressed) { _audio?.Cancel(); _soundSuppressed = true; }
        }

        private void UpdateTargetSound(IGameObject? raw)
        {
            if (_audio == null || !Cfg.PlayTargetSounds || Cfg.TargetSoundVolume <= 0) { ResetSound(); return; }
            _soundSuppressed = false;
            var cs = KingdomHeartsPlugin.Cs;
            if (_soundTerritory != cs.TerritoryType) { ResetSound(); _soundTerritory = cs.TerritoryType; _soundSuppressed = false; }
            var hard = IsLive(raw) ? raw : null;
            ulong id = hard?.GameObjectId ?? 0;
            ulong hover = Cfg.PlaySoftTargetSounds ? Soft(hard)?.GameObjectId ?? 0 : 0;
            if (!_soundInit) { _soundInit = true; _soundTarget = id; _soundHover = hover; return; }
            ulong previous = _soundTarget, previousHover = _soundHover;
            if (id == 0 && previous != 0 && raw != null && raw.GameObjectId == previous && raw.IsValid() && !raw.IsDead && (raw is not ICharacter pending || pending.MaxHp == 0 || pending.CurrentHp > 0))
                return; // wait for the real clear so the release sound isn't lost
            _soundTarget = id; _soundHover = hover;
            if (id != previous)
            {
                if (id != 0) { SoundStatus = "Acquired"; _audio.Play(true, Cfg.TargetSoundVolume); }
                else if (previous != 0)
                {
                    var old = raw != null && raw.GameObjectId == previous ? raw : KingdomHeartsPlugin.Ot.SearchById(previous);
                    var died = old != null && old.IsValid() && (old.IsDead || old is ICharacter c && c.MaxHp > 0 && c.CurrentHp == 0);
                    if (died) { SoundStatus = "Target defeated (silent)"; _audio.Cancel(); }
                    else if (raw == null) { SoundStatus = "Released"; _audio.Play(false, Cfg.TargetSoundVolume); }
                    else { SoundStatus = "Target unavailable (silent)"; _audio.Cancel(); }
                }
                return;
            }
            if (hover != 0 && hover != previousHover) { SoundStatus = "Soft acquisition"; _audio.Play(true, Cfg.TargetSoundVolume); }
        }

        // ------------------------------------------------------------------ drawing

        public void Draw()
        {
            _screen = ImGui.GetIO().DisplaySize;
            var cs = KingdomHeartsPlugin.Cs;
            if (!cs.IsLoggedIn || KingdomHeartsPlugin.Gui.GameUiHidden || InCutscene())
            { _lastLock = _lastSoft = _lastTarget = 0; _lockAge = _softAge = _trail = 0; return; }
            var hard = Hard();
            var dl = ImGui.GetBackgroundDrawList();
            if (Cfg.ShowTarget) DrawTarget(dl, hard); else { _lastTarget = 0; _trail = 0; }
            if (Cfg.ShowLockOn)
            {
                DrawReticle(dl, hard, false, ref _lastLock, ref _lockAge, ref _lockSize);
                DrawReticle(dl, Soft(hard), true, ref _lastSoft, ref _softAge, ref _softSize);
            }
            else { _lastLock = _lastSoft = 0; _lockAge = _softAge = 0; }
        }

        /// <summary>A cutscene is playing: the game hides its own target bar and ring then, so ours goes too.</summary>
        private static bool InCutscene()
        {
            var c = KingdomHeartsPlugin.Cond;
            return c[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent]
                || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
                || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78]
                || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
                || c[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51];
        }

        private static uint U(Vector4 c, float a = 1f) => ImGui.GetColorU32(c with { W = c.W * a });

        /// <summary>Lock-on reticles using the original KH Command UI art (lock_blue / lock_gold), sized by the target's on-screen height.</summary>
        private void DrawReticle(ImDrawListPtr dl, IGameObject? t, bool soft, ref ulong lastId, ref float age, ref float smooth)
        {
            if (t == null) { lastId = 0; age = smooth = 0; return; }
            var cfg = Cfg;
            var nominal = Math.Clamp(cfg.LockSize, 12, 120);
            var newLock = lastId != t.GameObjectId;
            if (newLock) { lastId = t.GameObjectId; age = 0; smooth = 0; }
            var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, .1f);
            age += dt;

            var height = Math.Clamp(cfg.LockHeight + Math.Max(0, t.HitboxRadius - 1) * cfg.LockBossHeight, 0, 25);
            var world = t.Position + new Vector3(0, height, 0);
            var gui = KingdomHeartsPlugin.Gui;
            var middle = cfg.CentreOnBody && TargetCentre.Find(t, out var body) ? body : world;
            if (!gui.WorldToScreen(middle, out var center) || !float.IsFinite(center.X) || !float.IsFinite(center.Y)) return;
            if (center.X < 0 || center.Y < 0 || center.X > _screen.X || center.Y > _screen.Y) return;

            // size follows the target's projected body height (responds to distance and camera zoom)
            var maxSize = nominal * (cfg.ScaleReticleWithDistance ? Math.Clamp(cfg.LockMaxScale, 1f, 2.5f) : 1.10f);
            var desired = nominal;
            if (cfg.ScaleReticleWithDistance)
            {
                var half = new Vector3(0, Math.Clamp(height, .55f, 8f), 0);
                if (gui.WorldToScreen(world - half, out var b) && gui.WorldToScreen(world + half, out var top))
                    desired = Math.Clamp(nominal * Vector2.Distance(top, b) / Math.Clamp(cfg.LockReferenceHeight, 50f, 250f), nominal, maxSize);
                else if (gui.WorldToScreen(world - half * .125f, out var lo) && gui.WorldToScreen(world + half * .125f, out var hi))
                    desired = Math.Clamp(nominal * Vector2.Distance(lo, hi) * 8f / Math.Clamp(cfg.LockReferenceHeight, 50f, 250f), nominal, maxSize);
                else if (smooth > 0) desired = Math.Clamp(smooth, nominal, maxSize);
            }
            if (newLock || smooth <= 0 || !cfg.ScaleReticleWithDistance) smooth = desired;
            else smooth += (desired - smooth) * (1f - MathF.Exp(-18f * dt));

            // original KH Command UI reticle art: blue for the hard target, gold for mouseover/soft target
            var intro = cfg.AnimateLockOn ? 1 + .10f * MathF.Pow(1 - Math.Clamp(age / .16f, 0, 1), 2) : 1;
            var side = new Vector2(Math.Clamp(smooth * intro, nominal, maxSize));
            var tex = KingdomHeartsPlugin.Tp.GetFromFile(Path.Combine(KingdomHeartsPlugin.TemplateLocation, "Textures", "Command", soft ? "lock_gold.png" : "lock_blue.png"));
            dl.AddImage(tex.GetWrapOrEmpty().Handle, center - side * .5f, center + side * .5f, Vector2.Zero, Vector2.One, 0xffffffff);
            if (!soft) Scope(dl, t, center, side.X, age);
        }

        /// <summary>Blitzball touch on the hard-target lock: a thin cyan tracking ring that snaps in and slowly turns,
        /// orange pass ticks in its gaps, and the range in the stat-strip style (orange number, teal unit).</summary>
        private static void Scope(ImDrawListPtr dl, IGameObject t, Vector2 c, float side, float age)
        {
            var cfg = Cfg;
            var cyan = new Vector4(.45f, .92f, 1f, 1f); var orange = new Vector4(1f, .58f, .16f, 1f); var teal = new Vector4(.35f, .85f, .80f, 1f);
            var dark = new Vector4(.02f, .04f, .10f, 1f);
            var snap = Math.Clamp(age / .22f, 0, 1); var ease = 1 - MathF.Pow(1 - snap, 3);
            var r = side * (.60f + .35f * (1 - ease));
            if (cfg.ReticleScope)
            {
                var spin = age * .55f; var a = .85f * ease;
                var t2 = MathF.Max(1.3f, side * .018f);
                for (var q = 0; q < 4; q++)
                {
                    var a0 = spin + q * MathF.PI / 2 + .26f; var a1 = spin + (q + 1) * MathF.PI / 2 - .26f;
                    dl.PathArcTo(c, r, a0, a1, 12); dl.PathStroke(U(dark, .55f * a), ImDrawFlags.None, t2 + 2f);
                    dl.PathArcTo(c, r, a0, a1, 12); dl.PathStroke(U(cyan, a), ImDrawFlags.None, t2);
                    // orange pass tick in the gap
                    var g = spin + (q + 1) * MathF.PI / 2; var d = new Vector2(MathF.Cos(g), MathF.Sin(g)); var n = new Vector2(-d.Y, d.X);
                    var k = MathF.Max(3f, side * .045f);
                    var p0 = c + d * (r - k); var p1 = c + d * r + n * k * .6f; var p2 = c + d * (r + k); var p3 = c + d * r - n * k * .6f;
                    dl.AddQuadFilled(p0, p1, p2, p3, U(dark, .6f * a));
                    dl.AddQuadFilled(Vector2.Lerp(c, p0, 1) + d * .8f, p1 - n * .8f, p2 - d * .8f, p3 + n * .8f, U(orange, a));
                }
            }
            if (!cfg.ReticleRange) return;
            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null || me.GameObjectId == t.GameObjectId) return;
            var dist = MathF.Max(0, Vector3.Distance(me.Position, t.Position) - t.HitboxRadius);
            var num = dist < 100 ? dist.ToString("0.0") : dist.ToString("0");
            var f = ImGui.GetFont(); var fs = Math.Clamp(side * .20f, 13f, 22f); var us = fs * .7f;
            var nw = ImGui.CalcTextSize(num).X * fs / ImGui.GetFontSize(); var uw = ImGui.CalcTextSize("y").X * us / ImGui.GetFontSize();
            var pos = new Vector2(c.X - (nw + 2 + uw) / 2f, c.Y + side * .5f + 3f);
            void O(Vector2 p, float sz, Vector4 col, string s)
            {
                foreach (var o in new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, -1), new Vector2(0, 1.3f) }) dl.AddText(f, sz, p + o * 1.2f, U(dark, .95f), s);
                dl.AddText(f, sz, p, U(col), s);
            }
            O(pos, fs, orange, num);
            O(pos + new Vector2(nw + 2, fs - us - 1), us, teal, "y");
            dl.AddLine(new Vector2(pos.X, pos.Y + fs + 2), new Vector2(pos.X + nw + 2 + uw, pos.Y + fs + 2), U(new Vector4(.33f, .26f, .95f, 1f), .9f), 2f);
        }

        /// <summary>In a PvP match enemy players show as their job, as the game marks them. You, your party and your alliance keep
        /// their names, and so does everyone in the Wolves' Den.</summary>
        private static string ShownName(ICharacter t)
        {
            if (t is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter || !KingdomHeartsPlugin.Cs.IsPvPExcludingDen || Friendly(t)) return Utilities.Disguise.Of(t.Name.ToString());
            var job = t.ClassJob.ValueNullable?.Name.ExtractText() ?? "";
            return job == "" ? "Player" : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(job);
        }

        /// <summary>You, or someone in your party or alliance.</summary>
        private static unsafe bool Friendly(ICharacter t)
        {
            if (t.EntityId == KingdomHeartsPlugin.Ot.LocalPlayer?.EntityId) return true;
            var gm = FFXIVClientStructs.FFXIV.Client.Game.Group.GroupManager.Instance();
            return gm != null && (gm->MainGroup.IsEntityIdInParty(t.EntityId) || gm->MainGroup.IsEntityIdInAlliance(t.EntityId));
        }

        private void DrawTarget(ImDrawListPtr dl, IGameObject? hard)
        {
            if (hard is not ICharacter t || t.MaxHp == 0 || t.CurrentHp == 0) { _lastTarget = 0; _trail = 0; return; }
            uint max = t.MaxHp, cur = Math.Min(t.CurrentHp, max);
            // somebody In Character, while you are: what their Commsphere profile says
            var sheet = Utilities.RpStats.Of(t);
            if (sheet is { HasHp: true } rp) (max, cur) = ((uint)rp.MaxHp, (uint)Math.Clamp(rp.Hp, 0, rp.MaxHp));
            var hp = (float)((double)cur / max);
            if (_lastTarget != t.GameObjectId || hp >= _trail) _trail = hp;
            else _trail = Math.Max(hp, _trail - Math.Max(0, ImGui.GetIO().DeltaTime) * .22f);
            _lastTarget = t.GameObjectId;
            var n = Cfg.AdaptiveStocks ? Math.Clamp((int)Math.Ceiling(max / (double)Math.Clamp(Cfg.HpPerStock, 1000, 100000000)), 1, Math.Clamp(Cfg.MaxStocks, 1, 15)) : 1;
            var hostile = (t.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.Hostile) != 0 || (t is IBattleNpc bn && (byte)bn.BattleNpcKind == 5);   // 5 = enemy combatant
            var bottom = DrawGauge(dl, ShownName(t), sheet is { Level: >= 0 } at ? at.Level : t.Level, cur, max, hp, _trail, n, hostile);
            // the game's own target bar may be turned off, so the gauge carries the cast bar itself
            if (Cfg.ShowTargetCast && t is IBattleChara caster) bottom = DrawCast(dl, caster, bottom);
            RightClick(t, bottom);
            if (Cfg.ShowTargetStatuses && t is IBattleChara bc) DrawStatuses(dl, bc, bottom);
        }

        /// <summary>
        /// Right-clicking the gauge opens the game's own menu for the target (Reset Striking Dummy Enmity, Focus Target,
        /// markers), as its target bar does. The gauge itself is only drawn, so this lays an unseen button over it.
        /// </summary>
        private static unsafe void RightClick(IGameObject t, float bottom)
        {
            // out of the way while a menu is open, or it would take the clicks meant for the menu
            var menu = (FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("ContextMenu", 1).Address;
            if (menu != null && menu->IsVisible) return;
            var s = Math.Clamp(Cfg.TargetScale, .5f, 2f);
            ImGui.SetNextWindowPos(new Vector2(Cfg.TargetX, Cfg.TargetY));
            ImGui.SetNextWindowSize(new Vector2(Math.Clamp(Cfg.TargetWidth, 140, 600) * s, Math.Max(20, bottom - Cfg.TargetY)));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            if (ImGui.Begin("##blitztargetclick", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoBringToFrontOnFocus)
                && ImGui.IsWindowHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right) && t.IsValid() && t.Address != 0)
            {
                var hud = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentHUD.Instance();
                if (hud != null) hud->OpenContextMenuFromTarget((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)t.Address);
            }
            ImGui.End();
            ImGui.PopStyleVar(2);
        }

        /// <summary>The target's cast bar under its HP gauge: what it's casting, time left, and a flashing
        /// INTERRUPT tag when it can be interrupted. Returns the y below it.</summary>
        private static float DrawCast(ImDrawListPtr dl, IBattleChara t, float y)
        {
            if (!t.IsCasting || t.TotalCastTime <= 0) return y;
            var cfg = Cfg;
            var s = Math.Clamp(cfg.TargetScale, .5f, 2f);
            var W = Math.Clamp(cfg.TargetWidth, 140, 600) * s;
            var x = cfg.TargetX;
            var fs = ImGui.GetFontSize() * .95f * s;
            var f = Math.Clamp(t.CurrentCastTime / t.TotalCastTime, 0f, 1f);
            var left = MathF.Max(0, t.TotalCastTime - t.CurrentCastTime);

            string name;
            try
            {
                name = (int)t.CastActionType == 1
                    ? KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRow(t.CastActionId).Name.ExtractText()
                    : "";
            }
            catch { name = ""; }
            if (name == "") name = "Casting";

            var interrupt = t.IsCastInterruptible;
            var pulse = .55f + .45f * MathF.Sin((float)ImGui.GetTime() * 9f);
            y += 3 * s;
            Outlined(dl, new Vector2(x, y), fs, new Vector4(.97f, .97f, 1f, 1f), name);
            var tl = $"{left:0.0}";
            var tw = TextW(tl, fs) + 2 + TextW("s", fs * .7f);
            Pair(dl, x + W - tw, y, fs, tl, "s");
            if (interrupt)
            {
                var tag = "INTERRUPT";
                var gx = x + TextW(name, fs) + 10 * s;
                if (gx + TextW(tag, fs * .8f) < x + W - tw - 8 * s)
                    Outlined(dl, new Vector2(gx, y + fs * .15f), fs * .8f, new Vector4(.45f, .92f, 1f, pulse), tag);
            }
            y += fs + 3 * s;

            // angled bar like the HP bar: gold fill, cyan frame that flashes when it can be interrupted
            var bh = 8 * s; var slant = bh * .9f; var bw = W - slant;
            Vector2 P(float fx, float fy) => new(x + slant + fx - (fy / bh) * slant, y + fy);
            void Quad(float x0, float x1, float y0, float y1, uint c) => dl.AddQuadFilled(P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1), c);
            Quad(-2, bw + 2, -2 * s, bh + 2 * s, U(new Vector4(0.03f, 0.06f, 0.14f, .92f)));
            var top = new Vector4(1f, .86f, .40f, 1f); var bot = new Vector4(1f, .50f, .12f, 1f);
            if (f > 0)
            {
                Quad(0, bw * f, 0, bh / 2, U(top));
                Quad(0, bw * f, bh / 2, bh, U(bot));
                dl.AddLine(P(bw * f, 0), P(bw * f, bh), U(new Vector4(1, 1, 1, .9f)), 1.5f);
            }
            var frame = interrupt ? new Vector4(.45f, .92f, 1f, pulse) : Steel;
            dl.AddQuad(P(-2, -2 * s), P(bw + 2, -2 * s), P(bw + 2, bh + 2 * s), P(-2, bh + 2 * s), U(frame), interrupt ? 2f * s : 1.2f);
            return y + bh + 8 * s;
        }

        // Blitzball scoreboard palette (from the FFX match HUD): team strips, orange numbers, teal unit labels
        private static readonly Vector4 Num = new(1.00f, 0.58f, 0.16f, 1f);      // orange numbers
        private static readonly Vector4 Unit = new(0.35f, 0.86f, 0.78f, 1f);     // teal labels
        private static readonly Vector4 Royal = new(0.16f, 0.24f, 0.95f, 1f);    // underline
        private static readonly Vector4 Steel = new(0.62f, 0.74f, 0.88f, 1f);    // rails (player HUD)

        private static void Outlined(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string text, float o = 1.2f)
        {
            var f = ImGui.GetFont(); var dark = U(new Vector4(0.02f, 0.03f, 0.08f, 0.95f));
            dl.AddText(f, size, p + new Vector2(-o, 0), dark, text); dl.AddText(f, size, p + new Vector2(o, 0), dark, text);
            dl.AddText(f, size, p + new Vector2(0, -o), dark, text); dl.AddText(f, size, p + new Vector2(0, o + .4f), dark, text);
            dl.AddText(f, size, p, U(col), text);
        }

        private static float TextW(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

        /// <summary>Draws "1234 HP" style value/unit pairs; returns the x after the last one.</summary>
        private static float Pair(ImDrawListPtr dl, float x, float y, float numSize, string num, string unit)
        {
            Outlined(dl, new Vector2(x, y), numSize, Num, num, 1f);
            x += TextW(num, numSize) + 2;
            var us = numSize * .62f;
            Outlined(dl, new Vector2(x, y + numSize - us - numSize * .08f), us, Unit, unit, .8f);
            return x + TextW(unit, us);
        }

        /// <summary>
        /// Target gauge in the Blitzball scoreboard style: white outlined name, a team-coloured stat strip
        /// (blue = friendly, maroon = opponent) with orange numbers and teal labels over a royal-blue underline,
        /// then an angled HP bar with steel rails like the player HUD, and stock pips for very large HP pools.
        /// Returns the y below the gauge.
        /// </summary>
        private static float DrawGauge(ImDrawListPtr dl, string name, int level, uint current, uint max, float hp, float previous, int n, bool hostile)
        {
            var cfg = Cfg;
            var s = Math.Clamp(cfg.TargetScale, .5f, 2f);
            var W = Math.Clamp(cfg.TargetWidth, 140, 600) * s;
            var p = new Vector2(cfg.TargetX, cfg.TargetY);
            var units = (double)current * n / max;
            var full = current > 0 ? Math.Clamp((int)Math.Ceiling(units) - 1, 0, n - 1) : 0;
            var seg = (float)Math.Clamp(units - full, 0, 1);
            var oldSeg = Math.Clamp(previous * n - full, 0, 1);
            var fs = ImGui.GetFontSize();

            // name: white outlined caption
            Outlined(dl, p, fs * 1.15f * s, new Vector4(.97f, .97f, 1f, 1f), name);

            // stat strip (rounded left end like the match HUD)
            var sy = p.Y + fs * 1.25f * s;
            var sh = fs * 1.45f * s;
            var team = hostile ? new Vector4(0.48f, 0.08f, 0.16f, 0.82f) : new Vector4(0.10f, 0.20f, 0.52f, 0.78f);
            var teamHi = hostile ? new Vector4(0.70f, 0.16f, 0.26f, 0.82f) : new Vector4(0.20f, 0.36f, 0.78f, 0.78f);
            var sMin = new Vector2(p.X, sy); var sMax = new Vector2(p.X + W, sy + sh);
            dl.AddRectFilled(sMin, sMax, U(team), sh * .5f, ImDrawFlags.RoundCornersLeft);
            dl.AddRectFilledMultiColor(new Vector2(sMin.X + sh * .5f, sMin.Y), new Vector2(sMax.X, sMin.Y + sh * .45f),
                U(teamHi, .55f), U(teamHi, .15f), U(teamHi, 0f), U(teamHi, 0f));                                   // soft top sheen
            dl.AddLine(new Vector2(sMin.X + sh * .35f, sMax.Y - 1), new Vector2(sMax.X, sMax.Y - 1), U(Royal), 2.2f * s);   // royal underline

            var ny = sy + (sh - fs * 1.3f * s) / 2f;
            var x = Pair(dl, sMin.X + sh * .55f, ny, fs * 1.3f * s, $"{current:N0}", "HP");
            if (cfg.ShowRawHp) x = Pair(dl, x + 10 * s, ny, fs * 1.0f * s, $"/{max:N0}", "");
            // right side: level and percent
            var pct = $"{hp * 100f:0.0}";
            var lvl = $"{level}";
            var rx = sMax.X - 8 * s - (TextW(pct, fs * 1.3f * s) + 2 + TextW("%", fs * .8f * s));
            Pair(dl, rx, ny, fs * 1.3f * s, pct, "%");
            var lx = rx - 14 * s - (TextW(lvl, fs * 1.3f * s) + 2 + TextW("LV", fs * .8f * s));
            if (lx > x + 8 * s) Pair(dl, lx, ny, fs * 1.3f * s, lvl, "LV");

            // angled HP bar with steel rails (matches the player HUD bars)
            var by = sMax.Y + 5 * s;
            var bh = 11 * s; var slant = bh * .9f;
            Vector2 P(float fx, float fy) => new(p.X + slant + fx - (fy / bh) * slant, by + fy);   // shear: top leans right
            void Quad(float x0, float x1, float y0, float y1, uint c) => dl.AddQuadFilled(P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1), c);
            var bw = W - slant;
            Quad(-2, bw + 2, -3 * s, bh + 3 * s, U(new Vector4(0.03f, 0.06f, 0.14f, .92f)));                // well + rails backing
            dl.AddLine(P(-2, -3 * s), P(bw + 2, -3 * s), U(Steel, .9f), 1.2f);
            dl.AddLine(P(-2, bh + 3 * s), P(bw + 2, bh + 3 * s), U(Steel, .7f), 1.2f);
            dl.AddLine(P(-2, -3 * s), P(-2, bh + 3 * s), U(Steel, .9f), 1.4f);
            dl.AddLine(P(bw + 2, -3 * s), P(bw + 2, bh + 3 * s), U(Steel, .9f), 1.4f);
            dl.AddLine(P(0, bh + 5.5f * s), P(bw, bh + 5.5f * s), U(Num, .9f), 1.2f);                      // orange hairline (player HUD)

            // fill: opponents burn orange-to-crimson, allies the player HUD blue; drawn in strips for a vertical gradient
            var top = hostile ? new Vector4(1.00f, 0.62f, 0.25f, 1f) : new Vector4(0.55f, 0.85f, 1.00f, 1f);
            var bot = hostile ? new Vector4(0.62f, 0.06f, 0.12f, 1f) : new Vector4(0.06f, 0.32f, 0.92f, 1f);
            if (oldSeg > seg) Quad(bw * seg, bw * oldSeg, 0, bh, U(new Vector4(1f, 0.93f, 0.72f, .9f)));       // white-gold damage flash
            if (seg > 0)
            {
                const int bands = 6;
                for (var i = 0; i < bands; i++)
                {
                    var f0 = i / (float)bands; var f1 = (i + 1) / (float)bands;
                    Quad(0, bw * seg, bh * f0, bh * f1, U(Vector4.Lerp(top, bot, (f0 + f1) / 2f)));
                }
                dl.AddLine(P(1, 1.2f), P(bw * seg - 1, 1.2f), U(new Vector4(1, 1, 1, .5f)), 1.2f);               // gloss
                dl.AddLine(P(bw * seg, 0), P(bw * seg, bh), U(new Vector4(1, 1, 1, .9f)), 1.6f);                // leading edge
            }
            for (var i = 1; i < 10; i++) dl.AddLine(P(bw * i / 10f, 0), P(bw * i / 10f, bh), U(new Vector4(0, 0, 0, .35f)), 1f);   // 10% segment ticks

            // stock pips: small slanted chips under the bar's right end, orange (opponent) or blue (ally)
            var py = by + bh + 9 * s;
            if (n > 1)
            {
                var pw = 9 * s; var ph = 7 * s; var gap = 3 * s;
                var pipCol = hostile ? Num : new Vector4(0.30f, 0.62f, 1f, 1f);
                for (var i = 0; i < n - 1; i++)
                {
                    var x1 = p.X + W - i * (pw + gap); var x0 = x1 - pw;
                    var filled = i < full;
                    dl.AddQuadFilled(new Vector2(x0 + 2 * s, py), new Vector2(x1 + 2 * s, py), new Vector2(x1, py + ph), new Vector2(x0, py + ph),
                        filled ? U(pipCol) : U(new Vector4(0.05f, 0.08f, 0.18f, .9f)));
                    dl.AddQuad(new Vector2(x0 + 2 * s, py), new Vector2(x1 + 2 * s, py), new Vector2(x1, py + ph), new Vector2(x0, py + ph), U(Steel, .8f), 1f);
                }
                py += ph + 4 * s;
            }
            return py;
        }

        /// <summary>Target's status effects as game icons (yours first, cyan underline) with remaining seconds and stacks.</summary>
        private static void DrawStatuses(ImDrawListPtr dl, IBattleChara t, float y)
        {
            var cfg = Cfg;
            var s = Math.Clamp(cfg.TargetScale, .5f, 2f) * Math.Clamp(cfg.TargetStatusScale, .5f, 2f);
            var me = KingdomHeartsPlugin.Ot.LocalPlayer?.EntityId ?? 0;
            var list = new System.Collections.Generic.List<(uint icon, float time, bool mine, bool debuff)>();
            foreach (var st in t.StatusList)
            {
                if (st == null || st.StatusId == 0) continue;
                var data = st.GameData.Value;
                if (data.Icon == 0) continue;
                var icon = data.Icon + (data.MaxStacks > 0 && st.Param > 1 ? (uint)st.Param - 1 : 0);
                var mine = st.SourceId == me;
                if (cfg.OnlyMyStatuses && !mine) continue;
                list.Add((icon, st.RemainingTime, mine, data.StatusCategory == 2));
            }
            if (list.Count == 0) return;
            list.Sort((a, b) => a.mine != b.mine ? (a.mine ? -1 : 1) : a.debuff != b.debuff ? (a.debuff ? -1 : 1) : 0);

            var iw = 22 * s; var ih = iw * 32f / 24f; var gap = 3 * s;
            var x = cfg.TargetX; var maxX = cfg.TargetX + Math.Clamp(cfg.TargetWidth, 140, 600) * Math.Clamp(cfg.TargetScale, .5f, 2f);
            var fs = ImGui.GetFontSize() * .85f * s;
            foreach (var (icon, time, mine, _) in list)
            {
                if (x + iw > maxX) { x = cfg.TargetX; y += ih + fs + 6 * s; }
                var wrap = KingdomHeartsPlugin.Tp.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(icon)).GetWrapOrEmpty();
                dl.AddImage(wrap.Handle, new Vector2(x, y), new Vector2(x + iw, y + ih), Vector2.Zero, Vector2.One, 0xffffffff);
                if (mine) dl.AddLine(new Vector2(x + 1, y + ih + 1.5f), new Vector2(x + iw - 1, y + ih + 1.5f), U(Cyan), 2f * s);
                if (time > 0.05f)
                {
                    var txt = time >= 60 ? $"{MathF.Ceiling(time / 60f)}m" : $"{MathF.Ceiling(time)}";
                    var tw = TextW(txt, fs);
                    Outlined(dl, new Vector2(x + (iw - tw) / 2f, y + ih + 2.5f * s), fs, mine ? Cyan : new Vector4(.95f, .95f, 1f, 1f), txt, 1f);
                }
                x += iw + gap;
            }
        }

        // ------------------------------------------------------------------ settings tab

        public void DrawSettings()
        {
            var cfg = Cfg;
            ImGui.TextDisabled("Hotbar styling has moved to the Hotbars tab.");
            ImGui.Separator();
            ImGui.Checkbox("Target HP gauge##CMD", ref cfg.ShowTarget);
            ImGui.InputFloat("Gauge X##CMD", ref cfg.TargetX, 1, 25);
            ImGui.InputFloat("Gauge Y##CMD", ref cfg.TargetY, 1, 25);
            if (ImGui.InputFloat("Gauge width##CMD", ref cfg.TargetWidth, 1, 10)) cfg.TargetWidth = Math.Clamp(cfg.TargetWidth, 140, 600);
            ImGui.SliderFloat("Gauge scale##CMD", ref cfg.TargetScale, .5f, 2f, "%.2f");
            ImGui.Checkbox("Extra HP bars (pips) for big targets##CMD", ref cfg.AdaptiveStocks);
            if (cfg.AdaptiveStocks)
            {
                ImGui.DragInt("HP per bar (approx.)##CMD", ref cfg.HpPerStock, 1000, 1000, 100000000);
                ImGui.SliderInt("Maximum HP bars##CMD", ref cfg.MaxStocks, 1, 15);
            }
            ImGui.Checkbox("Show max HP too##CMD", ref cfg.ShowRawHp);
            ImGui.Checkbox("Target's cast bar##CMD", ref cfg.ShowTargetCast);
            ImGui.Checkbox("Target's status effects##CMD", ref cfg.ShowTargetStatuses);
            ImGui.SameLine(); ImGui.Checkbox("Only mine##CMD", ref cfg.OnlyMyStatuses);
            ImGui.SliderFloat("Status icon size##CMD", ref cfg.TargetStatusScale, .5f, 2f, "%.2f");

            ImGui.Separator();
            ImGui.Checkbox("Lock-on reticle##CMD", ref cfg.ShowLockOn);
            ImGui.SameLine(); ImGui.Checkbox("Gold mouseover / soft target##CMD", ref cfg.ShowSoftTarget);
            ImGui.Checkbox("Animate lock-on##CMD", ref cfg.AnimateLockOn);
            ImGui.Checkbox("Blitz tracking ring##CMD", ref cfg.ReticleScope);
            ImGui.SameLine(); ImGui.Checkbox("Range readout##CMD", ref cfg.ReticleRange);
            ImGui.SliderFloat("Reticle size at distance (px)##CMD", ref cfg.LockSize, 12, 120, "%.0f");
            ImGui.Checkbox("Grow when the target is close##CMD", ref cfg.ScaleReticleWithDistance);
            if (cfg.ScaleReticleWithDistance)
            {
                ImGui.SliderFloat("Largest close-up size##CMD", ref cfg.LockMaxScale, 1f, 2.5f, "%.2fx");
                ImGui.SliderFloat("Reference target height (px)##CMD", ref cfg.LockReferenceHeight, 50f, 250f, "%.0f");
            }
            ImGui.Checkbox("Centre on the target's body##CMD", ref cfg.CentreOnBody);
            if (!cfg.CentreOnBody)
            {
                ImGui.SliderFloat("Reticle height (yalms)##CMD", ref cfg.LockHeight, 0, 10, "%.2f");
                ImGui.SliderFloat("Extra height on large targets##CMD", ref cfg.LockBossHeight, 0, 2, "%.2f");
            }

            ImGui.Separator();
            ImGui.Checkbox("Target sounds##CMD", ref cfg.PlayTargetSounds);
            ImGui.SameLine(); if (ImGui.Checkbox("Also on soft targets##CMD", ref cfg.PlaySoftTargetSounds)) ResetSound();
            ImGui.SliderFloat("Sound volume##CMD", ref cfg.TargetSoundVolume, 0, 1, "%.2f");
            if (_audio != null)
            {
                if (ImGui.Button("Test acquire##CMD")) _audio.Play(true, cfg.TargetSoundVolume);
                ImGui.SameLine();
                if (ImGui.Button("Test release##CMD")) _audio.Play(false, cfg.TargetSoundVolume);
                if (!string.IsNullOrEmpty(_audio.Error)) ImGui.TextWrapped(_audio.Error);
            }
            else ImGui.TextWrapped("Audio unavailable: " + _audioError);
            ImGui.TextDisabled("Last sound event: " + SoundStatus);

            ImGui.Separator();
            if (ImGui.Checkbox("Hide the game's target ring##CMD", ref cfg.HideNativeRing)) { _ringApplied = null; Save(); }
            ImGui.SameLine(); if (ImGui.Button("Reapply##Ring")) _ringApplied = null;
            ImGui.TextDisabled(_ringStatus);
            if (ImGui.Checkbox("Hide the game's overhead target arrow (needs Penumbra)##CMD", ref cfg.HideNativeArrow)) { _redirect.Reapply(); Save(); }
            ImGui.SameLine(); if (ImGui.Button("Reapply##Arrow")) _redirect.Reapply();
            ImGui.TextDisabled(_redirect.Status);
        }
    }
}
