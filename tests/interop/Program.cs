using System;

namespace ApexSenseBridgeTray.InteropTests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length != 1) { Console.WriteLine("usage: <mapping interop host exe>"); return 2; }
            // Never the real settings or profiles.
            var data = Environment.GetEnvironmentVariable("APEXSENSEBRIDGE_DATA_DIR");
            if (string.IsNullOrEmpty(data) || Common.DataFolder.Root.IndexOf("TrayTest", StringComparison.Ordinal) < 0)
            {
                Console.WriteLine("Run scripts/test-mapping-interop.ps1: the data folder is not isolated.");
                return 2;
            }
            try
            {
                SessionTests.Run(args[0]);
                Console.WriteLine("Session tests done.");
                using (var host = new Host(args[0], "M3"))
                using (var client = new Client(host))
                {
                    SessionTests.Revisions(host, client);
                    AgreementTests.Keys(client);
                    AgreementTests.InvalidTable(client);
                    AgreementTests.Fuzz(client);
                }
            }
            catch (Exception ex) { Check.That(false, "unexpected", ex.ToString()); }
            Console.WriteLine(Check.Passed + " passed, " + Check.Failed + " failed.");
            return Check.Failed == 0 ? 0 : 1;
        }
    }
}
