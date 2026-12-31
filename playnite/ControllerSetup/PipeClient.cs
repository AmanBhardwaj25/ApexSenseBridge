using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Playnite.SDK;

namespace ApexSense.ControllerSetup
{
    // One background thread owns the pipe. Callers only queue, so they never wait on the Tray.
    internal sealed class PipeClient : IDisposable
    {
        internal const int MaxLine = 64 * 1024;
        private const int SelectionIntervalMs = 200;
        private const int MaxQueued = 100;
        private const int ConnectMs = 100;
        private const int WriteMs = 2000;

        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly string name;
        private readonly int retryMs;
        private readonly object sync = new object();
        private readonly Queue<object> outbound = new Queue<object>();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Stopwatch sinceSelection = new Stopwatch();
        private Guid? selection;
        private bool selectionPending;
        private Guid? openRequest;
        private volatile bool connected;
        private volatile bool stopping;
        private Thread thread;

        // All four are raised on the pipe thread.
        public Func<IEnumerable<object>> Connected;
        public Action Disconnected;
        public Action<IDictionary<string, object>> MessageReceived;
        public Action OpenFailed;

        public PipeClient(string name, int retryMs)
        {
            this.name = name;
            this.retryMs = retryMs;
        }

        public bool IsConnected { get { return connected; } }

        public static string DefaultPipeName()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                return PipeNameFor(identity.User.Value);
            }
        }

        internal static string PipeNameFor(string sid)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sid));
                return "ApexSenseBridge.Playnite." + string.Concat(hash.Take(8).Select(b => b.ToString("x2")));
            }
        }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "ApexSense pipe" };
            thread.Start();
        }

        // Dropped when the Tray is away: the state that matters is sent again on connect.
        public void Send(object message)
        {
            lock (sync)
            {
                if (!connected || outbound.Count >= MaxQueued)
                {
                    return;
                }

                outbound.Enqueue(message);
            }

            wake.Set();
        }

        public void Select(Guid? id)
        {
            lock (sync)
            {
                selection = id;
                selectionPending = connected;
            }

            wake.Set();
        }

        // Tries to connect at once, and reports if that fails.
        public void Open(Guid id)
        {
            lock (sync)
            {
                openRequest = id;
            }

            wake.Set();
        }

        public void Dispose()
        {
            if (stopping)
            {
                return;
            }

            stopping = true;
            wake.Set();
            thread?.Join(500);
        }

        private void Run()
        {
            while (!stopping)
            {
                NamedPipeClientStream pipe = null;
                try
                {
                    pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
                        TokenImpersonationLevel.Identification);
                    pipe.Connect(ConnectMs);
                    Serve(pipe);
                }
                catch (Exception)
                {
                    // No Tray, or it went away.
                }
                finally
                {
                    var wasConnected = connected;
                    lock (sync)
                    {
                        connected = false;
                        outbound.Clear();
                        selectionPending = false;
                    }

                    try
                    {
                        pipe?.Dispose();
                    }
                    catch (Exception)
                    {
                    }

                    if (wasConnected)
                    {
                        Raise(Disconnected);
                    }
                }

                bool failed;
                lock (sync)
                {
                    failed = openRequest.HasValue && !stopping;
                    openRequest = null;
                }

                if (failed)
                {
                    Raise(OpenFailed);
                }

                if (!stopping)
                {
                    wake.WaitOne(retryMs);
                }
            }
        }

        private void Serve(NamedPipeClientStream pipe)
        {
            lock (sync)
            {
                connected = true;
            }

            // The replay includes the selection.
            foreach (var message in Connected?.Invoke() ?? Enumerable.Empty<object>())
            {
                Write(pipe, message);
            }

            var buffer = new byte[4096];
            var line = new MemoryStream();
            var read = BeginRead(pipe, buffer);
            while (true)
            {
                var wait = retryMs;
                while (true)
                {
                    object next = null;
                    Guid? open = null;
                    lock (sync)
                    {
                        if (outbound.Count > 0)
                        {
                            next = outbound.Dequeue();
                        }
                        else if (openRequest.HasValue)
                        {
                            open = openRequest;
                        }
                        else if (selectionPending)
                        {
                            var left = sinceSelection.IsRunning
                                ? SelectionIntervalMs - (int)sinceSelection.ElapsedMilliseconds : 0;
                            if (left > 0)
                            {
                                wait = left;
                            }
                            else
                            {
                                next = Messages.Selected(selection);
                                selectionPending = false;
                                sinceSelection.Restart();
                            }
                        }
                    }

                    if (open.HasValue)
                    {
                        Write(pipe, Messages.Game("open", open.Value));
                        lock (sync)
                        {
                            if (openRequest == open)
                            {
                                openRequest = null;
                            }
                        }

                        continue;
                    }

                    if (next == null)
                    {
                        break;
                    }

                    Write(pipe, next);
                }

                if (stopping)
                {
                    Write(pipe, Messages.Bye());
                    return;
                }

                WaitHandle.WaitAny(new[] { ((IAsyncResult)read).AsyncWaitHandle, wake }, wait);
                if (!read.IsCompleted)
                {
                    continue;
                }

                var count = read.Result;
                if (count == 0)
                {
                    return;
                }

                for (var i = 0; i < count; i++)
                {
                    if (buffer[i] == (byte)'\n')
                    {
                        Deliver(Utf8.GetString(line.ToArray()));
                        line.SetLength(0);
                    }
                    else if (line.Length >= MaxLine)
                    {
                        return;
                    }
                    else
                    {
                        line.WriteByte(buffer[i]);
                    }
                }

                read = BeginRead(pipe, buffer);
            }
        }

        private static Task<int> BeginRead(Stream pipe, byte[] buffer)
        {
            var read = pipe.ReadAsync(buffer, 0, buffer.Length);
            read.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return read;
        }

        private static void Write(Stream pipe, object message)
        {
            var bytes = Utf8.GetBytes(new JavaScriptSerializer().Serialize(message) + "\n");
            var write = pipe.WriteAsync(bytes, 0, bytes.Length);
            if (!write.Wait(WriteMs))
            {
                write.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw new IOException("The Tray stopped reading.");
            }
        }

        private void Deliver(string text)
        {
            try
            {
                var message = new JavaScriptSerializer().DeserializeObject(text) as IDictionary<string, object>;
                if (message != null)
                {
                    MessageReceived?.Invoke(message);
                }
            }
            catch (Exception exception)
            {
                // A bad line is ignored; the connection stays.
                LogManager.GetLogger().Debug("Ignored a message from the Tray: " + exception.Message);
            }
        }

        private static void Raise(Action action)
        {
            try
            {
                action?.Invoke();
            }
            catch (Exception exception)
            {
                LogManager.GetLogger().Error(exception, "ApexSense pipe callback failed.");
            }
        }
    }
}
