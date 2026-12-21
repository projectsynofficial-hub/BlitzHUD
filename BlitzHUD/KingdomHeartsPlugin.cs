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
            IPartyList partyList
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

            Timer = Stopwatch.StartNew();

            TemplateLocation = Path.GetDirectoryName(pluginInterface.AssemblyLocation.FullName!) ?? "";

            var configuration = Pi.GetPluginConfig() as Settings ?? new Settings();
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

            Cm.AddHandler(RollCommand, new CommandInfo(OnRollCommand)
            {
                HelpMessage = "Roll dice into your current chat channel, e.g. /roll 1d20+5 Perception or /roll 2d6+1d4-1."
            });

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
            Cm.RemoveHandler(RollCommand);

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
            Ui.OnUpdate();
        }

        private void ToggleMainVisibility()
        {
            Ui.Configuration.Enabled = !Ui.Configuration.Enabled;
        }

        private const string RollCommand = "/roll";

        /// <summary>/roll 1d20+5 Perception: rolls and posts "[Roll] 1d20+5 (Perception): [14] +5 = 19" to your current channel.</summary>
        private void OnRollCommand(string command, string args)
        {
            var line = UIElements.Bubbles.Dice.Make(args, out var error);
            if (line == null) { Chat.PrintError("Roll: " + error); return; }
            Fw.RunOnTick(() =>
            {
                try { global::ChatTwo.GameFunctions.ChatBox.SendMessage(line); }
                catch (System.Exception e) { Chat.PrintError("Roll: couldn't send it (" + e.Message + ")"); }
            });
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
