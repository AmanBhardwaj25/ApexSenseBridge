using System;
using System.Collections.Generic;

namespace ApexSense.ControllerSetup
{
    internal static class Messages
    {
        public const int ProtocolVersion = 1;

        public static object Hello(bool fullscreen)
        {
            return new Dictionary<string, object>
            {
                { "type", "hello" }, { "version", ProtocolVersion }, { "mode", fullscreen ? "fullscreen" : "desktop" }
            };
        }

        public static object Game(string type, Guid id)
        {
            return new Dictionary<string, object> { { "type", type }, { "id", id.ToString() } };
        }

        // Asks the Tray to say when the bridge is ready for the game.
        public static object StartingWithReply(Guid id)
        {
            return new Dictionary<string, object> { { "type", "starting" }, { "id", id.ToString() }, { "reply", true } };
        }

        public static object Started(Guid id, int processId)
        {
            return new Dictionary<string, object>
            {
                { "type", "started" }, { "id", id.ToString() }, { "processId", processId }
            };
        }

        public static object Selected(Guid? id)
        {
            return new Dictionary<string, object> { { "type", "selected" }, { "id", id?.ToString() } };
        }

        public static object Pad(string button, bool down)
        {
            return new Dictionary<string, object> { { "type", "pad" }, { "button", button }, { "down", down } };
        }

        public static object Bye()
        {
            return new Dictionary<string, object> { { "type", "bye" } };
        }
    }
}
