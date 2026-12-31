using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Services;
using System;

namespace ApexSenseBridgeTray
{
    // The Playnite library, the add-on's pipe and the quick settings panel.
    public partial class App
    {
        private PlayniteLibrary playniteLibrary;
        private PlayniteServer playniteServer;
        private QuickPanelHost quickPanel;

        private void InitializePlaynite()
        {
            try
            {
                playniteLibrary = new PlayniteLibrary(DataFolder.Root, settings, gameListService);
                playniteServer = new PlayniteServer(PlayniteServer.DefaultName());
                new PlayniteCoordinator(playniteServer, playniteLibrary, monitorService);
                playniteLibrary.Changed += () =>
                {
                    foregroundTracker.Refresh();
                    remapping.Refresh();
                };
                var model = new GameSettingsModel(settings, profiles, playniteLibrary, gameListService)
                {
                    Sessions = sessionManager,
                    ControllerModel = () => monitorService.ControllerStatus,
                    Recheck = monitorService.ForceCheck,
                    AutomaticMouseChanged = remapping.ApplyAutomaticMouse
                };
                quickPanel = new QuickPanelHost(model, remapping, playniteServer, () =>
                {
                    var target = foregroundTracker.Current;
                    return target != null ? target.Id : remapping.ActiveAppKey;
                });
                playniteServer.OpenRequested += id => Dispatcher.BeginInvoke(new Action(() => OpenQuickPanel(id)));
                actionRunner.OpenControllerSettings = () => Dispatcher.BeginInvoke(new Action(() => OpenQuickPanel(null)));
                playniteLibrary.Start();
                playniteServer.Start();
            }
            // The Tray works without Playnite.
            catch (Exception error) { AppLog.WriteLine("tray_playnite.log", error.ToString()); }
        }

        private void OpenQuickPanel(string playniteId)
        {
            if (monitorService.HasBlockers) return;
            if (CloseKeyboardThen(() => OpenQuickPanel(playniteId))) return;
            try
            {
                if (quickPanel != null) quickPanel.Open(playniteId);
            }
            catch (Exception error) { AppLog.WriteLine("tray_playnite.log", "panel: " + error); }
        }

        // Before remapping goes away.
        private void DisposePlaynite()
        {
            if (quickPanel != null) quickPanel.Dispose();
            quickPanel = null;
            if (playniteServer != null) playniteServer.Dispose();
            playniteServer = null;
            if (playniteLibrary != null) playniteLibrary.Dispose();
            playniteLibrary = null;
        }
    }
}
