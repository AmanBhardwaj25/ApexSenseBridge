using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ApexSenseBridgeTray.InteropTests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length != 1 && args.Length != 3)
            {
                Console.WriteLine("usage: <mapping interop host exe> [<host without menus> <host without switcher>]");
                return 2;
            }
            // Never the real settings or profiles.
            var data = Environment.GetEnvironmentVariable("APEXSENSEBRIDGE_DATA_DIR");
            if (string.IsNullOrEmpty(data) || Common.DataFolder.Root.IndexOf("TrayTest", StringComparison.Ordinal) < 0)
            {
                Console.WriteLine("Run scripts/test-mapping-interop.ps1: the data folder is not isolated.");
                return 2;
            }
            var parts = new Dictionary<string, Action>
            {
                { "session", () => SessionTests.Run(args[0]) },
                { "agreement", () =>
                    {
                        using (var host = new Host(args[0], "M3"))
                        using (var client = new Client(host))
                        {
                            SessionTests.Revisions(host, client);
                            AgreementTests.Keys(client);
                            AgreementTests.InvalidTable(client);
                            AgreementTests.Fuzz(client);
                        }
                    } },
                { "defaults", () => FeatureTests.Defaults(args[0]) },
                { "merge", () => FeatureTests.Merge(args[0]) },
                { "menus", () => FeatureTests.RadialMenus(args[0]) },
                { "switcher", () => FeatureTests.Switcher(args[0]) },
                { "shortcuts", () => FeatureTests.Shortcuts(args[0]) },
                { "table", () => FeatureTests.Table(args[0]) },
                { "capture", () => CaptureTests.Run(args[0]) },
                { "panel", () => CaptureTests.Panel(args[0]) },
                { "mouse", () => MouseModeTests.Run(args[0]) },
                { "keys", () => KeyTests.Run(args[0]) }
            };
            if (args.Length == 3)
            {
                parts.Add("without menus", () => FeatureTests.Fallback(args[1], false));
                parts.Add("without switcher", () => FeatureTests.Fallback(args[2], true));
            }
            else Console.WriteLine("Capability fallback NOT run: no older engines given.");
            Task.WaitAll(parts.Select(part => Task.Factory.StartNew(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try { part.Value(); }
                catch (Exception ex) { Check.That(false, part.Key + " unexpected", ex.ToString()); }
                Console.WriteLine("Done: " + part.Key + " (" + watch.ElapsedMilliseconds / 1000 + " s)");
            }, TaskCreationOptions.LongRunning)).ToArray());
            Console.WriteLine(Check.Passed + " passed, " + Check.Failed + " failed.");
            return Check.Failed == 0 ? 0 : 1;
        }
    }
}
