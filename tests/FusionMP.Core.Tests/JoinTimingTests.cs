using System.Net;
using System.Net.Sockets;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void Join_ConnectingShowsTheSecondsWaited()
        {
            // A port that accepts and never answers: the friend waits for the Welcome.
            var silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            try
            {
                using var rig = new Rig();
                int port = ((IPEndPoint)silent.LocalEndpoint).Port;
                var j = new JoinSession("Ann", "", Hash, Files, rig.Clock, rig.JoinLog);
                rig.Joiners.Add(j);
                j.Begin("127.0.0.1", port);
                j.Tick();
                Check.Equal($"Connecting to 127.0.0.1:{port}...", j.StatusText);
                rig.Advance(3200);
                j.Tick();
                Check.Equal($"Connecting to 127.0.0.1:{port}... 3 s", j.StatusText);
            }
            finally { silent.Stop(); }
        }
    }
}
