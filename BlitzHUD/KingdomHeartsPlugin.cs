using System.Collections.Generic;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using KingdomHeartsPlugin.Configuration;
using KingdomHeartsPlugin.UIElements.Experience;
using Lumina.Excel.Sheets;
using Dalamud.Plugin.Services;

namespace KingdomHeartsPlugin
{
    public sealed class KingdomHeartsPlugin : IDalamudPlugin
    {
        public string Name => "Blitz HUD (FFXIV UI Overhaul)";

        private const string SettingsCommand = "/blitzhudconfig";
        private const string ToggleCommand = "/blitzhud";

        public static string TemplateLocation = "";

        public KingdomHeartsPlugin(
            IDalamudPluginInterface pluginInterface,
            IFramework framework,
            ICommandManager commandManager,
            IClientState clientState,
            IGameGui gameGui,
            IDataManager dataManager,
            ITextureProvider textureProvider,
            IPluginLog pluginLog,
            IObjectTable objectTable,
            IChatGui chatGui,
            ICondition condition,
            ITargetManager targetManager,
            IAddonLifecycle addonLifecycle,
            IPartyList partyList,
            IGameConfig gameConfig
            )
        {
            Pi = pluginInterface;
            Fw = framework;
            Cm = commandManager;
            Cs = clientState;
            Gui = gameGui;
            Dm = dataManager;
            Tp = textureProvider;
            Pl = pluginLog;
            Ot = objectTable;
            Chat = chatGui;
            Cond = condition;
            Tm = targetManager;
            Lc = addonLifecycle;
            Party = partyList;
            Gc = gameConfig;

            Timer = Stopwatch.StartNew();

            TemplateLocation = Path.GetDirectoryName(pluginInterface.AssemblyLocation.FullName!) ?? "";

            var configuration = Pi.GetPluginConfig() as Settings ?? new Settings();
            // the FFX map is only the default for new installs: settings saved before the map had styles keep the look they had
            try { if (Pi.ConfigFile.Exists && !File.ReadAllText(Pi.ConfigFile.FullName).Contains("\"MinimapStyle\"")) configuration.MinimapStyle = 2; }
            catch (System.Exception e) { Pl.Warning(e, "Couldn't check the saved map style"); }
            configuration.Initialize(Pi);

            Ui = new PluginUI(configuration);
            Ui.StartTargetHud();   // command menu, target gauge, lock-on (needs Ui to exist first)

            Portrait.SetAllPortraits();

            Fw.Update += OnUpdate;


            Cm.AddHandler(SettingsCommand, new CommandInfo(OnSettingsCommand)
            {
                HelpMessage = "Opens configuration for Blitz HUD."
            });

            Cm.AddHandler(ToggleCommand, new CommandInfo(OnToggleCommand)
            {
                HelpMessage = "Toggles the Blitz HUD."
            });

            TakeRoll();

            Pi.UiBuilder.Draw += DrawUi;
            Pi.UiBuilder.OpenMainUi += ToggleMainVisibility;
            Pi.UiBuilder.OpenConfigUi += DrawConfigUi;
            Cs.TerritoryChanged += OnTerritoryChange;

            // Blitz Chat (built-in fork of Chat 2)
            if (configuration.NovaChatEnabled)
            {
                try { NovaChat = pluginInterface.Create<global::ChatTwo.Plugin>(); }
                catch (Exception e) { Pl.Error(e, "Blitz Chat failed to start"); }
            }
        }

        public static global::ChatTwo.Plugin? NovaChat { get; private set; }

        public void Dispose()
        {
            try { NovaChat?.Dispose(); } catch (Exception e) { Pl.Error(e, "Blitz Chat failed to stop cleanly"); }
            NovaChat = null;
            Ui?.Dispose();

            Cm.RemoveHandler(SettingsCommand);
            Cm.RemoveHandler(ToggleCommand);
            if (_rollOurs) Cm.RemoveHandler(RollCommand);

            Fw.Update -= OnUpdate;

            Pi.UiBuilder.Draw -= DrawUi;
            Pi.UiBuilder.OpenMainUi -= ToggleMainVisibility;
            Pi.UiBuilder.OpenConfigUi -= DrawConfigUi;
            Cs.TerritoryChanged -= OnTerritoryChange;

            Timer = null;
        }

        private void OnUpdate(IFramework framework)
        {
            if (Timer is null) return;

            UiSpeed = Timer.ElapsedMilliseconds / 1000f;
            Timer.Restart();
            if (!_rollOurs && Environment.TickCount64 >= _rollCheck) TakeRoll();
            Ui.OnUpdate();
        }

        private void ToggleMainVisibility()
        {
            Ui.Configuration.Enabled = !Ui.Configuration.Enabled;
        }

        private const string RollCommand = "/roll";
        private bool _rollOurs;
        private long _rollCheck = Environment.TickCount64 + 2000;

        /// <summary>
        /// Takes /roll if nobody has it. Commsphere has the same /roll (same dice, same chat line), so whichever
        /// plugin got there first keeps it, and this one picks it up if the other is turned off.
        /// </summary>
        private void TakeRoll()
        {
            _rollCheck = Environment.TickCount64 + 2000;
            if (Cm.Commands.ContainsKey(RollCommand)) return;
            _rollOurs = Cm.AddHandler(RollCommand, new CommandInfo(OnRollCommand)
            {
                HelpMessage = "Roll dice into your current chat channel, e.g. /roll 1d20+5 Perception or /roll 2d6+1d4-1. With Commsphere, your profile's stats too: /roll Agility."
            });
        }

        /// <summary>/roll 1d20+5 Perception: rolls and posts "[Roll] 1d20+5 (Perception): [14] +5 = 19" to your current channel.</summary>
        private void OnRollCommand(string command, string args)
        {
            args = AskCommsphere(args);
            if (args.StartsWith('!')) { Chat.PrintError("Roll: " + args[1..]); return; }
            var line = UIElements.Bubbles.Dice.Make(args, out var error);
            if (line == null) { Chat.PrintError("Roll: " + error); return; }
            Fw.RunOnTick(() =>
            {
                try { global::ChatTwo.GameFunctions.ChatBox.SendMessage(line); }
                catch (System.Exception e) { Chat.PrintError("Roll: couldn't send it (" + e.Message + ")"); }
            });
        }

        /// <summary>
        /// "/roll Agility": stats live on the Commsphere profile, so ask it what to roll ("1d20+5 Perception").
        /// Without Commsphere, or with ordinary dice, the text comes back as typed. "!..." is why it can't.
        /// </summary>
        private static string AskCommsphere(string args)
        {
            try { return Pi.GetIpcSubscriber<string, string>("Commsphere.RollText").InvokeFunc(args) ?? args; }
            catch { return args; }
        }

        private void OnSettingsCommand(string command, string args)
        {
            DrawConfigUi();
        }
        private void OnToggleCommand(string command, string args)
        {
            Ui.Configuration.Enabled = !Ui.Configuration.Enabled;
            Ui.Configuration.Save();
        }

        private void OnTerritoryChange(uint e)
        {
            IsInPvp = GetTerritoryPvP(e);
        }

        private void DrawUi()
        {
            Ui.Draw();
        }

        private void DrawConfigUi()
        {
            Ui.SettingsVisible = true;
        }

        private bool GetTerritoryPvP(uint territoryType)
        {
            try
            {
                var territory = Dm.GetExcelSheet<TerritoryType>().GetRow(territoryType);
                return territory.IsPvpZone;
            }
            catch (KeyNotFoundException)
            {
                Pl.Warning("Could not get territory for current zone");
                return false;
            }
        }
        public static CultureInfo GetCulture()
        {
            try
            {
                return CultureInfo.GetCultureInfo(Ui.Configuration.TextFormatCulture);
            }
            catch
            {
                return CultureInfo.GetCultureInfo("en-US");
            }
        }

        public static IDalamudPluginInterface Pi { get; private set; } = null!;
        public static IFramework Fw { get; private set; } = null!;
        public static ICommandManager Cm { get; private set; } = null!;
        public static IClientState Cs { get; private set; } = null!;
        public static IGameGui Gui { get; private set; } = null!;
        public static IDataManager Dm { get; private set; } = null!;
        public static IGameConfig Gc { get; private set; } = null!;   // the game's own settings
        public static IPluginLog Pl { get; private set; } = null!;
        public static ITextureProvider Tp { get; private set; } = null!;
        public static IObjectTable Ot { get; private set; } = null!;
        public static IChatGui Chat { get; private set; } = null!;
        public static ICondition Cond { get; private set; } = null!;
        public static ITargetManager Tm { get; private set; } = null!;
        public static IAddonLifecycle Lc { get; private set; } = null!;
        public static IPartyList Party { get; private set; } = null!;
        public static PluginUI Ui { get; private set; } = null!;

        public static Stopwatch? Timer { get; private set; }
        public static float UiSpeed { get; set; }
        public static bool IsInPvp { get; private set; }

    }
}
