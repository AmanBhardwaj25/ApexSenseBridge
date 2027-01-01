using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    internal static class Check
    {
        internal static int Passed;
        internal static int Failed;

        private static readonly object Counting = new object();

        internal static void That(bool condition, string what, string detail = null)
        {
            lock (Counting)
            {
                if (condition) { Passed++; return; }
                Failed++;
                Console.WriteLine("FAIL " + what + (detail == null ? "" : ": " + detail));
            }
        }

        internal static bool Wait(Func<bool> condition, int milliseconds = 3000)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > milliseconds) return false;
                Thread.Sleep(2);
            }
            return true;
        }
    }

    // One test host process. Only processes started here are ever killed.
    internal sealed class Host : IDisposable
    {
        internal readonly string Token = Guid.NewGuid().ToString("N").ToUpperInvariant();
        private readonly Process process;
        private readonly StreamWriter input;
        private readonly List<string> lines = new List<string>();
        private int acknowledged;

        internal Host(string path, string modeButton)
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo(path, Token + " " + modeButton + " \"" +
                    System.Reflection.Assembly.GetExecutingAssembly().Location + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                }
            };
            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;
                lock (lines)
                {
                    if (e.Data == "ACK") acknowledged++;
                    else lines.Add(e.Data);
                }
            };
            StartWithoutPreamble(process);
            input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
            process.BeginOutputReadLine();
            if (!Check.Wait(() => Count("READY") == 1, 5000)) throw new InvalidOperationException("The host did not start.");
        }

        // .NET Framework builds StandardInput from Console.InputEncoding and writes
        // its preamble during Start: with UTF-8 the first command would get a BOM.
        private static void StartWithoutPreamble(Process process)
        {
            lock (Starting) Start(process);
        }

        // Console.InputEncoding is shared by every host started in parallel.
        private static readonly object Starting = new object();

        private static void Start(Process process)
        {
            var previous = Console.InputEncoding;
            if (previous.GetPreamble().Length == 0) { process.Start(); return; }
            Console.InputEncoding = new UTF8Encoding(false);
            try { process.Start(); }
            finally { Console.InputEncoding = previous; }
        }

        internal int Id { get { return process.Id; } }
        internal bool Exited { get { return process.HasExited; } }

        internal void Send(string command)
        {
            int before;
            lock (lines) before = acknowledged;
            int mark = Mark();
            input.WriteLine(command);
            input.Flush();
            if (!Check.Wait(() => { lock (lines) return acknowledged > before; }))
                throw new InvalidOperationException("The host did not take: " + command);
            var bad = Since(mark, "BAD ");
            if (bad.Count > 0)
                throw new InvalidOperationException("The host refused \"" + command + "\": " + string.Join(", ", bad.ToArray()));
        }

        internal void Press(string buttons) { Send("press " + buttons); }
        internal void Release(string buttons) { Send("release " + buttons); }

        internal void Tap(string buttons, int milliseconds = 30)
        {
            Press(buttons);
            Thread.Sleep(milliseconds);
            Release(buttons);
        }

        // Where the output is now; later queries start here.
        internal int Mark() { lock (lines) return lines.Count; }

        internal List<string> Since(int mark, string prefix)
        {
            lock (lines) return lines.Skip(mark).Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        }

        private int Count(string line) { lock (lines) return lines.Count(l => l == line); }

        // The sends, in this order, possibly with others between.
        internal bool Sent(int mark, params string[] expected)
        {
            return Check.Wait(() =>
            {
                int next = 0;
                foreach (var line in Since(mark, "SEND "))
                    if (next < expected.Length && line == "SEND " + expected[next]) next++;
                return next == expected.Length;
            });
        }

        // The newest controller state the virtual pad would have.
        internal State Latest()
        {
            var line = Since(0, "STATE ").LastOrDefault();
            if (line == null) return new State { Lx = 128, Ly = 128, Rx = 128, Ry = 128 };
            var p = line.Split(' ');
            return new State
            {
                Buttons = Convert.ToInt32(p[1], 16), Dpad = Convert.ToInt32(p[2], 16),
                L2 = int.Parse(p[3]), R2 = int.Parse(p[4]), Lx = int.Parse(p[5]), Ly = int.Parse(p[6]),
                Rx = int.Parse(p[7]), Ry = int.Parse(p[8]), Gyro = int.Parse(p[9])
            };
        }

        internal void Kill()
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit(5000);
        }

        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    input.WriteLine("quit");
                    input.Close();
                    if (!process.WaitForExit(3000)) Kill();
                }
            }
            catch (Exception) { Kill(); }
            process.Dispose();
        }
    }

    internal struct State
    {
        internal int Buttons, Dpad, L2, R2, Lx, Ly, Rx, Ry, Gyro;
    }

    internal sealed class FakeReleaser : IHeldInputReleaser
    {
        private readonly List<string> released = new List<string>();
        public void Release(HeldInput input) { lock (released) released.Add(input.Token); }
        internal List<string> Released { get { lock (released) return released.ToList(); } }
    }

    internal sealed class FakePlatform : IActionPlatform
    {
        private readonly List<string> calls = new List<string>();
        internal List<string> Calls { get { lock (calls) return calls.ToList(); } }
        private void Record(string call) { lock (calls) calls.Add(call); }

        public bool IsElevated { get { return false; } }
        public bool FileExists(string path) { return true; }
        public string FindPython() { return @"C:\fake\python.exe"; }
        public string SystemDirectory { get { return @"C:\fake"; } }
        public void Start(ProgramStart start) { Record("start " + start.FileName); }
        public bool TryFocus(string executablePath) { return false; }
        public void OpenUrl(string url) { Record("url " + url); }
        public void TapKeys(params ushort[] virtualKeys)
        {
            Record("keys " + string.Join("+", virtualKeys.Select(k => k.ToString("X2")).ToArray()));
        }
        public void Lock() { Record("lock"); }
        public void Suspend(bool hibernate) { Record("suspend"); }
        public void LogOff() { Record("logoff"); }
        public void CloseForegroundWindow() { Record("close"); }
    }

    // The Tray's channel alone, one profile at a time.
    internal sealed class Client : IDisposable
    {
        internal readonly MappingChannel Channel;
        internal readonly FakeReleaser Releaser = new FakeReleaser();
        private readonly AutoResetEvent replied = new AutoResetEvent(false);
        private readonly List<string> runs = new List<string>();
        private uint revision;
        private uint repliedRevision;
        private bool accepted;
        internal string Error;

        internal Client(Host host)
        {
            Channel = new MappingChannel(MappingChannel.PipeName(host.Token), () => host.Exited, Releaser);
            Channel.ProfileAccepted += rev => { repliedRevision = rev; accepted = true; replied.Set(); };
            Channel.ProfileRejected += (rev, line, text) =>
            {
                repliedRevision = rev; accepted = false; Error = "line " + line + " " + text; replied.Set();
            };
            Channel.RunRequested += (id, rev) => { lock (runs) runs.Add(id + " " + rev); };
            Channel.Start();
            if (!Check.Wait(() => Channel.IsReady, 5000)) throw new InvalidOperationException("No handshake.");
        }

        internal uint Revision { get { return revision; } }
        internal List<string> Runs { get { lock (runs) return runs.ToList(); } }

        internal bool Accepts(IList<string> lines)
        {
            Error = null;
            if (!Channel.SendProfile(++revision, lines)) throw new InvalidOperationException("Profile not sent.");
            if (!replied.WaitOne(3000) || repliedRevision != revision)
                throw new InvalidOperationException("No reply for revision " + revision);
            return accepted;
        }

        public void Dispose() { Channel.Dispose(); replied.Dispose(); }
    }
}
