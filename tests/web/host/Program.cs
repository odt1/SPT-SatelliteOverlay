using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SatelliteOverlay.Client.Proxy;

// The browser checks' test host: a stand-in SPT server that serves a Satellite web folder under /satellite/ (its api
// answers 404, as for a server with no game reporting), and the mod's own proxy in front of it, with the adapters read
// straight from Client/Web, so edits there need no rebuild. A second proxy points at a server that isn't there.
//
// args: <Satellite web folder> <Client/Web folder> <log file>
// Prints "ORIGIN <proxy origin>" and "DEAD <origin of the proxy with no server>", then runs until its input ends.

internal static class Program
{
    // The SPT session of the game under test (RequestHandler.SessionId in the game); checks.js knows it too.
    internal const string OwnSession = "0123456789abcdef01234567";

    // As Minimap.ConfigJson and Flyout.ConfigJson build them in the game, with fixed values the checks know.
    internal const string MiniConfig =
        "{\"mode\":\"mini\",\"state\":\"parked\",\"fps\":30,"
        + "\"box\":{\"corner\":\"TopRight\",\"size\":275,\"x\":10,\"y\":10,\"circle\":false,\"border\":4,\"borderColor\":\"#FF000080\",\"opacity\":1},"
        + "\"prefs\":{\"follow\":true,\"autoZoom\":true,\"keepZoom\":false,\"panel\":false,\"side\":false,\"spanIn\":80,\"spanOut\":250,"
        + "\"player\":{\"sid\":\"" + OwnSession + "\",\"name\":\"\"}},"
        + "\"hiddenFps\":4,\"syncTiles\":false}";

    internal const string PanelConfig =
        "{\"mode\":\"panel\",\"key\":{\"code\":\"KeyM\",\"ctrl\":false,\"shift\":false,\"alt\":false},\"hiddenFps\":4,\"syncTiles\":false}";

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".jpg"] = "image/jpeg",
        [".cur"] = "image/x-icon",
        [".woff2"] = "font/woff2",
    };

    private static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("usage: WebTestHost <Satellite web folder> <Client/Web folder> <log file>");
            return 2;
        }

        string satellite = Path.GetFullPath(args[0]);
        string web = Path.GetFullPath(args[1]);
        using var log = new StreamWriter(args[2], false) { AutoFlush = true };
        void Log(string line)
        {
            lock (log)
                log.WriteLine(line);
        }

        int serverPort = FreePort();
        var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{serverPort}/");
        server.Start();
        _ = Task.Run(() => ServeStatic(server, satellite, Log));

        byte[] Asset(string name)
        {
            string file = Path.Combine(web, name);
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }

        string Config(string mode) => mode == "mini" ? MiniConfig : PanelConfig;

        var proxy = new SatelliteProxy(new Uri($"http://127.0.0.1:{serverPort}"), 0, "127.0.0.1", "test", Asset, Config,
            m => Log("INFO " + m), m => Log("WARN " + m));
        // nothing listens on a port just let go of: the "Satellite is not reachable" page
        var dead = new SatelliteProxy(new Uri($"http://127.0.0.1:{FreePort()}"), 0, "127.0.0.1", "test", Asset, Config,
            m => Log("INFO dead: " + m), m => Log("WARN dead: " + m));
        if (!proxy.Start() || !dead.Start())
        {
            Console.Error.WriteLine("a proxy could not start; see " + args[2]);
            return 1;
        }

        Console.WriteLine("ORIGIN " + proxy.Origin);
        Console.WriteLine("DEAD " + dead.Origin);
        Console.Out.Flush();
        Console.In.ReadToEnd();
        proxy.Dispose();
        dead.Dispose();
        server.Close();
        return 0;
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task ServeStatic(HttpListener server, string root, Action<string> log)
    {
        while (server.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await server.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            _ = Handle(context, root, log);
        }
    }

    private static async Task Handle(HttpListenerContext context, string root, Action<string> log)
    {
        try
        {
            HttpListenerResponse response = context.Response;
            string path = Uri.UnescapeDataString(context.Request.Url.AbsolutePath);
            string file = null;
            if (path.StartsWith("/satellite/", StringComparison.Ordinal))
            {
                string relative = path.Substring("/satellite/".Length);
                file = Path.GetFullPath(Path.Combine(root, relative.Length == 0 ? "index.html" : relative));
                if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                    file = null;
            }

            if (file == null)
            {
                response.StatusCode = 404;
                response.Close();
                return;
            }

            byte[] body = File.ReadAllBytes(file);
            response.ContentType = Types.TryGetValue(Path.GetExtension(file), out string type) ? type : "application/octet-stream";
            response.ContentLength64 = body.Length;
            if (context.Request.HttpMethod != "HEAD")
                await response.OutputStream.WriteAsync(body, 0, body.Length);
            response.Close();
        }
        catch (Exception ex)
        {
            log("WARN server: " + ex.Message);
        }
    }
}
