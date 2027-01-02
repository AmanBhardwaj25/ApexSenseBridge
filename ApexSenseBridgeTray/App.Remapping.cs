using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;

namespace ApexSenseBridgeTray
{
    // Wires remapping to the session, the focused window and the tray icon.
    public partial class App
    {
        private ProfileToolset profiles;
        private RemappingCoordinator remapping;
        private EmergencyStopHotkey stopHotkey;
        private ToolStripMenuItem resumeMenuItem;
        private RadialPresenter radialMenus;
        private ActionRunner actionRunner;

        private void InitializeRemapping()
        {
            profiles = new ProfileToolset(settings);
            profiles.Localize = LocalizationManager.Get;
            profiles.Store.ProblemFound += file => Dispatcher.BeginInvoke(new Action(() =>
                ShowRemapBalloon(LocalizationManager.Format("Loc_RemapProfileCorrupt", file))));

            var platform = new WindowsActionPlatform();
            remapping = new RemappingCoordinator(profiles, settings,
                () => sessionManager.ReadSessionEndpoint(settings),
                endpoint => CreateMappingChannel(endpoint, platform),
                actionRunner = new ActionRunner(platform, ConfirmAction));
            platform.EngineKeys = () => remapping.EngineKeys;
            var desktop = new WindowsAppDesktop();
            actionRunner.Focus = new AppFocus(desktop);
            try { PlayniteShortcut.Offer(settings, profiles, desktop.PlayniteFullscreen); }
            catch (Exception error) { AppLog.WriteLine("tray_remap.log", "Playnite shortcut: " + error.GetType().Name); }
            try
            {
                radialMenus = new RadialPresenter(remapping, settings, () => sessionManager.AppliedControllerType,
                    message => AppLog.WriteLine("tray_remap.log", message));
            }
            // Without an overlay the engine is never told to open menus.
            catch (Exception error) { AppLog.WriteLine("tray_remap.log", "radial menus: " + error.Message); }

            stopHotkey = new EmergencyStopHotkey();
            stopHotkey.Pressed += () => ThreadPool.QueueUserWorkItem(_ => remapping.EmergencyStop());
            remapping.SessionActiveChanged += active => Dispatcher.BeginInvoke(new Action(() =>
                stopHotkey.SetRegistered(active)));
            remapping.StoppedChanged += stopped => Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshResumeMenu();
            }));
            remapping.Notice += (kind, detail) => Dispatcher.BeginInvoke(new Action(() =>
                ShowRemapBalloon(kind == RemapNoticeKind.Stopped ? LocalizationManager.Get("Loc_RemapStopped")
                    : kind == RemapNoticeKind.MenusUnsupported ? LocalizationManager.Get("Loc_Radial_Unsupported")
                    : kind == RemapNoticeKind.ProfileRejected
                        ? LocalizationManager.Format("Loc_RemapProfileRejected", detail)
                        : LocalizationManager.Get(detail == "elevated" ? "Loc_RemapElevated"
                            : detail == "nowindow" ? "Loc_RemapNoWindow"
                            : detail == "notfront" ? "Loc_RemapNotInFront"
                            : detail == "adminfocus" ? "Loc_RemapFocusAdmin" : "Loc_RemapActionFailed"))));

            foregroundTracker.TargetChanged += remapping.SetForeground;
            settings.CustomAppsChanged += () => ThreadPool.QueueUserWorkItem(_ => remapping.Refresh());
            sessionManager.SessionStarted += (game, profile) => ThreadPool.QueueUserWorkItem(_ =>
            {
                remapping.SessionChanged();
                // A game recognised only now gets its own profile.
                foregroundTracker.Refresh();
            });
            sessionManager.SessionStopped += reason => ThreadPool.QueueUserWorkItem(_ => remapping.SessionChanged());
            InitializeKeyboard();
            InitializeMouse();
        }

        private MappingChannel CreateMappingChannel(SessionEndpoint endpoint, IHeldInputReleaser releaser)
        {
            Process engine = null;
            try
            {
                engine = Process.GetProcessById(endpoint.ProcessId);
                // Holding the handle now: the process ID cannot be reused under us.
                var handle = engine.Handle;
            }
            catch (Exception) { engine = null; }
            return new MappingChannel(MappingChannel.PipeName(endpoint.Token), () =>
            {
                try { return engine == null || engine.HasExited; }
                catch (Exception) { return false; }
            }, releaser, message => AppLog.WriteLine("tray_remap.log", message));
        }

        private bool ConfirmAction(TrayAction action)
        {
            var name = !string.IsNullOrWhiteSpace(action.Name) ? action.Name : action.Command ?? action.Type;
            return MessageBox.Show(LocalizationManager.Format("Loc_RemapConfirmBody", name),
                LocalizationManager.Get("Loc_RemapConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No, System.Windows.MessageBoxOptions.DefaultDesktopOnly) == MessageBoxResult.Yes;
        }

        private void ShowRemapBalloon(string message)
        {
            try
            {
                if (notifyIcon != null && settings.EnableNotifications)
                    notifyIcon.ShowBalloonTip(4000, "ApexSenseBridge", message, ToolTipIcon.Warning);
            }
            catch (Exception) { }
        }

        private ToolStripMenuItem BuildResumeMenuItem()
        {
            resumeMenuItem = new ToolStripMenuItem(LocalizationManager.Get("Loc_TrayResumeRemapping"), null,
                (s, e) => ThreadPool.QueueUserWorkItem(_ => ResumeAfterStop()));
            resumeMenuItem.Padding = new System.Windows.Forms.Padding(8, 7, 8, 7);
            resumeMenuItem.Visible = remapping != null && remapping.IsStopped;
            return resumeMenuItem;
        }

        // At exit, after the session stopped.
        private void DisposeRemapping()
        {
            DisposeMouse();
            DisposeKeyboard();
            if (radialMenus != null) radialMenus.Dispose();
            radialMenus = null;
            if (remapping != null) remapping.Dispose();
            if (stopHotkey != null) stopHotkey.Dispose();
        }
    }
}
