using System;
using System.Collections.Generic;
using System.Linq;
using Playnite.SDK;
using Playnite.SDK.Events;

namespace ApexSense.ControllerSetup
{
    public sealed class ControllerSetupOptions
    {
        // Text, so an unknown value from another version does not lose the file.
        public string HoldButton { get; set; }
    }

    public sealed class HoldButtonChoice
    {
        public ControllerInput Button { get; set; }

        public string Label { get; set; }
    }

    public sealed class ControllerSetupSettings : ObservableObject, ISettings
    {
        // Playnite's fullscreen mode binds nothing to the right stick's directions.
        internal const ControllerInput DefaultHoldButton = ControllerInput.RightStickUp;

        private static readonly ControllerInput[] Offered =
        {
            ControllerInput.None,
            ControllerInput.RightStickUp, ControllerInput.RightStickDown,
            ControllerInput.RightStickLeft, ControllerInput.RightStickRight,
            ControllerInput.RightStick, ControllerInput.LeftStick,
            ControllerInput.Back, ControllerInput.Start, ControllerInput.Guide,
            ControllerInput.X, ControllerInput.Y
        };

        private readonly ControllerSetupPlugin plugin;
        private ControllerInput holdButton;
        private ControllerInput edited;

        internal ControllerSetupSettings(ControllerSetupPlugin plugin)
        {
            this.plugin = plugin;
            ControllerSetupOptions saved = null;
            try
            {
                saved = plugin.LoadPluginSettings<ControllerSetupOptions>();
            }
            catch (Exception exception)
            {
                LogManager.GetLogger().Error(exception, "Could not load ApexSense Controller Setup settings.");
            }

            holdButton = edited = Parse(saved?.HoldButton);
            Choices = Offered.Select(button => new HoldButtonChoice
            {
                Button = button,
                Label = plugin.PlayniteApi.Resources.GetString("LOCApexSetupButton" + button)
            }).ToList();
        }

        public List<HoldButtonChoice> Choices { get; private set; }

        // What the running add-on uses.
        public ControllerInput HoldButton { get { return holdButton; } }

        public ControllerInput EditedHoldButton
        {
            get { return edited; }
            set { SetValue(ref edited, value); }
        }

        internal static ControllerInput Parse(string value)
        {
            ControllerInput button;
            return Enum.TryParse(value, out button) && Offered.Contains(button) ? button : DefaultHoldButton;
        }

        public void BeginEdit()
        {
            EditedHoldButton = holdButton;
        }

        public void CancelEdit()
        {
            EditedHoldButton = holdButton;
        }

        public void EndEdit()
        {
            holdButton = edited;
            plugin.SavePluginSettings(new ControllerSetupOptions { HoldButton = holdButton.ToString() });
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            return true;
        }
    }
}
