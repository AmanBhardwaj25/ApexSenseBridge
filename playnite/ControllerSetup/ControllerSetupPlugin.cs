using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;

namespace ApexSense.ControllerSetup
{
    // Thin by design: it reports to the Tray and asks it to show things.
    public sealed class ControllerSetupPlugin : GenericPlugin
    {
        private static readonly ILogger Logger = LogManager.GetLogger();

        private ControllerSetupSession session;
        private ControllerSetupSettings settings;

        public override Guid Id { get; } = Guid.Parse("6b0c1f4e-2d8a-4f57-9a3c-7e51d0b9c842");

        public ControllerSetupPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };
        }

        private ControllerSetupSettings Settings
        {
            get { return settings ?? (settings = new ControllerSetupSettings(this)); }
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            Guard(() =>
            {
                session = new ControllerSetupSession(PlayniteApi, () => Settings.HoldButton,
                    PipeClient.DefaultPipeName(), DataFolder.Resolve());
                session.Start();
            });
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            Guard(() => session?.Dispose());
            session = null;
        }

        public override void Dispose()
        {
            Guard(() => session?.Dispose());
            session = null;
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            Guard(() => session?.LibraryChanged());
        }

        public override void OnGameInstalled(OnGameInstalledEventArgs args)
        {
            Guard(() => session?.LibraryChanged());
        }

        public override void OnGameUninstalled(OnGameUninstalledEventArgs args)
        {
            Guard(() => session?.LibraryChanged());
        }

        public override void OnGameSelected(OnGameSelectedEventArgs args)
        {
            Guard(() => session?.Selected(args.NewValue?.FirstOrDefault()?.Id));
        }

        public override void OnGameStarting(OnGameStartingEventArgs args)
        {
            Guard(() => session?.Starting(args.Game.Id));
        }

        public override void OnGameStarted(OnGameStartedEventArgs args)
        {
            Guard(() => session?.Started(args.Game.Id, args.StartedProcessId));
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            Guard(() => session?.Stopped(args.Game.Id));
        }

        public override void OnGameStartupCancelled(OnGameStartupCancelledEventArgs args)
        {
            Guard(() => session?.Stopped(args.Game.Id));
        }

        // Fullscreen mode raises this one, desktop mode the next one.
        public override void OnControllerButtonStateChanged(OnControllerButtonStateChangedArgs args)
        {
            Guard(() => session?.Button(args.Button, args.State, args.Controller?.InstanceId ?? 0));
        }

        public override void OnDesktopControllerButtonStateChanged(OnControllerButtonStateChangedArgs args)
        {
            Guard(() => session?.Button(args.Button, args.State, args.Controller?.InstanceId ?? 0));
        }

        public override void OnControllerDisconnected(OnControllerDisconnectedArgs args)
        {
            Guard(() => session?.ControllerLost(args.Controller?.InstanceId ?? 0));
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            var games = args?.Games;
            if (games == null || games.Count != 1 || !games[0].IsInstalled)
            {
                return new List<GameMenuItem>();
            }

            var id = games[0].Id;
            return new List<GameMenuItem>
            {
                new GameMenuItem
                {
                    Description = PlayniteApi.Resources.GetString("LOCApexSetupMenuItem"),
                    Action = _ => Guard(() => session?.OpenFromMenu(id))
                }
            };
        }

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return Settings;
        }

        public override UserControl GetSettingsView(bool firstRunSettings)
        {
            return new ControllerSetupSettingsView();
        }

        // Nothing here may ever throw into Playnite.
        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "ApexSense Controller Setup failed.");
            }
        }
    }
}
