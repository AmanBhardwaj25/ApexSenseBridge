using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace ApexSenseBridgeTray.Services
{
    // An Xbox 360 pad made by ViGEmBus, as Windows lists it.
    internal sealed class StreamPadNode
    {
        internal string InstanceId;
        // When Windows last saw it arrive.
        internal long Arrival;
    }

    // Which ViGEm pad is a stream's. That cannot be proved: it is one that arrived
    // while the Tray was watching, with the streaming host running.
    internal sealed class StreamPadWatcher
    {
        private readonly Func<IList<StreamPadNode>> list;
        private readonly Func<bool> hostRunning;
        // There before the Tray looked: some other program's, or of unknown origin.
        private readonly HashSet<string> earlier;
        private string chosen;

        internal StreamPadWatcher() : this(WindowsStreamPads.List, HostRunning) { }

        internal StreamPadWatcher(Func<IList<StreamPadNode>> list, Func<bool> hostRunning)
        {
            this.list = list;
            this.hostRunning = hostRunning;
            earlier = new HashSet<string>(list().Select(Key), StringComparer.OrdinalIgnoreCase);
        }

        // The instance id of the stream's pad, or null.
        internal string Current()
        {
            var eligible = list().Where(pad => !earlier.Contains(Key(pad)))
                .OrderByDescending(pad => pad.Arrival).ToList();
            if (eligible.Count == 0 || !hostRunning()) return chosen = null;
            if (!eligible.Any(pad => pad.InstanceId == chosen)) chosen = eligible[0].InstanceId;
            return chosen;
        }

        private static string Key(StreamPadNode pad) { return pad.InstanceId + "|" + pad.Arrival; }

        // Sunshine, and Vibeshine built on it.
        private static bool HostRunning()
        {
            var processes = Process.GetProcessesByName("sunshine");
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }
    }

    // Lists the pads without opening any.
    internal static class WindowsStreamPads
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            internal Guid Format;
            internal uint Id;

            internal PropertyKey(string format, uint id) { Format = new Guid(format); Id = id; }
        }

        private static Guid xusbInterface = new Guid("EC87F1E3-C13B-4100-B5F7-8B84D54260CB");
        private static PropertyKey instanceKey = new PropertyKey("78c34fc8-104a-4aca-9ea4-524d52996e57", 256);
        private static PropertyKey serviceKey = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 6);
        private static PropertyKey arrivalKey = new PropertyKey("83da6326-97a6-4088-9453-a1923f573b29", 102);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string device, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string device, [Out] char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_PropertyW(string path, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);

        internal static IList<StreamPadNode> List()
        {
            var pads = new List<StreamPadNode>();
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref xusbInterface, null, 0) != 0 || length < 2) return pads;
            var buffer = new char[length];
            if (CM_Get_Device_Interface_ListW(ref xusbInterface, null, buffer, length, 0) != 0) return pads;
            foreach (var path in new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var bytes = new byte[1024];
                uint size = (uint)bytes.Length, type, node;
                if (CM_Get_Device_Interface_PropertyW(path, ref instanceKey, out type, bytes, ref size, 0) != 0) continue;
                var instance = Text(bytes, size);
                if (instance.IndexOf("VID_045E&PID_028E", StringComparison.OrdinalIgnoreCase) < 0 ||
                    CM_Locate_DevNodeW(out node, instance, 0) != 0 || !BehindViGEm(node)) continue;
                size = (uint)bytes.Length;
                long arrival = CM_Get_DevNode_PropertyW(node, ref arrivalKey, out type, bytes, ref size, 0) == 0 && size >= 8
                    ? BitConverter.ToInt64(bytes, 0) : 0;
                pads.Add(new StreamPadNode { InstanceId = instance, Arrival = arrival });
            }
            return pads;
        }

        private static bool BehindViGEm(uint node)
        {
            var bytes = new byte[1024];
            for (int depth = 0; depth < 8; depth++)
            {
                uint size = (uint)bytes.Length, type;
                if (CM_Get_DevNode_PropertyW(node, ref serviceKey, out type, bytes, ref size, 0) == 0)
                {
                    var service = Text(bytes, size);
                    if (service.Equals("ViGEmBus", StringComparison.OrdinalIgnoreCase)) return true;
                    if (service.StartsWith("usbip", StringComparison.OrdinalIgnoreCase)) return false;
                }
                if (CM_Get_Parent(out node, node, 0) != 0) break;
            }
            return false;
        }

        private static string Text(byte[] bytes, uint size)
        {
            return System.Text.Encoding.Unicode.GetString(bytes, 0, (int)size).TrimEnd('\0');
        }
    }
}
