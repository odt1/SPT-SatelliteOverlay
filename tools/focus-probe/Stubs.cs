using System;
namespace SatelliteOverlay.Client
{
    internal sealed class StubLog
    {
        public void LogInfo(object m) => Console.WriteLine("[mod info] " + m);
        public void LogWarning(object m) => Console.WriteLine("[mod warn] " + m);
    }
    internal static class Plugin { internal static StubLog Log = new StubLog(); internal static object Instance = new object(); }
}
namespace SatelliteOverlay.Client.Controls
{
    internal static class ForegroundProbe { internal static IntPtr GameWindow; }
}
