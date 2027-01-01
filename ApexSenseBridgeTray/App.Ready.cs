using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Services;
using Microsoft.Win32;
using System;
using System.Threading;
using System.Windows;
using System.Windows.Forms;

namespace ApexSenseBridgeTray
{
    // Keeps the controller ready without a game, and stands back for blocked games.
    public partial class App
    {
        private ReadyKeeper keeper;
        private ControllerPresence presence;
        private StreamPadWatcher streamPads;

        private void InitializeReady()
        {
            StartWithWindows.Current = new StartWithWindows(new RegistryStartupStore(),
                System.Reflection.Assembly.GetExecutingAssembly().Location);
            presence = new ControllerPresence();
            // Made at once: pads already there are not taken for a stream's.
            streamPads = new StreamPadWatcher();
            keeper = new ReadyKeeper(settings, sessionManager,
                () => presence.Present(settings.SelectedControllerKey), LocalizationManager.Get("Loc_Ready_Title"))
            {
                Blocked = () => monitorService.HasBlockers,
                DetectionReady = () => monitorService.FirstSweepDone,
                StreamPad = streamPads.Current
            };
            keeper.StreamExposed += () => Dispatcher.BeginInvoke(new Action(() =>
                ShowRemapBalloon(LocalizationManager.Get("Loc_Deck_Visible"))));
            keeper.Paused += reason => Dispatcher.BeginInvoke(new Action(() => ShowRemapBalloon(
                LocalizationManager.Format("Loc_Ready_Failed", SessionErrorMessage.Localize(reason)))));
            monitorService.BlockedChanged += active => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!active) return;
                // Nothing of ours stays on screen over a blocked game.
                if (quickPanel != null) quickPanel.Close();
                if (keyboard != null) keyboard.Close();
            }));
            KeptSession.Pause = keeper.Suspend;
            remapping.KeepStop = () => settings.KeepsControllerReady && !sessionManager.HeldByEmergencyStop;
            remapping.StoppedChanged += stopped =>
            {
                if (stopped && settings.KeepsControllerReady)
                    ThreadPool.QueueUserWorkItem(_ => sessionManager.HoldForEmergencyStop());
            };
            sessionManager.StateChanged += () => Dispatcher.BeginInvoke(new Action(RefreshResumeMenu));
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            keeper.Start();
        }

        private System.Windows.Forms.ToolStripMenuItem BuildSteamDeckMenuItem()
        {
            var item = new System.Windows.Forms.ToolStripMenuItem(LocalizationManager.Get("Loc_Deck_Menu"))
            { Checked = settings.SteamDeckSupport, Padding = new System.Windows.Forms.Padding(8, 7, 8, 7) };
            item.Click += (s, e) =>
            {
                settings.SteamDeckSupport = !settings.SteamDeckSupport;
                item.Checked = settings.SteamDeckSupport;
                settings.Save();
            };
            return item;
        }

        private void RefreshResumeMenu()
        {
            if (resumeMenuItem != null)
                resumeMenuItem.Visible = remapping != null && remapping.IsStopped || sessionManager.HeldByEmergencyStop;
        }

        private void ResumeAfterStop()
        {
            if (sessionManager.HeldByEmergencyStop)
            {
                sessionManager.ReleaseHold();
                keeper.Reset();
                monitorService.RetryPausedStarts();
            }
            else remapping.Resume();
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode != PowerModes.Resume) return;
            keeper.Reset();
            monitorService.RetryPausedStarts();
        }

        // Before the last session is stopped, so that none starts behind it.
        private void DisposeReady()
        {
            if (keeper == null) return;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            keeper.Dispose();
            keeper = null;
        }
    }
}
