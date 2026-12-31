using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace ControllerSetupTests
{
    // Answers any Playnite interface by member name; everything else returns the default.
    internal sealed class Fake<T> : RealProxy
    {
        public readonly Dictionary<string, Func<object[], object>> Members = new Dictionary<string, Func<object[], object>>();

        public Fake() : base(typeof(T))
        {
        }

        public T Object { get { return (T)GetTransparentProxy(); } }

        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            var method = (System.Reflection.MethodInfo)call.MethodBase;
            object result = null;
            try
            {
                Func<object[], object> member;
                if (Members.TryGetValue(method.Name, out member))
                {
                    result = member(call.Args);
                }
                else if (method.ReturnType.IsValueType && method.ReturnType != typeof(void))
                {
                    result = Activator.CreateInstance(method.ReturnType);
                }
            }
            catch (Exception exception)
            {
                return new ReturnMessage(exception, call);
            }

            return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
        }
    }

    // Stands for Playnite's UI thread.
    internal sealed class UiThread : IDisposable
    {
        private readonly Thread thread;

        public Dispatcher Dispatcher { get; private set; }

        public UiThread()
        {
            var ready = new ManualResetEvent(false);
            thread = new Thread(() =>
            {
                Dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne();
        }

        public void Run(Action action)
        {
            Dispatcher.Invoke(action);
        }

        // Lets queued work finish.
        public void Drain()
        {
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Dispose()
        {
            Dispatcher.InvokeShutdown();
            thread.Join(2000);
        }
    }

    internal sealed class FakePlaynite
    {
        public readonly UiThread Ui = new UiThread();
        public readonly List<Game> Games = new List<Game>();
        public readonly List<Game> Selected = new List<Game>();
        public readonly List<NotificationMessage> Notifications = new List<NotificationMessage>();
        public readonly Dictionary<Guid, string> Sources = new Dictionary<Guid, string>();
        public string FilesFolder;
        public string ApplicationPath = @"C:\Playnite";
        public ApplicationMode Mode = ApplicationMode.Fullscreen;
        public int ReadsOffUiThread;
        public readonly IPlayniteAPI Api;

        public FakePlaynite()
        {
            var api = new Fake<IPlayniteAPI>();
            var database = new Fake<IGameDatabaseAPI>();
            var games = new Fake<IItemCollection<Game>>();
            var sources = new Fake<IItemCollection<GameSource>>();
            var view = new Fake<IMainViewAPI>();
            var paths = new Fake<IPlaynitePathsAPI>();
            var info = new Fake<IPlayniteInfoAPI>();
            var resources = new Fake<IResourceProvider>();
            var notifications = new Fake<INotificationsAPI>();

            games.Members["GetEnumerator"] = _ =>
            {
                CheckThread();
                return Games.GetEnumerator();
            };
            games.Members["Get"] = a =>
            {
                CheckThread();
                return Games.FirstOrDefault(g => g.Id == (Guid)a[0]);
            };
            sources.Members["Get"] = a =>
            {
                string name;
                return Sources.TryGetValue((Guid)a[0], out name) ? new GameSource(name) : null;
            };
            database.Members["get_Games"] = _ => games.Object;
            database.Members["get_Sources"] = _ => sources.Object;
            database.Members["GetFullFilePath"] = a => FilesFolder + "\\" + (string)a[0];
            view.Members["get_UIDispatcher"] = _ => Ui.Dispatcher;
            view.Members["get_SelectedGames"] = _ => Selected.ToList();
            paths.Members["get_ApplicationPath"] = _ => ApplicationPath;
            paths.Members["get_ExtensionsDataPath"] = _ => Path.Combine(FilesFolder ?? Path.GetTempPath(), "ExtensionsData");
            info.Members["get_Mode"] = _ => Mode;
            info.Members["get_ApplicationVersion"] = _ => new Version(10, 56, 0, 0);
            resources.Members["GetString"] = a => (string)a[0];
            notifications.Members["Add"] = a =>
            {
                lock (Notifications) Notifications.Add((NotificationMessage)a[0]);
                return null;
            };
            notifications.Members["Remove"] = a =>
            {
                lock (Notifications) Notifications.RemoveAll(n => n.Id == (string)a[0]);
                return null;
            };
            api.Members["get_Database"] = _ => database.Object;
            api.Members["get_MainView"] = _ => view.Object;
            api.Members["get_Paths"] = _ => paths.Object;
            api.Members["get_ApplicationInfo"] = _ => info.Object;
            api.Members["get_Resources"] = _ => resources.Object;
            api.Members["get_Notifications"] = _ => notifications.Object;
            api.Members["ExpandGameVariables"] = a =>
            {
                var game = (Game)a[0];
                Func<string, string> expand = text => text?.Replace("{InstallDir}", game.InstallDirectory)
                    .Replace("{PlayniteDir}", ApplicationPath);
                var action = a[1] as GameAction;
                if (action == null)
                {
                    return expand((string)a[1]);
                }

                return new GameAction
                {
                    Type = action.Type, Path = expand(action.Path), WorkingDir = expand(action.WorkingDir),
                    IsPlayAction = action.IsPlayAction
                };
            };
            Api = api.Object;
        }

        private void CheckThread()
        {
            if (!Ui.Dispatcher.CheckAccess())
            {
                Interlocked.Increment(ref ReadsOffUiThread);
            }
        }
    }

    // The Tray's side of the pipe.
    internal sealed class FakeTray : IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly List<byte> pending = new List<byte>();
        private readonly byte[] buffer = new byte[4096];
        private System.Threading.Tasks.Task<int> read;

        public FakeTray(string name)
        {
            pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096);
        }

        public bool Accept(int timeoutMs = 3000)
        {
            var wait = pipe.WaitForConnectionAsync();
            return wait.Wait(timeoutMs);
        }

        // The next line, or null after the timeout or when the client has gone.
        public IDictionary<string, object> Read(int timeoutMs = 2000)
        {
            var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                var newline = pending.IndexOf((byte)'\n');
                if (newline >= 0)
                {
                    var text = Encoding.UTF8.GetString(pending.GetRange(0, newline).ToArray());
                    pending.RemoveRange(0, newline + 1);
                    return (IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                }

                if (read == null)
                {
                    read = pipe.ReadAsync(buffer, 0, buffer.Length);
                }

                var left = (int)(end - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0 || !read.Wait(left))
                {
                    return null;
                }

                var count = read.Result;
                read = null;
                if (count == 0)
                {
                    return null;
                }

                pending.AddRange(buffer.Take(count));
            }
        }

        public void Send(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            pipe.WriteAsync(bytes, 0, bytes.Length).Wait(2000);
        }

        public void Dispose()
        {
            pipe.Dispose();
        }
    }
}
