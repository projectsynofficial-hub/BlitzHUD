using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Bindings.ImGui;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.Enums;
using KingdomHeartsPlugin.UIElements.Experience;
using KingdomHeartsPlugin.UIElements.HealthBar;
using KingdomHeartsPlugin.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;

namespace KingdomHeartsPlugin
{
    // It is good to have this be disposable in general, in case you ever need it
    // to do any cleanup
    public class PluginUI : IDisposable
    {
        internal Settings Configuration;
        public readonly HealthFrame HealthFrame;
        private readonly FileDialogManager _dialogManager;
        /*private TextureWrap _testTextureWrap;
        private float _width;
        private float _height;
        private float[] pos;
        private float[] pos2;
        private float[] uv;
        private float[] uv2;*/

        // this extra bool exists for ImGui, since you can't ref a property
        private bool visible = true;
        public bool Visible
        {
            get => visible;
            set => visible = value;
        }

        private bool settingsVisible = false;
        public bool SettingsVisible
        {
            get => settingsVisible;
            set => settingsVisible = value;
        }

        // passing in the image here just for simplicity
        public PluginUI(Settings configuration)
        {
            Configuration = configuration;
            HealthFrame = new HealthFrame();
            _dialogManager = SetupDialogManager();

            /*_testTextureWrap = KingdomHeartsPlugin.Pi.UiBuilder.LoadImage(Path.Combine(KingdomHeartsPlugin.TemplateLocation, @"Textures\LimitGauge\number_2.png"));
            pos = new float[4];
            pos2 = new float[4];
            uv = new float[4];
            uv2 = new float[4];
            _width = 256;
            _height = 256;*/
        }

        public void Dispose()
        {
            try { Configuration.Save(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't save the settings"); }
            Utilities.BattleSignal.Dispose();
            HealthFrame?.Dispose();
            _bubbles.Dispose();
            _tracker.Dispose();
            _party.Dispose(); _alliance.Dispose();
            _dock.Dispose();
            _hotbars.Dispose();
            _matchClock.Dispose();
            _areaMap.Dispose();
            _targetHud?.Dispose();
            Portrait.Dispose();
            ImageDrawing.Dispose();
            //_testTextureWrap?.Dispose();
        }

        private long _keptAt;

        /// <summary>Settings save by themselves: a moment after a change, and when the plugin closes or updates.</summary>
        private void Keep()
        {
            try { Configuration.SaveIfChanged(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't save the settings"); }
        }

        public void OnUpdate()
        {
            if (Environment.TickCount64 - _keptAt < 1000) return;
            _keptAt = Environment.TickCount64;
            Keep();
        }

        public void Draw()
        {
            // This is our only draw handler attached to UIBuilder, so it needs to be
            // able to draw any windows we might have open.
            // Each method checks its own visibility/state to ensure it only draws when
            // it actually makes sense.
            // There are other ways to do this, but it is generally best to keep the number of
            // draw delegates as low as possible.

            Utilities.Scr.Look();
            // a Commsphere battle has the screen: only the chat (with its frame) and chat bubbles stay
            if (Utilities.BattleSignal.On)
            {
                try { _bubbles.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Sphere Bubbles draw failed"); }
                if (!Utilities.BattleSignal.Results) { _chatFrame.Draw(); Utilities.TypingLine.Draw(); }
                DrawSettingsWindow();
                return;
            }

            try { Utilities.TypingLine.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Who's typing draw failed"); }
            try { _areaMap.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Map window theme draw failed"); }
            try { _miniResize.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Minimap resize failed"); }
            try { Yielding(() => _targetHud?.Draw()); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Target HUD draw failed"); }
            try { _hotbars.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Hotbar styling draw failed"); }
            try { Yielding(() => _matchClock.Draw()); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Match clock draw failed"); }
            try { Yielding(() => _dock.Draw()); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Command dock / XP draw failed"); }
            try { Yielding(() => { _party.Draw(); _alliance.Draw(); }); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Party list draw failed"); }
            try { _tracker.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Quest tracker draw failed"); }
            try { _bubbles.Draw(); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Sphere Bubbles draw failed"); }
            _chatFrame.Draw();
            DrawMainWindow();
            _clock.DrawWindow();
            try { Yielding(() => _mail.Draw()); } catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Mail notice draw failed"); }
            DrawSettingsWindow();
        }

        private readonly global::KingdomHeartsPlugin.UIElements.Clock.ClockWidget _clock = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Clock.MailNotice _mail = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Chat.ChatFrame _chatFrame = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Bubbles.SphereBubbles _bubbles = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Tracker.QuestTracker _tracker = new();
        private global::KingdomHeartsPlugin.UIElements.Command.TargetHud? _targetHud;
        private readonly global::KingdomHeartsPlugin.UIElements.Party.PartyHud _party = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Party.AllianceHud _alliance = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Dock.DockHud _dock = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Map.MatchClock _matchClock = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Map.AreaMapFrame _areaMap = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Map.MinimapResize _miniResize = new();
        private readonly global::KingdomHeartsPlugin.UIElements.Command.HotbarHud _hotbars = new();

        public void StartTargetHud()
        {
            try { _targetHud = new global::KingdomHeartsPlugin.UIElements.Command.TargetHud(); }
            catch (Exception e) { KingdomHeartsPlugin.Pl.Error(e, "Command menu / target HUD failed to start"); }
        }

        public void DrawMainWindow()
        {
            Visible = true;

            CheckNpcTalkingVisibility();

            if (!Visible || !KingdomHeartsPlugin.Ui.Configuration.Enabled)
            {
                return;
            }


            ImGuiWindowFlags window_flags = 0;
            window_flags |= ImGuiWindowFlags.NoTitleBar;
            window_flags |= ImGuiWindowFlags.NoScrollbar;
            if (Configuration.Locked)
            {
                window_flags |= ImGuiWindowFlags.NoMove;
                window_flags |= ImGuiWindowFlags.NoMouseInputs;
                window_flags |= ImGuiWindowFlags.NoNav;
            }
            window_flags |= ImGuiWindowFlags.AlwaysAutoResize;
            window_flags |= ImGuiWindowFlags.NoBackground;

            var size = new Vector2(320, 320);
            ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowSizeConstraints(size, new Vector2(float.MaxValue, float.MaxValue));
            
            if (ImGui.Begin("KH Frame", ref visible, window_flags))
            {
                Utilities.HudMirror.Begin(ImGui.GetWindowDrawList(), Configuration.HpMirror);
                HealthFrame.Draw();
                Utilities.HudMirror.Apply(HealthFrame.Pivot);
            }
            ImGui.End();
        }

        private unsafe void CheckNpcTalkingVisibility()
        {
            var actionBarWidget = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_ActionBar", 1).Address;
            var actionCrossWidget = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_ActionCross", 1).Address;

            if (actionBarWidget == null || actionCrossWidget == null || !KingdomHeartsPlugin.Ui.Configuration.HideWhenNpcTalking) return;

            if (!actionBarWidget->IsVisible && !actionCrossWidget->IsVisible)
                Visible = false;
        }

        private void GeneralSettings()
        {
            if (!ImGui.BeginTabItem("General")) return;

            var enabled = Configuration.Enabled;
            if (ImGui.Checkbox("Visible", ref enabled))
            {
                Configuration.Enabled = enabled;
            }
            var hideWhenNpcTalking = Configuration.HideWhenNpcTalking;
            if (ImGui.Checkbox("Hide when dialogue box is shown", ref hideWhenNpcTalking))
            {
                Configuration.HideWhenNpcTalking = hideWhenNpcTalking;
            }

            var locked = Configuration.Locked;
            if (ImGui.Checkbox("Locked", ref locked))
            {
                Configuration.Locked = locked;
            }

            var scale = Configuration.Scale;
            if (ImGui.InputFloat("Scale", ref scale, 0.025f, 0.1f))
            {
                Configuration.Scale = scale;
                if (Configuration.Scale < 0.25f)
                    Configuration.Scale = 0.25f;
                if (Configuration.Scale > 3)
                    Configuration.Scale = 3;
            }

            /*ImGui.NewLine();
                ImGui.Separator();

                ImGui.SliderFloat("Width", ref _width, 0, 512);
                ImGui.SliderFloat("Height", ref _height, 0, 512);
                ImGui.SliderFloat("Pos[0]", ref pos[0], 0, 256);
                ImGui.SliderFloat("Pos[1]", ref pos[1], 0, 256);
                ImGui.SliderFloat("Pos[2]", ref pos[2], 0, 256);
                ImGui.SliderFloat("Pos[3]", ref pos[3], 0, 256);
                ImGui.SliderFloat("Pos2[0]", ref pos2[0], 0, 256);
                ImGui.SliderFloat("Pos2[1]", ref pos2[1], 0, 256);
                ImGui.SliderFloat("Pos2[2]", ref pos2[2], 0, 256);
                ImGui.SliderFloat("Pos2[3]", ref pos2[3], 0, 256);
                ImGui.SliderFloat("UV[0]", ref uv[0], 0, 1);
                ImGui.SliderFloat("UV[1]", ref uv[1], 0, 1);
                ImGui.SliderFloat("UV[2]", ref uv[2], 0, 1);
                ImGui.SliderFloat("UV[3]", ref uv[3], 0, 1);
                ImGui.SliderFloat("UV2[0]", ref uv2[0], 0, 1);
                ImGui.SliderFloat("UV2[1]", ref uv2[1], 0, 1);
                ImGui.SliderFloat("UV2[2]", ref uv2[2], 0, 1);
                ImGui.SliderFloat("UV2[3]", ref uv2[3], 0, 1);

                ImGui.NewLine();

                //ImGui.Image(_testTextureWrap.Handle, new Vector2(pos[0], pos[1]), new Vector2(uv[0], uv[1]), new Vector2(uv[2], uv[3]));

                var dl = ImGui.GetWindowDrawList();
                ImGui.Dummy(new Vector2(_width, _height));
                double width = _testTextureWrap.Width;
                double height = _testTextureWrap.Height;
                Vector2 position = ImGui.GetItemRectMin();

                dl.PushClipRect(position - new Vector2(0, 0), position + new Vector2(_width, _height));
                dl.AddImageQuad(_testTextureWrap.Handle, 
                    position + new Vector2((pos[0]), (pos[1])), 
                    position + new Vector2((pos[2]), (pos[3])),
                    position + new Vector2((pos2[0]), (pos2[1])),
                    position + new Vector2((pos2[2]), (pos2[3]))/*,
                    position + new Vector2((uv[0]), (uv[1])), 
                    position + new Vector2((uv[2]), (uv[3])),
                    position + new Vector2((uv2[0]), (uv2[1])),
                    position + new Vector2((uv2[2]), (uv2[3]))
                    );
                dl.PopClipRect();*/

            ImGui.EndTabItem();
        }

        private void HealthSettings()
        {
            if (!ImGui.BeginTabItem("Health")) return;

            var enabled = Configuration.HpBarEnabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                Configuration.HpBarEnabled = enabled;
            }
            var mirrorModes = new[] { "Normal", "Mirrored left-right", "Mirrored up-down", "Mirrored both ways" };
            var mm = Configuration.HpMirror;
            if (ImGui.BeginCombo("HP frame direction##HPM", mirrorModes[System.Math.Clamp(mm, 0, 3)]))
            {
                for (var mi = 0; mi < mirrorModes.Length; mi++)
                    if (ImGui.Selectable(mirrorModes[mi], mi == mm)) Configuration.HpMirror = mi;
                ImGui.EndCombo();
            }
            ImGui.TextDisabled("Flips the ring, bars, Limit gauge and EXP ring around the ring's centre. Numbers and labels stay readable.");
            var ng = Configuration.HpNameGlyphs;
            if (ImGui.Checkbox("Your name in glyphs around the HP ring##HPN", ref ng)) Configuration.HpNameGlyphs = ng;
            var nt = Configuration.HpNameText;
            if (ImGui.InputTextWithHint("Ring text##HPN", "empty = your character's name", ref nt, 40)) Configuration.HpNameText = nt;
            ImGui.TextDisabled("Letters A-Z only; spaces separate the words (shown with orange dots between).");
            ImGui.NewLine();
            ImGui.Separator();
            ImGui.Text("Length");
            ImGui.Separator();
            if (ImGui.TreeNode("Standard"))
            {
                ImGui.BeginGroup();

                var fullRing = Configuration.HpForFullRing;
                if (ImGui.InputInt("HP for full ring", ref fullRing, 5, 50))
                {
                    Configuration.HpForFullRing = fullRing;
                    if (Configuration.HpForFullRing < 1)
                        Configuration.HpForFullRing = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text($"How much HP will make the ring max out, then goes long bar.\n\nDefault: {Defaults.HpForFullRing}");
                    ImGui.End();
                }

                var hpPerPixel = Configuration.HpPerPixelLongBar;
                if (ImGui.InputFloat("HP per pixel for long bar", ref hpPerPixel, 5, 50))
                {
                    Configuration.HpPerPixelLongBar = hpPerPixel;
                    if (Configuration.HpPerPixelLongBar < 0.0001f)
                        Configuration.HpPerPixelLongBar = 0.0001f;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text($"Defines the width of the long bar.\n100 would mean that every 100 HP over the value set for HP for full ring, the bar is 1 pixel wider.\n\nDefault: {Defaults.HpPerPixelLongBar}");
                    ImGui.End();
                }

                var maxLength = Configuration.MaximumHpForMaximumLength;
                if (ImGui.InputInt("Max HP for maximum total length", ref maxLength, 5, 50))
                {
                    Configuration.MaximumHpForMaximumLength = maxLength;
                    if (Configuration.MaximumHpForMaximumLength < 1)
                        Configuration.MaximumHpForMaximumLength = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text(
                        $"Defines when the total bar size, including the ring, will stop getting larger.\n10000 would make the bar stop getting longer at 10000 MaxHP. Prevents an HP bar that's too big.\n\nDefault: {Defaults.MaximumHpForMaximumLength}");
                    ImGui.End();
                }

                var minLength = Configuration.MinimumHpForLength;
                if (ImGui.InputInt("Max HP for minimum length", ref minLength, 5, 50))
                {
                    Configuration.MinimumHpForLength = minLength;
                    if (Configuration.MinimumHpForLength < 1)
                        Configuration.MinimumHpForLength = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text(
                        $"Defines when the total bar size, including the ring, will stop getting smaller.\n1000 would make the bar stop getting smaller at 1000 MaxHP. Prevents an HP bar that's too small.\n\nDefault: {Defaults.MinimumHpForLength}");
                    ImGui.End();
                }
                ImGui.EndGroup();
                ImGui.TreePop();
            }


            if (ImGui.TreeNode("PvP"))
            {
                ImGui.BeginGroup();

                var fullRing = Configuration.PvpHpForFullRing;
                if (ImGui.InputInt("HP for full ring", ref fullRing, 5, 50))
                {
                    Configuration.PvpHpForFullRing = fullRing;
                    if (Configuration.PvpHpForFullRing < 1)
                        Configuration.PvpHpForFullRing = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text($"How much HP will make the ring max out, then goes long bar.\n\nDefault: {Defaults.PvpHpForFullRing}");
                    ImGui.End();
                }

                var hpPerPixel = Configuration.PvpHpPerPixelLongBar;
                if (ImGui.InputFloat("HP per pixel for long bar", ref hpPerPixel, 5, 50))
                {
                    Configuration.PvpHpPerPixelLongBar = hpPerPixel;
                    if (Configuration.PvpHpPerPixelLongBar < 0.0001f)
                        Configuration.PvpHpPerPixelLongBar = 0.0001f;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text($"Defines the width of the long bar.\n100 would mean that every 100 HP over the value set for HP for full ring, the bar is 1 pixel wider.\n\nDefault: {Defaults.PvpHpPerPixelLongBar}");
                    ImGui.End();
                }

                var maxLength = Configuration.PvpMaximumHpForMaximumLength;
                if (ImGui.InputInt("Max HP for maximum total length", ref maxLength, 5, 50))
                {
                    Configuration.PvpMaximumHpForMaximumLength = maxLength;
                    if (Configuration.PvpMaximumHpForMaximumLength < 1)
                        Configuration.PvpMaximumHpForMaximumLength = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text(
                        $"Defines when the total bar size, including the ring, will stop getting larger.\n10000 would make the bar stop getting longer at 10000 MaxHP. Prevents an HP bar that's too big.\n\nDefault: {Defaults.PvpMaximumHpForMaximumLength}");
                    ImGui.End();
                }

                var minLength = Configuration.PvpMinimumHpForLength;
                if (ImGui.InputInt("Max HP for minimum length", ref minLength, 5, 50))
                {
                    Configuration.PvpMinimumHpForLength = minLength;
                    if (Configuration.PvpMinimumHpForLength < 1)
                        Configuration.PvpMinimumHpForLength = 1;
                }

                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text(
                        $"Defines when the total bar size, including the ring, will stop getting smaller.\n1000 would make the bar stop getting smaller at 1000 MaxHP. Prevents an HP bar that's too small.\n\nDefault: {Defaults.PvpMinimumHpForLength}");
                    ImGui.End();
                }

                ImGui.EndGroup();
                ImGui.TreePop();
            }

            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("Value Text");
            ImGui.Separator();

            var hpTextPos = new Vector2(Configuration.HpValueTextPositionX, Configuration.HpValueTextPositionY);
            if (ImGui.DragFloat2("Text Position (X, Y)", ref hpTextPos))
            {
                Configuration.HpValueTextPositionX = hpTextPos.X;
                Configuration.HpValueTextPositionY = hpTextPos.Y;
            }

            var hpTextSize = Configuration.HpValueTextSize;
            if (ImGui.InputFloat("Text Size", ref hpTextSize))
            {
                Configuration.HpValueTextSize = hpTextSize;
            }

            if (ImGui.BeginCombo("Text Alignment", Enum.GetName((TextAlignment)Configuration.HpValueTextAlignment)))
            {
                var alignments = Enum.GetNames(typeof(TextAlignment));
                for (int i = 0; i < alignments.Length; i++)
                {
                    if (ImGui.Selectable(alignments[i]))
                    {
                        Configuration.HpValueTextAlignment = i;
                    }
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("TT1", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text("Please note that center and right alignments are not perfect and may not hold the same position.");
                ImGui.End();
            }
            
            if (ImGui.BeginCombo("Text Formatting", Configuration.HpValueTextStyle.GetDescription()))
            {
                var styles = (NumberFormatStyle[])Enum.GetValues(typeof(NumberFormatStyle));
                for (int i = 0; i < styles.Length; i++)
                {
                    if (ImGui.Selectable($"{styles[i].GetDescription()} ({StringFormatting.FormatDigits(1234567, (NumberFormatStyle)i)}) ({StringFormatting.FormatDigits(54321, (NumberFormatStyle)i)})"))
                    {
                        Configuration.HpValueTextStyle = (NumberFormatStyle)i;
                    }
                }
                ImGui.EndCombo();
            }

            var showHpVal = Configuration.ShowHpVal;
            if (ImGui.Checkbox("Show HP Value", ref showHpVal))
            {
                Configuration.ShowHpVal = showHpVal;
            }


            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("Miscellaneous");
            ImGui.Separator();

            var lowHpPercent = Configuration.LowHpPercent;
            if (ImGui.SliderFloat("Percent To Trigger Low HP", ref lowHpPercent, 0, 100))
            {
                Configuration.LowHpPercent = lowHpPercent;
            }

            var hpDamageWobbleIntensity = Configuration.HpDamageWobbleIntensity;
            if (ImGui.SliderFloat("Damage wobble intensity %", ref hpDamageWobbleIntensity, 0, 200))
            {
                Configuration.HpDamageWobbleIntensity = hpDamageWobbleIntensity;
            }

            var showHpRecovery = Configuration.ShowHpRecovery;
            if (ImGui.Checkbox("Show HP Recovery", ref showHpRecovery))
            {
                Configuration.ShowHpRecovery = showHpRecovery;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("TT2", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text("Shows a blue bar for when HP is recovered then gradually fills the green bar.");
                ImGui.End();
            }

            ImGui.EndTabItem();
        }

        private void ResourceSettings()
        {
            if (!ImGui.BeginTabItem("MP/GP/CP")) return;

            var enabled = Configuration.ResourceBarEnabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                Configuration.ResourceBarEnabled = enabled;
            }
            ImGui.NewLine();
            ImGui.Separator();
            ImGui.Text("Position");
            var resourcePosX = Configuration.ResourceBarPositionX;
            if (ImGui.InputFloat("X Position##MP", ref resourcePosX, 1, 25))
            {
                Configuration.ResourceBarPositionX = resourcePosX;
            }
            var resourcePosY = Configuration.ResourceBarPositionY;
            if (ImGui.InputFloat("Y Position##MP", ref resourcePosY, 1, 25))
            {
                Configuration.ResourceBarPositionY = resourcePosY;
            }

            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("Value Text");
            ImGui.Separator();

            var showVal = Configuration.ShowResourceVal;
            if (ImGui.Checkbox("Show Resource Value", ref showVal))
            {
                Configuration.ShowResourceVal = showVal;
            }
            var resourceTextPosX = Configuration.ResourceTextPositionX;
            if (ImGui.InputFloat("Text X Position##MP", ref resourceTextPosX, 1, 25))
            {
                Configuration.ResourceTextPositionX = resourceTextPosX;
            }
            var resourceTextPosY = Configuration.ResourceTextPositionY;
            if (ImGui.InputFloat("Text Y Position##MP", ref resourceTextPosY, 1, 25))
            {
                Configuration.ResourceTextPositionY = resourceTextPosY;
            }

            var resourceTextSize = Configuration.ResourceTextSize;
            if (ImGui.InputFloat("Text Size", ref resourceTextSize))
            {
                Configuration.ResourceTextSize = resourceTextSize;
            }

            if (ImGui.BeginCombo("Text Alignment", Enum.GetName((TextAlignment)Configuration.ResourceTextAlignment)))
            {
                var alignments = Enum.GetNames(typeof(TextAlignment));
                for (int i = 0; i < alignments.Length; i++)
                {
                    if (ImGui.Selectable(alignments[i]))
                    {
                        Configuration.ResourceTextAlignment = i;
                    }
                }
                ImGui.EndCombo();
            }

            if (ImGui.BeginCombo("Text Formatting", Configuration.ResourceTextStyle.GetDescription()))
            {
                var styles = (NumberFormatStyle[])Enum.GetValues(typeof(NumberFormatStyle));
                for (int i = 0; i < styles.Length; i++)
                {
                    if (ImGui.Selectable($"{styles[i].GetDescription()} ({StringFormatting.FormatDigits(10000, (NumberFormatStyle)i)})"))
                    {
                        Configuration.ResourceTextStyle = (NumberFormatStyle)i;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("Length");
            ImGui.Separator();
            ImGui.Text("MP");
            ImGui.Separator();

            var mpPerPixel = Configuration.MpPerPixelLength;
            if (ImGui.InputFloat("MP per pixel for bar length", ref mpPerPixel, 0.1f, 0.5f, "%f"))
            {
                Configuration.MpPerPixelLength = mpPerPixel;
                if (Configuration.MpPerPixelLength < 0.0001f)
                    Configuration.MpPerPixelLength = 0.0001f;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines how long the MP bar is.\nFor example: If set to 20, every 20 MP would increase the width by 1 pixel.\n\nDefault: {Defaults.MpPerPixelLength}");
                ImGui.End();
            }

            var maximumMpLength = Configuration.MaximumMpLength;
            if (ImGui.InputInt("MP for maximum length", ref maximumMpLength, 1, 25))
            {
                Configuration.MaximumMpLength = maximumMpLength;
                if (Configuration.MaximumMpLength < 1)
                    Configuration.MaximumMpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxMP on how long the bar can get.\nSetting to 10000 would prevent the bar from getting longer after 10000 MaxMP.\n\nDefault: {Defaults.MaximumMpLength}");
                ImGui.End();
            }

            var minimumMpLength = Configuration.MinimumMpLength;
            if (ImGui.InputInt("MP for minimum length", ref minimumMpLength, 1, 25))
            {
                Configuration.MinimumMpLength = minimumMpLength;
                if (Configuration.MinimumMpLength < 1)
                    Configuration.MinimumMpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxMP on how small the bar can get.\nSetting to 100 would prevent the bar from getting smaller lower than 100 MaxMP.\n\nDefault: {Defaults.MinimumMpLength}");
                ImGui.End();
            }

            var truncate = Configuration.TruncateMp;
            if (ImGui.Checkbox("Truncate MP Value", ref truncate))
            {
                Configuration.TruncateMp = truncate;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("TT1", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text("Truncate MP from 10000 to 100.");
                ImGui.End();
            }

            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("GP");
            ImGui.Separator();

            var gpPerPixel = Configuration.GpPerPixelLength;
            if (ImGui.InputFloat("GP per pixel for bar length", ref gpPerPixel, 0.1f, 0.5f, "%f"))
            {
                Configuration.GpPerPixelLength = gpPerPixel;
                if (Configuration.GpPerPixelLength < 0.0001f)
                    Configuration.GpPerPixelLength = 0.0001f;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines how long the GP bar is.\nFor example: If set to 20, every 20 GP would increase the width by 1 pixel.\n\nDefault: {Defaults.GpPerPixelLength}");
                ImGui.End();
            }

            var maximumGpLength = Configuration.MaximumGpLength;
            if (ImGui.InputInt("GP for maximum length", ref maximumGpLength, 1, 25))
            {
                Configuration.MaximumGpLength = maximumGpLength;
                if (Configuration.MaximumGpLength < 1)
                    Configuration.MaximumGpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxGP on how long the bar can get.\nSetting to 500 would prevent the bar from getting longer after 500 MaxGP.\n\nDefault: {Defaults.MaximumGpLength}");
                ImGui.End();
            }

            var minimumGpLength = Configuration.MinimumGpLength;
            if (ImGui.InputInt("GP for minimum length", ref minimumGpLength, 1, 25))
            {
                Configuration.MinimumGpLength = minimumGpLength;
                if (Configuration.MinimumGpLength < 1)
                    Configuration.MinimumGpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxGP on how small the bar can get.\nSetting to 100 would prevent the bar from getting smaller lower than 100 MaxGP.\n\nDefault: {Defaults.MinimumGpLength}");
                ImGui.End();
            }

            ImGui.Separator();
            ImGui.NewLine();
            ImGui.Text("CP");
            ImGui.Separator();

            var cpPerPixel = Configuration.CpPerPixelLength;
            if (ImGui.InputFloat("CP per pixel for bar length", ref cpPerPixel, 0.1f, 0.5f, "%f"))
            {
                Configuration.CpPerPixelLength = cpPerPixel;
                if (Configuration.CpPerPixelLength < 0.0001f)
                    Configuration.CpPerPixelLength = 0.0001f;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines how long the CP bar is.\nFor example: If set to 20, every 20 CP would increase the width by 1 pixel.\n\nDefault: {Defaults.CpPerPixelLength}");
                ImGui.End();
            }

            var maximumCpLength = Configuration.MaximumCpLength;
            if (ImGui.InputInt("CP for maximum length", ref maximumCpLength, 1, 25))
            {
                Configuration.MaximumCpLength = maximumCpLength;
                if (Configuration.MaximumCpLength < 1)
                    Configuration.MaximumCpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxCP on how long the bar can get.\nSetting to 400 would prevent the bar from getting longer after 400 MaxCP.\n\nDefault: {Defaults.MaximumCpLength}");
                ImGui.End();
            }

            var minimumCpLength = Configuration.MinimumCpLength;
            if (ImGui.InputInt("CP for minimum length", ref minimumCpLength, 1, 25))
            {
                Configuration.MinimumCpLength = minimumCpLength;
                if (Configuration.MinimumCpLength < 1)
                    Configuration.MinimumCpLength = 1;
            }
            if (ImGui.IsItemHovered())
            {
                Vector2 m = ImGui.GetIO().MousePos;
                ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                ImGui.Text($"Defines the limit of MaxCP on how small the bar can get.\nSetting to 100 would prevent the bar from getting smaller lower than 100 MaxCP.\n\nDefault: {Defaults.MinimumCpLength}");
                ImGui.End();
            }

            ImGui.EndTabItem();
        }

        private void LimitSettings()
        {
            if (!ImGui.BeginTabItem("Limit Gauge")) return;

            var enabled = Configuration.LimitBarEnabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                Configuration.LimitBarEnabled = enabled;
            }
            var limitAlwaysShow = Configuration.LimitGaugeAlwaysShow;
            if (ImGui.Checkbox("Always Show", ref limitAlwaysShow))
            {
                Configuration.LimitGaugeAlwaysShow = limitAlwaysShow;
            }
            var limitDiadem = Configuration.LimitGaugeDiadem;
            if (ImGui.Checkbox("Show for Diadem Compressed Aether", ref limitDiadem))
            {
                Configuration.LimitGaugeDiadem = limitDiadem;
            }
            var limitPosX = Configuration.LimitGaugePositionX;
            if (ImGui.InputFloat("X Position", ref limitPosX, 1, 25))
            {
                Configuration.LimitGaugePositionX = limitPosX;
            }
            var limitPosY = Configuration.LimitGaugePositionY;
            if (ImGui.InputFloat("Y Position", ref limitPosY, 1, 25))
            {
                Configuration.LimitGaugePositionY = limitPosY;
            }

            ImGui.EndTabItem();
        }

        private void ChatFrameSettings()
        {
            if (!ImGui.BeginTabItem("Chat Frame")) return;

            var nc = Configuration.NovaChatEnabled;
            if (ImGui.Checkbox("Blitz Chat (replaces the game chat; takes effect after reloading the plugin)##CF", ref nc)) Configuration.NovaChatEnabled = nc;
            ImGui.TextWrapped("Blitz Chat settings: /blitzchat config   |   message history: /blitzchatlog");
            if (KingdomHeartsPlugin.NovaChat is { } chat)
            {
                var em = global::ChatTwo.Plugin.Config.ShowEmotes;
                if (ImGui.Checkbox("Turn some words into emojis (like Kappa)##CF", ref em)) chat.SetEmotes(em);
            }
            ImGui.Separator();
            var bd = Configuration.ChatBackdropEnabled; if (ImGui.Checkbox("Underwater backdrop##CF", ref bd)) Configuration.ChatBackdropEnabled = bd;
            var bo = Configuration.ChatBackdropAlpha; if (ImGui.SliderFloat("Backdrop opacity##CF", ref bo, 0f, 1f)) Configuration.ChatBackdropAlpha = bo;
            var bdim = Configuration.ChatBackdropShade; if (ImGui.SliderFloat("Darken for readability##CF", ref bdim, 0f, 0.9f)) Configuration.ChatBackdropShade = bdim;
            ImGui.Separator();
            var en = Configuration.ChatFrameEnabled;
            if (ImGui.Checkbox("Frame (script band, brackets, underline)##CF", ref en)) Configuration.ChatFrameEnabled = en;
            var at = Configuration.ChatFrameAttach;
            if (ImGui.Checkbox("Attach frame to Blitz Chat automatically##CF", ref at)) Configuration.ChatFrameAttach = at;
            ImGui.TextWrapped("When not attached, place the frame with these (screen pixels from the top-left corner).");
            var x = Configuration.ChatFrameX; if (ImGui.InputFloat("X Position##CF", ref x, 1, 25)) Configuration.ChatFrameX = x;
            var y = Configuration.ChatFrameY; if (ImGui.InputFloat("Y Position##CF", ref y, 1, 25)) Configuration.ChatFrameY = y;
            var w = Configuration.ChatFrameW; if (ImGui.InputFloat("Width##CF", ref w, 1, 25)) Configuration.ChatFrameW = Math.Max(50, w);
            var h = Configuration.ChatFrameH; if (ImGui.InputFloat("Height##CF", ref h, 1, 25)) Configuration.ChatFrameH = Math.Max(50, h);
            var op = Configuration.ChatFrameOpacity; if (ImGui.SliderFloat("Opacity##CF", ref op, 0f, 1f)) Configuration.ChatFrameOpacity = op;
            var band = Configuration.ChatFrameScriptBand; if (ImGui.Checkbox("Script band (top)##CF", ref band)) Configuration.ChatFrameScriptBand = band;
            var bs = Configuration.ChatFrameBandScale; if (ImGui.DragFloat("Script band scale##CF", ref bs, 0.01f, 0.5f, 2f)) Configuration.ChatFrameBandScale = bs;
            if (ImGui.Button("Reset position##CF")) { Configuration.ChatFrameX = -1; Configuration.ChatFrameY = -1; }

            ImGui.EndTabItem();
        }

        private void ClockSettings()
        {
            if (!ImGui.BeginTabItem("Clock")) return;

            var enabled = Configuration.ClockEnabled;
            if (ImGui.Checkbox("Enabled##Clock", ref enabled)) Configuration.ClockEnabled = enabled;

            string[] clockNames = { "Eorzea Time (ET)", "Local Time (LT)", "Server Time (ST)" };
            var mode = Math.Clamp(Configuration.ClockDefaultMode, 0, 2);
            if (ImGui.BeginCombo("Main clock##Clock", clockNames[mode]))
            {
                for (var i = 0; i < clockNames.Length; i++)
                {
                    if (ImGui.Selectable(clockNames[i])) Configuration.ClockDefaultMode = i;
                }
                ImGui.EndCombo();
            }

            var h24 = Configuration.Clock24h;
            if (ImGui.Checkbox("24-hour##Clock", ref h24)) Configuration.Clock24h = h24;

            var world = Configuration.ClockShowWorld;
            if (ImGui.Checkbox("Show world (home / visiting)##Clock", ref world)) Configuration.ClockShowWorld = world;

            var hide = Configuration.ClockHideServerBar;
            if (ImGui.Checkbox("Hide the game's server info bar (world, connection icon, clock)##Clock", ref hide)) Configuration.ClockHideServerBar = hide;

            var scale = Configuration.ClockScale;
            if (ImGui.DragFloat("Scale##Clock", ref scale, 0.01f, 0.25f, 3f)) Configuration.ClockScale = scale;

            var clockX = Configuration.ClockX;
            if (ImGui.InputFloat("X Position##Clock", ref clockX, 1, 25)) Configuration.ClockX = clockX;
            var clockY = Configuration.ClockY;
            if (ImGui.InputFloat("Y Position##Clock", ref clockY, 1, 25)) Configuration.ClockY = clockY;
            if (ImGui.Button("Reset position##Clock")) { Configuration.ClockX = -1; Configuration.ClockY = -1; }
            ImGui.TextWrapped("Position is in screen pixels from the top-left corner. Click the clock in game to show all three times.");

            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            var mail = Configuration.MailEnabled;
            if (ImGui.Checkbox("New mail##Mail", ref mail)) Configuration.MailEnabled = mail;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("A letter with how many you haven't read. It's only there while you have some.");
            if (mail)
            {
                var show = global::KingdomHeartsPlugin.UIElements.Clock.MailNotice.Preview;
                if (ImGui.Checkbox("Show it now##Mail", ref show)) global::KingdomHeartsPlugin.UIElements.Clock.MailNotice.Preview = show;
                var mailScale = Configuration.MailScale;
                if (ImGui.DragFloat("Scale##Mail", ref mailScale, 0.01f, 0.5f, 3f)) Configuration.MailScale = Math.Clamp(mailScale, 0.5f, 3f);
                var mailX = Configuration.MailX;
                if (ImGui.InputFloat("X Position##Mail", ref mailX, 1, 25)) Configuration.MailX = mailX;
                var mailY = Configuration.MailY;
                if (ImGui.InputFloat("Y Position##Mail", ref mailY, 1, 25)) Configuration.MailY = mailY;
                if (ImGui.Button("Reset position##Mail")) { Configuration.MailX = -1; Configuration.MailY = -1; }
            }

            ImGui.EndTabItem();
        }

        private void GilSettings()
        {
            if (!ImGui.BeginTabItem("Gil Counter")) return;

            var enabled = Configuration.GilEnabled;
            if (ImGui.Checkbox("Enabled##Gil", ref enabled))
            {
                Configuration.GilEnabled = enabled;
            }
            var gilPosX = Configuration.GilPositionX;
            if (ImGui.InputFloat("X Position##Gil", ref gilPosX, 1, 25))
            {
                Configuration.GilPositionX = gilPosX;
            }
            var gilPosY = Configuration.GilPositionY;
            if (ImGui.InputFloat("Y Position##Gil", ref gilPosY, 1, 25))
            {
                Configuration.GilPositionY = gilPosY;
            }
            var gilScale = Configuration.GilScale;
            if (ImGui.DragFloat("Scale##Gil", ref gilScale, 0.01f, 0.25f, 3f))
            {
                Configuration.GilScale = gilScale;
            }

            ImGui.EndTabItem();
        }

        private void ArtSettings()
        {
            if (!ImGui.BeginTabItem("Blitz Art")) return;
            ImGui.TextWrapped("The Blitz Radar minimap is built into Blitz HUD now. It's applied through Penumbra automatically (nothing is imported into your collections), so there's nothing to install by hand. Needs Penumbra.");
            ImGui.Separator();
            var m = Configuration.ArtMinimap; if (ImGui.Checkbox("Square Blitz Radar minimap##ART", ref m)) { Configuration.ArtMinimap = m; _targetHud?.ReapplyArt(); }
            if (ImGui.Button("Reapply##ART")) _targetHud?.ReapplyArt();
            ImGui.TextWrapped(_targetHud?.ArtStatus ?? "Needs the Command & Target part to be running.");
            ImGui.TextDisabled("Needs Penumbra. If the old look is still showing, change zones or relog.");
            ImGui.EndTabItem();
        }

        private void MinimapSettings()
        {
            if (!ImGui.BeginTabItem("Minimap")) return;
            ImGui.Text("Match clock, position (POS) and weather (WX) modules");
            ImGui.TextWrapped("Under the minimap, like the Blitzball radar's score strip: day and night are the two halves, with the sun and moon crests and the travelling sphere.");
            var mc = Configuration.MatchClockEnabled; if (ImGui.Checkbox("Match clock under the minimap##MC", ref mc)) Configuration.MatchClockEnabled = mc;
            var amt = Configuration.MapWindowTheme; if (ImGui.Checkbox("Blitz theme for the big map (M): navy frame, blue buttons, script band, brackets##MC", ref amt)) Configuration.MapWindowTheme = amt;
            ImGui.TextUnformatted("Map look (minimap and big map):");
            var mms = Configuration.MinimapStyle;
            if (ImGui.RadioButton("Blue Blitz##MMS", mms == 2)) Configuration.MinimapStyle = 2; ImGui.SameLine();
            if (ImGui.RadioButton("Final Fantasy X##MMS", mms == 3)) Configuration.MinimapStyle = 3; ImGui.SameLine();
            if (ImGui.RadioButton("Bright blue##MMS", mms == 1)) Configuration.MinimapStyle = 1; ImGui.SameLine();
            if (ImGui.RadioButton("Game parchment##MMS", mms == 0)) Configuration.MinimapStyle = 0;
            var mlt = Configuration.MapLight; if (ImGui.Checkbox("Camera light on the maps##MMS", ref mlt)) Configuration.MapLight = mlt;
            var mcp = Configuration.MinimapCompass; if (ImGui.Checkbox("Minimap compass and gear##MMS", ref mcp)) Configuration.MinimapCompass = mcp; ImGui.SameLine();
            var mfm = Configuration.MinimapFrame; if (ImGui.Checkbox("Minimap frame and + / - buttons##MMS", ref mfm)) Configuration.MinimapFrame = mfm;
            if (Configuration.MinimapStyle >= 2) { var mfp = Configuration.MinimapFfxPointer; if (ImGui.Checkbox("FFX pointer for your arrow (yellow, in a pink ring)##MMS", ref mfp)) Configuration.MinimapFfxPointer = mfp; }
            if (_areaMap.MapColourStatus != "" && Configuration.MinimapStyle != 0) ImGui.TextDisabled(_areaMap.MapColourStatus);
            if (Configuration.MinimapStyle >= 2 && Configuration.MinimapFfxPointer && _areaMap.PointerStatus != "") ImGui.TextDisabled(_areaMap.PointerStatus);
            var mcc = Configuration.MatchClockCoords; if (ImGui.Checkbox("Position module (left, under the W)##MC", ref mcc)) Configuration.MatchClockCoords = mcc;
            ImGui.SameLine(); var wx = Configuration.MapWeather; if (ImGui.Checkbox("Weather module on the left##MC", ref wx)) Configuration.MapWeather = wx;
            var gap = Configuration.MapSideGap; if (ImGui.SliderFloat("Gap between map and side panels##MC", ref gap, -10f, 20f, "%.0f px")) Configuration.MapSideGap = gap;
            var fr = Configuration.MapFrameRatio; if (ImGui.SliderFloat("Map frame width (fine-tune if panels don't touch the frame)##MC", ref fr, .6f, 1f, "%.2f")) Configuration.MapFrameRatio = fr;
            var wxo = Configuration.WeatherX; if (ImGui.InputFloat("Weather X offset##MC", ref wxo, 1, 10)) Configuration.WeatherX = wxo;
            var wyo = Configuration.WeatherY; if (ImGui.InputFloat("Weather Y offset##MC", ref wyo, 1, 10)) Configuration.WeatherY = wyo;
            var cxo = Configuration.CoordsX; if (ImGui.InputFloat("Coordinates X offset##MC", ref cxo, 1, 10)) Configuration.CoordsX = cxo;
            var cyo = Configuration.CoordsY; if (ImGui.InputFloat("Coordinates Y offset##MC", ref cyo, 1, 10)) Configuration.CoordsY = cyo;
            var mcs = Configuration.MatchClockScale; if (ImGui.SliderFloat("Match clock size##MC", ref mcs, .6f, 1.8f, "%.2f")) Configuration.MatchClockScale = mcs;
            var mx = Configuration.MatchClockX; if (ImGui.InputFloat("Match clock X offset##MC", ref mx, 1, 10)) Configuration.MatchClockX = mx;
            var my = Configuration.MatchClockY; if (ImGui.InputFloat("Match clock Y offset##MC", ref my, 1, 10)) Configuration.MatchClockY = my;
            ImGui.EndTabItem();
        }

        private void DockSettings()
        {
            if (!ImGui.BeginTabItem("Dock & XP")) return;
            ImGui.TextWrapped("Main menu buttons as a Sphere Grid path, and the XP bar as a Blitzball team-menu panel. The game's own versions stay underneath (invisible), so clicking still opens the same menus. Move them with the game's HUD Layout.");
            ImGui.Separator();
            var d = Configuration.DockEnabled; if (ImGui.Checkbox("Sphere Grid command dock##DK", ref d)) Configuration.DockEnabled = d;
            var z = Configuration.DockZigZag; if (ImGui.Checkbox("Zig-zag path##DK", ref z)) Configuration.DockZigZag = z;
            ImGui.SameLine(); var cd = Configuration.DockCodes; if (ImGui.Checkbox("Codes under nodes (CH, DU...)##DK", ref cd)) Configuration.DockCodes = cd;
            var ns = Configuration.DockNodeScale; if (ImGui.SliderFloat("Node size##DK", ref ns, .6f, 1.4f, "%.2f")) Configuration.DockNodeScale = ns;
            var mg = Configuration.DockMenuGap; if (ImGui.SliderFloat("Gap between dock and its menus##DK", ref mg, 0f, 60f, "%.0f px")) Configuration.DockMenuGap = mg;
            ImGui.Separator();
            var x = Configuration.XpEnabled; if (ImGui.Checkbox("Blitz XP panel##DK", ref x)) Configuration.XpEnabled = x;
            var xs = Configuration.XpScale; if (ImGui.SliderFloat("XP panel size##DK", ref xs, .6f, 1.6f, "%.2f")) Configuration.XpScale = xs;
            ImGui.EndTabItem();
        }

        private void PartySettings()
        {
            if (!ImGui.BeginTabItem("Party")) return;
            ImGui.TextWrapped("Restyles the party list as Blitzball team stat strips. The game's list stays underneath (invisible), so clicking a member still targets them. Move it with the game's HUD Layout.");
            ImGui.Separator();
            var en = Configuration.PartyEnabled; if (ImGui.Checkbox("Blitz party list##PL", ref en)) Configuration.PartyEnabled = en;
            var al = Configuration.AllianceEnabled; if (ImGui.Checkbox("Alliance lists as team cards (24-player raids)##PL", ref al)) Configuration.AllianceEnabled = al;
            var mp = Configuration.PartyShowMp; if (ImGui.Checkbox("MP bars##PL", ref mp)) Configuration.PartyShowMp = mp;
            ImGui.SameLine(); var cast = Configuration.PartyShowCast; if (ImGui.Checkbox("Cast bars##PL", ref cast)) Configuration.PartyShowCast = cast;
            ImGui.SameLine(); var st = Configuration.PartyShowStatuses; if (ImGui.Checkbox("Status effects##PL", ref st)) Configuration.PartyShowStatuses = st;
            var ms = Configuration.PartyMaxStatuses; if (ImGui.SliderInt("Most status icons per member##PL", ref ms, 1, 20)) Configuration.PartyMaxStatuses = ms;
            var fn = Configuration.PartyFirstNameOnly; if (ImGui.Checkbox("First names only##PL", ref fn)) Configuration.PartyFirstNameOnly = fn;
            var ts = Configuration.PartySize; if (ImGui.SliderFloat("Text size##PL", ref ts, .6f, 1.6f, "%.2f")) Configuration.PartySize = ts;
            var js = Configuration.PartyIconScale; if (ImGui.SliderFloat("Job icon size##PL", ref js, .5f, 1.5f, "%.2f")) Configuration.PartyIconScale = js;
            var sw = Configuration.PartyStripWidth; if (ImGui.SliderFloat("Longest HP bar##PL", ref sw, 120f, 320f, "%.0f")) Configuration.PartyStripWidth = sw;
            var bym = Configuration.PartyBarsByMaxHp; if (ImGui.Checkbox("Bar length follows each member's max HP / MP##PL", ref bym)) Configuration.PartyBarsByMaxHp = bym;
            ImGui.EndTabItem();
        }

        /// <summary>Draws an overlay into the background list, then fades it if a game right-click menu is open over it.</summary>
        private static void Yielding(Action draw)
        {
            var bg = ImGui.GetBackgroundDrawList();
            var start = bg.VtxBuffer.Size; var istart = bg.IdxBuffer.Size;
            draw();
            Utilities.OverlayYield.Apply(bg, start, istart);
        }

        private void HotbarSettings()
        {
            if (!ImGui.BeginTabItem("Playbook")) return;
            ImGui.TextWrapped("The KH command menu rebuilt in the Blitzball theme, around your own hotbars. Each bar gets a slab that only fills the margins around its slots (icons, keybinds and cooldowns stay as the game draws them). Using an ability on a bar makes it the selected slab: gold rim, cursor and its emblem.");
            ImGui.Separator();
            var r = Configuration.HotbarRails; if (ImGui.Checkbox("Playbook slabs##HB", ref r)) Configuration.HotbarRails = r;
            ImGui.SameLine(); var hd = Configuration.HotbarHeader; if (ImGui.Checkbox("PLAYBOOK header tab##HB", ref hd)) Configuration.HotbarHeader = hd;
            if (Configuration.HotbarHeader)
            {
                var hl = Configuration.HotbarHeaderLocked; if (ImGui.Checkbox("Lock the PLAYBOOK tab##HB", ref hl)) Configuration.HotbarHeaderLocked = hl;
                ImGui.SameLine(); if (ImGui.Button("Put it back##HB")) { Configuration.HotbarHeaderX = 0; Configuration.HotbarHeaderY = 0; }
                var hx = Configuration.HotbarHeaderX; if (ImGui.InputFloat("Tab X offset##HB", ref hx, 1, 25)) Configuration.HotbarHeaderX = hx;
                var hy = Configuration.HotbarHeaderY; if (ImGui.InputFloat("Tab Y offset##HB", ref hy, 1, 25)) Configuration.HotbarHeaderY = hy;
            }
            var rs = Configuration.HotbarRailScale; if (ImGui.SliderFloat("Slab size##HB", ref rs, .6f, 1.6f, "%.2f")) Configuration.HotbarRailScale = rs;
            ImGui.Separator();
            var st = Configuration.HotbarStack; if (ImGui.Checkbox("Stack Hotbars 1-4 as one menu##HB", ref st)) Configuration.HotbarStack = st;
            ImGui.TextDisabled("Off: you place every bar with HUD Layout. Turning it off puts the bars back.");
            if (Configuration.HotbarStack)
            {
                var x = Configuration.HotbarStackX; if (ImGui.InputFloat("Menu X##HB", ref x, 1, 25)) Configuration.HotbarStackX = x;
                var y = Configuration.HotbarStackY; if (ImGui.InputFloat("Menu Y##HB", ref y, 1, 25)) Configuration.HotbarStackY = y;
                var g = Configuration.HotbarStackGap; if (ImGui.SliderFloat("Gap between slabs##HB", ref g, 0f, 30f, "%.0f px")) Configuration.HotbarStackGap = g;
                var sl = Configuration.HotbarSlide; if (ImGui.SliderFloat("Selected slab slides out by##HB", ref sl, 0f, 40f, "%.0f px")) Configuration.HotbarSlide = sl;
            }
            ImGui.Separator();
            ImGui.Text("Emblems (shown in the selected slab's right end). Empty = the default.");
            IconPicker("Bar 1 emblem (default: sphere)", "EM1", Configuration.Emblem1, p => Configuration.Emblem1 = p);
            IconPicker("Bar 2 emblem (default: wizard hat)", "EM2", Configuration.Emblem2, p => Configuration.Emblem2 = p);
            IconPicker("Bar 3 emblem (default: potion)", "EM3", Configuration.Emblem3, p => Configuration.Emblem3 = p);
            IconPicker("Bar 4 emblem (default: star)", "EM4", Configuration.Emblem4, p => Configuration.Emblem4 = p);
            ImGui.TextDisabled("Square PNGs with transparent backgrounds look best.");
            ImGui.EndTabItem();
        }

        private void CommandSettings()
        {
            if (!ImGui.BeginTabItem("Command & Target")) return;
            if (_targetHud != null) _targetHud.DrawSettings();
            else ImGui.TextWrapped("The command menu / target HUD failed to start. Check /xllog for the error.");
            ImGui.EndTabItem();
        }

        private void TrackerSettings()
        {
            if (!ImGui.BeginTabItem("Quest Tracker")) return;

            ImGui.TextWrapped("Restyles the game's quest list and the Current Main Scenario Quest banner. The game's own list stays underneath (invisible), so clicking entries still works. Move them with the game's HUD Layout.");
            ImGui.Separator();
            var en = Configuration.TrackerEnabled; if (ImGui.Checkbox("Quest list##QT", ref en)) Configuration.TrackerEnabled = en;
            ImGui.SameLine(); var bn = Configuration.MsqBannerEnabled; if (ImGui.Checkbox("Main Scenario banner##QT", ref bn)) Configuration.MsqBannerEnabled = bn;
            var ts = Configuration.TrackerTextScale; if (ImGui.SliderFloat("Text size##QT", ref ts, 0.8f, 1.5f, "%.2f")) Configuration.TrackerTextScale = ts;
            var po = Configuration.TrackerPanelOpacity; if (ImGui.SliderFloat("Backing strip opacity##QT", ref po, 0f, 0.95f)) Configuration.TrackerPanelOpacity = po;

            ImGui.Separator();
            ImGui.TextDisabled("Regular quests use the drawn water sphere. The Main Scenario can use your own image:");
            IconPicker("Main Scenario icon image", "TrackerMsqIcon", Configuration.TrackerMsqIconPath, p => Configuration.TrackerMsqIconPath = p);
            ImGui.TextDisabled("Empty = Textures\\Tracker\\msq.png if it's there, otherwise the drawn gold star sphere.");
            ImGui.TextDisabled("A square PNG with a transparent background works best (64x64 or larger).");
            var isc = Configuration.TrackerIconScale; if (ImGui.SliderFloat("Main Scenario image size##QT", ref isc, 0.5f, 2.5f, "%.2f")) Configuration.TrackerIconScale = isc;
            var ig = Configuration.TrackerIconGlow; if (ImGui.Checkbox("Soft glow behind icons##QT", ref ig)) Configuration.TrackerIconGlow = ig;

            ImGui.EndTabItem();
        }

        private void IconPicker(string label, string id, string current, Action<string> set)
        {
            ImGui.Text(label);
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1, 0, 0, 1), FindImageMessage(current));
            var shown = current;
            ImGui.InputText($"##{id}", ref shown, 512, ImGuiInputTextFlags.ReadOnly);
            ImGui.SameLine();
            if (ImGui.Button($"Browse...##{id}"))
            {
                var startDir = string.IsNullOrEmpty(current) ? null : Path.GetDirectoryName(current);
                _dialogManager.OpenFileDialog($"Choose the {label.ToLowerInvariant()}", "Image Files{.png,.jpg,.jpeg,.bmp}",
                    (success, paths) => { if (success && paths.Count > 0) set(paths[0]); }, 1, startDir);
            }
            ImGui.SameLine();
            if (ImGui.Button($"Clear##{id}")) set("");
        }

        private void BubbleSettings()
        {
            if (!ImGui.BeginTabItem("Sphere Bubbles")) return;

            ImGui.TextWrapped("Speech bubbles over nearby players (and you) for recent lines. Emotes are italic except text in quotes.");
            ImGui.Separator();
            var en = Configuration.BubblesEnabled; if (ImGui.Checkbox("Enabled##SB", ref en)) Configuration.BubblesEnabled = en;

            ImGui.Text("Show for:");
            var say = Configuration.BubbleSay; if (ImGui.Checkbox("Say (white)##SB", ref say)) Configuration.BubbleSay = say;
            ImGui.SameLine(); var pt = Configuration.BubbleParty; if (ImGui.Checkbox("Party (blue)##SB", ref pt)) Configuration.BubbleParty = pt;
            ImGui.SameLine(); var tl = Configuration.BubbleTell; if (ImGui.Checkbox("Tell (purple)##SB", ref tl)) Configuration.BubbleTell = tl;
            var cw = Configuration.BubbleCwls; if (ImGui.Checkbox("Cross-world Linkshells (green)##SB", ref cw)) Configuration.BubbleCwls = cw;
            ImGui.SameLine(); var em = Configuration.BubbleEmote; if (ImGui.Checkbox("Emotes (italic)##SB", ref em)) Configuration.BubbleEmote = em;
            var me = Configuration.BubbleSelf; if (ImGui.Checkbox("Show my own bubbles##SB", ref me)) Configuration.BubbleSelf = me;
            var names = Configuration.BubbleNames; if (ImGui.Checkbox("Speaker name on top##SB", ref names)) Configuration.BubbleNames = names;
            ImGui.SameLine(); var tags = Configuration.BubbleTags; if (ImGui.Checkbox("Channel tag (PARTY, TELL, CWLS 2)##SB", ref tags)) Configuration.BubbleTags = tags;
            var ast = Configuration.BubbleAsteriskItalic; if (ImGui.Checkbox("*Asterisk actions* in italics (asterisks hidden)##SB", ref ast)) Configuration.BubbleAsteriskItalic = ast;

            ImGui.Separator();
            var rng = Configuration.BubbleRange; if (ImGui.SliderFloat("Range (yalms)##SB", ref rng, 5f, 50f, "%.0f")) Configuration.BubbleRange = rng;
            var sec = Configuration.BubbleSeconds; if (ImGui.SliderFloat("Seconds on screen##SB", ref sec, 2f, 15f, "%.1f")) Configuration.BubbleSeconds = sec;
            ImGui.TextDisabled("Longer lines stay up a little longer, up to 8 extra seconds.");
            var fpx = Configuration.BubbleFontPx; if (ImGui.SliderFloat("Text size##SB", ref fpx, 12f, 28f, "%.0f")) Configuration.BubbleFontPx = fpx;
            var mw = Configuration.BubbleMaxWidth; if (ImGui.SliderFloat("Max width##SB", ref mw, 140f, 520f, "%.0f")) Configuration.BubbleMaxWidth = mw;
            var op = Configuration.BubbleOpacity; if (ImGui.SliderFloat("Bubble opacity##SB", ref op, 0.2f, 1f)) Configuration.BubbleOpacity = op;
            var hh = Configuration.BubbleHeight; if (ImGui.SliderFloat("Height above head##SB", ref hh, -1f, 2f, "%.2f")) Configuration.BubbleHeight = hh;

            ImGui.EndTabItem();
        }

        private void ClassSettings()
        {
            if (!ImGui.BeginTabItem("Class Info")) return;

            ImGui.Text("Exp Info");
            ImGui.Separator();

            var expBarEnabled = Configuration.ExpBarEnabled;
            if (ImGui.Checkbox("EXP Bar Enabled", ref expBarEnabled))
            {
                Configuration.ExpBarEnabled = expBarEnabled;
            }

            if (ImGui.TreeNode("Exp Text"))
            {
                //ImGui.Indent(20);
                ImGui.BeginGroup();

                var expTextEnabled = Configuration.ExpValueTextEnabled;
                if (ImGui.Checkbox("Enabled", ref expTextEnabled))
                {
                    Configuration.ExpValueTextEnabled = expTextEnabled;
                }

                var expTextPos = new Vector2(Configuration.ExpValueTextPositionX, Configuration.ExpValueTextPositionY);
                if (ImGui.DragFloat2("Position (X, Y)", ref expTextPos))
                {
                    Configuration.ExpValueTextPositionX = expTextPos.X;
                    Configuration.ExpValueTextPositionY = expTextPos.Y;
                }

                var expTextSize = Configuration.ExpValueTextSize;
                if (ImGui.InputFloat("Size", ref expTextSize))
                {
                    Configuration.ExpValueTextSize = expTextSize;
                }

                if (ImGui.BeginCombo("Alignment", Enum.GetName((TextAlignment)Configuration.ExpValueTextAlignment)))
                {
                    var alignments = Enum.GetNames(typeof(TextAlignment));
                    for (int i = 0; i < alignments.Length; i++)
                    {
                        if (ImGui.Selectable(alignments[i]))
                        {
                            Configuration.ExpValueTextAlignment = i;
                        }
                    }
                    ImGui.EndCombo();
                }
                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("TT1", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text("Please note that center and right alignments are not perfect and may not hold the same position.");
                    ImGui.End();
                }

                if (ImGui.BeginCombo("Formatting", Configuration.ExpValueTextFormatStyle.GetDescription()))
                {
                    var styles = (NumberFormatStyle[])Enum.GetValues(typeof(NumberFormatStyle));
                    for (int i = 0; i < styles.Length; i++)
                    {
                        if (ImGui.Selectable($"{styles[i].GetDescription()} ({StringFormatting.FormatDigits(12345, (NumberFormatStyle)i)}/{StringFormatting.FormatDigits(9999999, (NumberFormatStyle)i)})"))
                        {
                            Configuration.ExpValueTextFormatStyle = (NumberFormatStyle)i;
                        }
                    }
                    ImGui.EndCombo();
                }

                ImGui.EndGroup();
                ImGui.TreePop();
                //ImGui.Indent(-20);
            }

            ImGui.Separator();


            if (ImGui.TreeNode("Level Text"))
            {
                //ImGui.Indent(20);
                ImGui.BeginGroup();

                var levelTextEnabled = Configuration.LevelEnabled;
                if (ImGui.Checkbox("Enabled", ref levelTextEnabled))
                {
                    Configuration.LevelEnabled = levelTextEnabled;
                }

                var levelTextPos = new Vector2(Configuration.LevelTextX, Configuration.LevelTextY);
                if (ImGui.DragFloat2("Position (X, Y)", ref levelTextPos))
                {
                    Configuration.LevelTextX = levelTextPos.X;
                    Configuration.LevelTextY = levelTextPos.Y;
                }
                
                var levelTextSize = Configuration.LevelTextSize;
                if (ImGui.InputFloat("Size", ref levelTextSize))
                {
                    Configuration.LevelTextSize = levelTextSize;
                }

                if (ImGui.BeginCombo("Alignment", Enum.GetName(Configuration.LevelTextAlignment)))
                {
                    var alignments = Enum.GetNames(typeof(TextAlignment));
                    for (int i = 0; i < alignments.Length; i++)
                    {
                        if (ImGui.Selectable(alignments[i]))
                        {
                            Configuration.LevelTextAlignment = (TextAlignment)i;
                        }
                    }
                    ImGui.EndCombo();
                }
                if (ImGui.IsItemHovered())
                {
                    Vector2 m = ImGui.GetIO().MousePos;
                    ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
                    ImGui.Begin("TT1", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
                    ImGui.Text("Please note that center and right alignments are not perfect and may not hold the same position.");
                    ImGui.End();
                }

                ImGui.EndGroup();
                ImGui.TreePop();
                //ImGui.Indent(-20);
            }

            ImGui.Text("Class Icon");
            ImGui.Separator();

            var classIconEnabled = Configuration.ClassIconEnabled;
            if (ImGui.Checkbox("Class Icon Enabled", ref classIconEnabled))
            {
                Configuration.ClassIconEnabled = classIconEnabled;
            }


            var classIconPos = new Vector2(Configuration.ClassIconX, Configuration.ClassIconY);
            if (ImGui.DragFloat2("Position (X, Y)", ref classIconPos))
            {
                Configuration.ClassIconX = classIconPos.X;
                Configuration.ClassIconY = classIconPos.Y;
            }

            var scale = Configuration.ClassIconScale;
            if (ImGui.InputFloat("Scale", ref scale, 0.025f, 0.1f))
            {
                Configuration.ClassIconScale = scale;
                if (Configuration.ClassIconScale < 0.1f)
                    Configuration.ClassIconScale = 0.1f;
                if (Configuration.ClassIconScale > 3)
                    Configuration.ClassIconScale = 3;
            }

            ImGui.EndTabItem();
        }

        private void PortraitSettings()
        {
            string supportedImages = "Image Files{.png,.jpg,.jpeg,.bmp}";

            if (!ImGui.BeginTabItem("Portrait")) return;

            var portraitPos = new Vector2(Configuration.PortraitX, Configuration.PortraitY);
            if (ImGui.DragFloat2("Position (X, Y)", ref portraitPos))
            {
                Configuration.PortraitX = portraitPos.X;
                Configuration.PortraitY = portraitPos.Y;
            }

            var portraitScale = Configuration.PortraitScale;
            if (ImGui.DragFloat("Scale##Portrait", ref portraitScale, 0.001f, 0, 10f))
            {
                Configuration.PortraitScale = portraitScale;
            }
            if (ImGui.Button("Fit to ring##Portrait")) Portrait.FitToRing();

            var portraitCrop = Configuration.PortraitCrop;
            if (ImGui.Checkbox("Crop the lower half to the ring##Portrait", ref portraitCrop)) Configuration.PortraitCrop = portraitCrop;
            if (portraitCrop)
            {
                var cropStart = Configuration.PortraitCropStart;
                if (ImGui.SliderFloat("Crop starts at##Portrait", ref cropStart, 80f, 200f, "%.0f")) Configuration.PortraitCropStart = cropStart;
            }

            var redWhenDamaged = Configuration.PortraitRedWhenDamaged;
            if (ImGui.Checkbox("Red Color When Damaged##Portrait", ref redWhenDamaged))
            {
                Configuration.PortraitRedWhenDamaged = redWhenDamaged;
            }

            var redWhenDanger = Configuration.PortraitRedWhenDanger;
            if (ImGui.Checkbox("Red Color When Danger Status##Portrait", ref redWhenDanger))
            {
                Configuration.PortraitRedWhenDanger = redWhenDanger;
            }


            ImGui.NewLine();
            ImGui.Text("Portrait image paths");
            ImGui.Separator();
            ImGui.NewLine();
            
            var normalPortraitPath = Configuration.PortraitNormalImage;

            ImGui.Text("Normal Portrait");
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1,0,0,1),FindImageMessage(normalPortraitPath));

            ImGui.InputText("##Normal", ref normalPortraitPath, 512, ImGuiInputTextFlags.ReadOnly);

            ImGui.SameLine();
            if (ImGui.Button("Browse...##NormalPortrait"))
            {
                var startDir = Path.GetDirectoryName(Configuration.PortraitNormalImage);

                void UpdatePath(bool success, List<string> paths)
                {
                    if (success && paths.Count > 0)
                    {
                        Configuration.PortraitNormalImage = paths[0];
                        Portrait.SetPortraitNormal(Configuration.PortraitNormalImage);
                    }
                }

                _dialogManager.OpenFileDialog("Choose an image file for Normal Portrait", supportedImages, UpdatePath, 1, startDir);
            }

            var hurtPortraitPath = Configuration.PortraitHurtImage;
            ImGui.Text("Hurt Portrait");
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1, 0, 0, 1), FindImageMessage(hurtPortraitPath));
            
            ImGui.InputText("##HurtPortrait", ref hurtPortraitPath, 512, ImGuiInputTextFlags.ReadOnly);

            ImGui.SameLine();
            if (ImGui.Button("Browse...##HurtPortrait"))
            {
                var startDir = Path.GetDirectoryName(Configuration.PortraitHurtImage);

                void UpdatePath(bool success, List<string> paths)
                {
                    if (success && paths.Count > 0)
                    {
                        Configuration.PortraitHurtImage = paths[0];
                        Portrait.SetPortraitHurt(Configuration.PortraitHurtImage);
                    }
                }

                _dialogManager.OpenFileDialog("Choose an image file for Hurt Portrait", supportedImages, UpdatePath, 1, startDir);
            }

            var dangerPortraitPath = Configuration.PortraitDangerImage;
            ImGui.Text("Danger Portrait");
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1, 0, 0, 1), FindImageMessage(dangerPortraitPath));

            ImGui.InputText("##Danger", ref dangerPortraitPath, 512, ImGuiInputTextFlags.ReadOnly);

            ImGui.SameLine();
            if (ImGui.Button("Browse...##DangerPortrait"))
            {
                var startDir = Path.GetDirectoryName(Configuration.PortraitDangerImage);

                void UpdatePath(bool success, List<string> paths)
                {
                    if (success && paths.Count > 0)
                    {
                        Configuration.PortraitDangerImage = paths[0];
                        Portrait.SetPortraitDanger(Configuration.PortraitDangerImage);
                    }
                }

                _dialogManager.OpenFileDialog("Choose an image file for Danger Portrait", supportedImages, UpdatePath, 1, startDir);
            }

            var combatPortraitPath = Configuration.PortraitCombatImage;
            ImGui.Text("Combat Portrait");
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1, 0, 0, 1), FindImageMessage(combatPortraitPath));

            ImGui.InputText("##Combat", ref combatPortraitPath, 512, ImGuiInputTextFlags.ReadOnly);

            ImGui.SameLine();
            if (ImGui.Button("Browse...##CombatPortrait"))
            {
                var startDir = Path.GetDirectoryName(Configuration.PortraitCombatImage);

                void UpdatePath(bool success, List<string> paths)
                {
                    if (success && paths.Count > 0)
                    {
                        Configuration.PortraitCombatImage = paths[0];
                        Portrait.SetPortraitCombat(Configuration.PortraitCombatImage);
                    }
                }

                _dialogManager.OpenFileDialog("Choose an image file for Combat Portrait", supportedImages, UpdatePath, 1, startDir);
            }

            ImGui.EndTabItem();
        }

        private void SoundSettings()
        {
            if (!ImGui.BeginTabItem("Sound")) return;

            ImGui.NewLine();
            ImGui.TextColored(new Vector4(1, 0, 0, 1), "This feature has been made in to a new plugin called Audible Character Status.");
            ImGui.NewLine();
            ImGui.EndTabItem();
        }

        private void Tooltip(string message)
        {
            Vector2 m = ImGui.GetIO().MousePos;
            ImGui.SetNextWindowPos(new Vector2(m.X + 20, m.Y + 20));
            ImGui.Begin("KHTT", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar);
            ImGui.Text(message);
            ImGui.End();
        }

        public void DrawSettingsWindow()
        {
            if (!SettingsVisible)
            {
                return;
            }

            ImGui.SetNextWindowSize(new Vector2(600, 500), ImGuiCond.FirstUseEver);
            if (ImGui.Begin("Blitz HUD: Settings", ref settingsVisible,
               ImGuiWindowFlags.NoCollapse))
            {
                ImGui.BeginTabBar("KhTabBar");
                
                GeneralSettings();
                HealthSettings();
                ResourceSettings();
                LimitSettings();
                GilSettings();
                ClockSettings();
                ChatFrameSettings();
                BubbleSettings();
                TrackerSettings();
                CommandSettings();
                HotbarSettings();
                PartySettings();
                MinimapSettings();
                DockSettings();
                ArtSettings();
                ClassSettings();
                PortraitSettings();
                SoundSettings();
                _dialogManager.Draw();

                ImGui.EndTabBar();
                ImGui.Separator();
                if (ImGui.Button("Save"))
                {
                    Configuration.Save();
                }
            }
            ImGui.End();
        }

        /// <summary>
        /// Returns a message depending on if an image is found or not, and if it is not a supported format.
        /// Supported formats are png, jpg, jpeg, and bmp.
        /// </summary>
        /// <param name="path">Path to image</param>
        /// <returns>string</returns>
        private string FindImageMessage(string path)
        {
            if (path.IsNullOrEmpty()) return "";

            var fileFound = File.Exists(path);

            if (!fileFound) return "File not found.";

            string[] supportedImages = { ".png", ".jpg", ".jpeg", ".bmp" };

            var isImage = supportedImages.Any(ext => Path.GetExtension(path) == ext);

            return isImage ? "" : "File is not an image. png, jpg, jpeg, bmp are supported.";
        }
        private FileDialogManager SetupDialogManager()
        {
            var fileManager = new FileDialogManager { AddedWindowFlags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking };

            // Remove Videos and Music.
            fileManager.CustomSideBarItems.Add(("Videos", string.Empty, 0, -1));

            return fileManager;
        }
    }
}
