using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Draws what the engine says about its radial menu. Made on the UI thread.
    internal sealed class RadialPresenter : IDisposable
    {
        private readonly RemappingCoordinator coordinator;
        private readonly TraySettings settings;
        private readonly Func<uint> appliedType;
        private readonly Action<string> log;
        private readonly RadialOverlayWindow overlay;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private int shown;

        internal RadialPresenter(RemappingCoordinator coordinator, TraySettings settings, Func<uint> appliedType,
            Action<string> log)
        {
            this.coordinator = coordinator;
            this.settings = settings;
            this.appliedType = appliedType;
            this.log = log ?? (message => { });
            overlay = new RadialOverlayWindow(() => coordinator.CurrentMenu != null && coordinator.ChannelReady);
            coordinator.MenuChanged += OnMenuChanged;
            // Only now that a menu can be drawn may the engine open one.
            coordinator.SetOverlayReady(true);
        }

        private void OnMenuChanged()
        {
            dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(Sync));
        }

        private void Sync()
        {
            try
            {
                var state = coordinator.CurrentMenu;
                if (state == null)
                {
                    shown = 0;
                    if (!overlay.IsPreview) overlay.Dismiss();
                    return;
                }
                var type = ControllerTypes.FromValue(appliedType()) ??
                           settings.EffectiveControllerType(state.AppKey);
                var mode = settings.GetModeButton();
                var text = new SetupText(LocalizationManager.Get, type,
                    mode == ControllerTypes.ModeButtonOff ? null : mode);
                bool opened = state.Opened != shown;
                shown = state.Opened;
                overlay.Present(Scene(state.Profile, state.Menu, state.Submenu, state.Highlight, text),
                    state.Menu.Monitor, opened);
            }
            // A menu that cannot be drawn must not stay half on screen.
            catch (Exception error)
            {
                log("radial menu: " + error.Message);
                overlay.Dismiss();
            }
        }

        private static Func<double, double, double, Canvas> Scene(RemapProfile profile, RadialMenu menu,
            int submenu, int highlight, SetupText text)
        {
            return (width, height, scale) => RadialOverlayWindow.Compose(
                RadialFrame.Build(profile, menu, submenu, highlight, text, DataFolder.Root),
                menu.Size, menu.Tint, width, height, scale);
        }

        // The editor's "Show on screen".
        internal bool Preview(RemapProfile profile, RadialMenu menu, SetupText text)
        {
            try { return overlay.Preview(Scene(profile, menu, 0, 1, text), menu.Monitor); }
            catch (Exception error)
            {
                log("radial menu preview: " + error.Message);
                overlay.Dismiss();
                return false;
            }
        }

        public void Dispose()
        {
            coordinator.MenuChanged -= OnMenuChanged;
            coordinator.SetOverlayReady(false);
            overlay.Dismiss();
            overlay.Close();
        }
    }
}
