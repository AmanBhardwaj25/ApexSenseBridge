using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

// A window to type into with the on-screen keyboard. It shows where the text first
// differs from what was meant, and each key as it arrived with how long it was down.
// It reads only its own window's keys and saves nothing. It also shows Caps Lock as read
// three ways, also while another window is in front.
internal sealed class KeyboardCheck : Form, IMessageFilter
{
    private readonly TextBox expected = Box("The quick brown fox jumps over 13 lazy dogs! `~ player.additem f 100?");
    private readonly TextBox arrived = Box(string.Empty);
    private readonly Label result = new Label { Dock = DockStyle.Top, Height = 44, Font = new Font("Segoe UI", 13) };
    private readonly ListBox keys = new ListBox
    { Dock = DockStyle.Fill, Font = new Font("Consolas", 11), IntegralHeight = false };
    private readonly Label caps = new Label { Dock = DockStyle.Top, Height = 66, Font = new Font("Segoe UI", 11) };
    private readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 250 };
    private readonly Dictionary<int, long> down = new Dictionary<int, long>();
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private int presses, releases;
    private long shortest = long.MaxValue;

    private static TextBox Box(string text)
    {
        return new TextBox
        { Dock = DockStyle.Top, Multiline = true, Height = 70, Font = new Font("Consolas", 14), Text = text };
    }

    private static Label Title(string text)
    {
        return new Label { Dock = DockStyle.Top, Height = 26, Text = text, Font = new Font("Segoe UI", 11) };
    }

    private KeyboardCheck()
    {
        Text = "Keyboard check";
        ClientSize = new Size(900, 680);
        var clear = new Button { Dock = DockStyle.Top, Height = 36, Text = "Start again" };
        clear.Click += (s, e) =>
        {
            arrived.Clear();
            keys.Items.Clear();
            down.Clear();
            presses = releases = 0;
            shortest = long.MaxValue;
            arrived.Focus();
            Compare();
        };
        // Docked controls stack from the last added.
        Controls.Add(keys);
        Controls.Add(clear);
        Controls.Add(caps);
        Controls.Add(result);
        Controls.Add(arrived);
        Controls.Add(Title("Type here (click once, then open the on-screen keyboard):"));
        Controls.Add(expected);
        Controls.Add(Title("Meant to arrive (change it as you like):"));
        arrived.TextChanged += (s, e) => Compare();
        expected.TextChanged += (s, e) => Compare();
        Shown += (s, e) => arrived.Focus();
        Application.AddMessageFilter(this);
        poll.Tick += (s, e) => ShowCapsLock();
        poll.Start();
        ShowCapsLock();
        Compare();
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref ushort input, int inputSize,
        [Out] ushort[] output, int outputSize, out int returned, IntPtr overlapped);

    private static string OnOff(bool on) { return on ? "ON" : "off"; }

    // The same reading as CapsLockState in the Tray's WindowsKeyLayout.cs.
    private void ShowCapsLock()
    {
        var answered = 0;
        var light = false;
        for (var index = 0; index < 8; index++)
        {
            using (var device = CreateFileW(@"\\?\GLOBALROOT\Device\KeyboardClass" + index, 0, 3, IntPtr.Zero,
                3, 0, IntPtr.Zero))
            {
                if (device.IsInvalid) continue;
                ushort unit = 0;
                var output = new ushort[2];
                int returned;
                if (!DeviceIoControl(device, 0x000B0040, ref unit, sizeof(ushort), output, 4, out returned,
                    IntPtr.Zero) || returned != 4) continue;
                answered++;
                light |= (output[1] & 4) != 0;
            }
        }
        var here = (GetKeyState(0x14) & 1) != 0;
        var fresh = false;
        var thread = new Thread(() => fresh = (GetKeyState(0x14) & 1) != 0);
        thread.Start();
        thread.Join();
        caps.Text = "Caps Lock as the on-screen keyboard reads it: " + OnOff(answered > 0 ? light : here) +
            (answered > 0 ? "  (keyboard light, " + answered + " devices)" : "  (no keyboard answers; thread state)") +
            "\nFor comparison: this window's thread " + OnOff(here) + ", a new thread " + OnOff(fresh);
    }

    private void Compare()
    {
        var a = expected.Text;
        var b = arrived.Text;
        var same = 0;
        while (same < a.Length && same < b.Length && a[same] == b[same]) same++;
        string text;
        if (same == a.Length && same == b.Length) text = "Matches: " + same + " characters.";
        else if (same == b.Length) text = same + " of " + a.Length + " so far, all right.";
        else text = "Differs at character " + (same + 1) + ": meant '" +
            (same < a.Length ? a[same].ToString() : "nothing") + "', got '" + b[same] + "'.";
        result.Text = text + "   Keys down " + presses + ", up " + releases +
            (shortest == long.MaxValue ? "" : ", shortest hold " + shortest + " ms");
        result.ForeColor = same == b.Length ? Color.DarkGreen : Color.Firebrick;
    }

    public bool PreFilterMessage(ref Message message)
    {
        const int KeyDown = 0x100, KeyUp = 0x101, SysKeyDown = 0x104, SysKeyUp = 0x105;
        var isDown = message.Msg == KeyDown || message.Msg == SysKeyDown;
        if (!isDown && message.Msg != KeyUp && message.Msg != SysKeyUp) return false;
        if (!arrived.Focused) return false;
        var bits = message.LParam.ToInt64();
        var scan = (int)((bits >> 16) & 0x1FF);
        var now = watch.ElapsedMilliseconds;
        var line = (isDown ? "down " : "up   ") + ((Keys)message.WParam.ToInt32()).ToString().PadRight(14) +
                   " scan " + (scan & 0xFF).ToString("X2") + (scan > 0xFF ? " extended" : "");
        if (isDown)
        {
            presses++;
            down[scan] = now;
        }
        else
        {
            releases++;
            long since;
            if (down.TryGetValue(scan, out since))
            {
                shortest = Math.Min(shortest, now - since);
                line += "   held " + (now - since) + " ms";
                down.Remove(scan);
            }
        }
        keys.Items.Insert(0, line);
        if (keys.Items.Count > 500) keys.Items.RemoveAt(keys.Items.Count - 1);
        BeginInvoke(new Action(Compare));
        return false;
    }

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new KeyboardCheck());
    }
}
