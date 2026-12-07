using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SatelliteOverlay.Client.Proxy;

/// <summary>
/// A plain-http doorway on the loopback to Satellite's page on the SPT server.
/// </summary>
/// <remarks>
/// Both overlays load Satellite through here so the flyout's host page (flyout.html) and its Satellite iframe stay
/// same-origin (so the iframe can reach window.top.overlay) and the minimap shares the flyout's origin and
/// localStorage['livemap'] settings. WebOverlay 1.13.0's AcceptCertificates and UserScripts could cover a top-level
/// minimap alone, but not the flyout's iframe, and splitting their origins would break shared settings. Everything
/// under /satellite/ is forwarded to the server the game talks to (RequestHandler.Host), whose self-signed certificate
/// is accepted for that one address only. The index page asked for with <c>?ov=mini</c> or <c>?ov=panel</c> gets this
/// mod's adapter injected before Satellite's own scripts; /ov/ serves the mod's own files. The design is TSD
/// Technologies' SatelliteBridge (MIT), extended to every method, live SSE, cache headers and a fixed port, so the
/// overlays' origin and their localStorage stay the same across sessions.
/// No Unity or BepInEx types here: the file also compiles into a desktop test host.
/// </remarks>
internal sealed class SatelliteProxy : IDisposable
{
    internal const string Root = "/satellite/";
    internal const string AssetRoot = "/ov/";

    private static readonly Dictionary<string, string> AssetTypes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
    };

    // Response headers passed on as they are. Content-Length and Content-Encoding are not: bodies arrive decompressed
    // and go out chunked.
    private static readonly string[] PassedHeaders =
    {
        "Cache-Control",
        "ETag",
        "Last-Modified",
        "Expires",
        "X-Accel-Buffering",
    };

    private readonly Uri backend;
    private readonly int wantedPort;
    private readonly string listenHost;
    private readonly string version;
    private readonly Func<string, byte[]> asset;
    private readonly Func<string, string> pageConfig;
    private readonly Action<string> info;
    private readonly Action<string> warn;
    private readonly CancellationTokenSource stop = new();

    // Ports the browser refuses to load anything from (Chromium's net/base/port_util.cc), and 80, which addresses leave
    // out, so the pages' origin wouldn't be the one the overlays allow.
    private static readonly HashSet<int> UnusablePorts = new()
    {
        1, 7, 9, 11, 13, 15, 17, 19, 20, 21, 22, 23, 25, 37, 42, 43, 53, 69, 77, 79, 80, 87, 95, 101, 102, 103, 104, 109,
        110, 111, 113, 115, 117, 119, 123, 135, 137, 139, 143, 161, 179, 389, 427, 465, 512, 513, 514, 515, 526, 530, 531,
        532, 540, 548, 554, 556, 563, 587, 601, 636, 989, 990, 993, 995, 1719, 1720, 1723, 2049, 3659, 4045, 4190, 5060,
        5061, 6000, 6566, 6665, 6666, 6667, 6668, 6669, 6679, 6697, 10080,
    };

    // Tiles come in bursts of dozens; the SSE streams don't count against this, as they never end.
    private readonly SemaphoreSlim slots = new(48);
    private HttpListener listener;
    private int warnings;

    /// <param name="backend">The SPT server, e.g. <c>https://127.0.0.1:6969</c> (RequestHandler.Host).</param>
    /// <param name="port">The port to listen on; 0, or a port in use, takes any free one.</param>
    /// <param name="listenHost">127.0.0.1 in the game. A desktop test host on Windows may need localhost (http.sys).</param>
    /// <param name="version">Put on asset addresses so a new build is never served from the browser's cache.</param>
    /// <param name="asset">The mod's file at a name such as <c>adapter-panel.js</c>, or null.</param>
    /// <param name="pageConfig">JSON handed to the adapter of a mode (<c>mini</c>, <c>panel</c>) as <c>window.SatelliteOverlay</c>.</param>
    internal SatelliteProxy(
        Uri backend,
        int port,
        string listenHost,
        string version,
        Func<string, byte[]> asset,
        Func<string, string> pageConfig,
        Action<string> info,
        Action<string> warn
    )
    {
        this.backend = new Uri(backend.GetLeftPart(UriPartial.Authority) + "/");
        wantedPort = port;
        this.listenHost = listenHost;
        this.version = version;
        this.asset = asset;
        this.pageConfig = pageConfig;
        this.info = info;
        this.warn = warn;
    }

    internal string Origin { get; private set; }

    internal int Port { get; private set; }

    /// <summary>Satellite's page in one of the adapter modes.</summary>
    internal string PageUrl(string mode) => Origin + Root + "?ov=" + mode;

    internal string AssetUrl(string name) => Origin + AssetRoot + name + "?v=" + version;

    /// <summary>Starts listening; false when no port could be had at all.</summary>
    internal bool Start()
    {
        if (UnusablePorts.Contains(wantedPort))
            warn(
                $"port {wantedPort} can't be used: the browser refuses it; using a free one instead."
                    + " Satellite's settings in the overlays will start from their defaults on this origin."
            );
        else if (wantedPort > 0 && TryListen(wantedPort, out Exception first) == false)
            warn(
                $"port {wantedPort} is taken ({first.GetType().Name}: {first.Message}); using a free one instead."
                    + " Satellite's settings in the overlays will start from their defaults on this origin."
            );
        if (listener == null)
        {
            for (int attempt = 0; attempt < 3 && listener == null; attempt++)
            {
                if (!TryListen(FreePort(), out Exception error) && attempt == 2)
                {
                    warn("could not listen on the loopback at all: " + error.Message);
                    return false;
                }
            }
        }

        Task.Run(Listen);
        info(
            $"serving Satellite from {backend.GetLeftPart(UriPartial.Authority)} at {Origin}{Root}"
        );
        return true;
    }

    private bool TryListen(int port, out Exception error)
    {
        error = null;
        var candidate = new HttpListener();
        string origin = "http://" + listenHost + ":" + port;
        try
        {
            candidate.Prefixes.Add(origin + "/");
            candidate.Start();
        }
        catch (Exception ex)
        {
            error = ex;
            try
            {
                candidate.Close();
            }
            catch { }
            return false;
        }

        listener = candidate;
        Port = port;
        Origin = origin;
        return true;
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task Listen()
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (HttpListenerException ex) when (StillListening())
            {
                // One connection gone wrong as it was taken is no reason to stop serving the rest of the session.
                Warn("listener: " + ex.Message);
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }
            catch (HttpListenerException ex)
            {
                Warn("listener stopped: " + ex.Message);
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Serve(context);
        }
    }

    private bool StillListening()
    {
        try
        {
            return !stop.IsCancellationRequested && listener.IsListening;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task Serve(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        try
        {
            // Only this machine, and only under the addresses a page of ours uses: a page on some other site that
            // rebinds its name to 127.0.0.1 still sends its own Host, and is turned away.
            if (
                request.RemoteEndPoint == null
                || !IPAddress.IsLoopback(request.RemoteEndPoint.Address)
                || !HostAllowed(request)
                || !FromOurPages(request)
            )
            {
                await Refuse(response, 403, "Forbidden").ConfigureAwait(false);
                return;
            }

            string path = request.Url.AbsolutePath;
            if (path.StartsWith(AssetRoot, StringComparison.Ordinal))
            {
                await ServeAsset(response, path.Substring(AssetRoot.Length)).ConfigureAwait(false);
                return;
            }

            if (!path.StartsWith(Root, StringComparison.Ordinal) && path != Root.TrimEnd('/'))
            {
                await Refuse(response, 403, "Forbidden").ConfigureAwait(false);
                return;
            }

            await Forward(request, response).ConfigureAwait(false);
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            // The page went away mid-answer (a reload, a closed overlay): nothing to tell anyone.
            if (
                !(ex is HttpListenerException || ex is IOException || ex is ObjectDisposedException)
            )
                Warn($"{request.HttpMethod} {request.RawUrl}: {ex.GetType().Name}: {ex.Message}");
        }
        catch (Exception) { }
        finally
        {
            try
            {
                response.Close();
            }
            catch { }
        }
    }

    private bool HostAllowed(HttpListenerRequest request)
    {
        string host = request.Headers["Host"];
        return host == "127.0.0.1:" + Port || host == "localhost:" + Port;
    }

    /// <summary>
    /// Not asked for by a page of another website. Any page open in the player's own browser can send requests to the
    /// loopback, and Satellite's server takes them all (delete every recorded raid, change its price mode): on its own
    /// address its self-signed certificate is in the way, here nothing would be. Browsers say where a request comes
    /// from: Sec-Fetch-Site (same-origin, or none for an address typed in), and Origin on every POST from a page.
    /// </summary>
    private bool FromOurPages(HttpListenerRequest request)
    {
        string site = request.Headers["Sec-Fetch-Site"];
        if (!string.IsNullOrEmpty(site) && site != "same-origin" && site != "none")
            return false;
        string origin = request.Headers["Origin"];
        return string.IsNullOrEmpty(origin)
            || origin == Origin
            || origin == "http://localhost:" + Port;
    }

    private async Task Forward(HttpListenerRequest request, HttpListenerResponse response)
    {
        string method = request.HttpMethod;
        if (method != "GET" && method != "POST" && method != "HEAD")
        {
            await Refuse(response, 405, "Method not allowed").ConfigureAwait(false);
            return;
        }

        if (
            !Uri.TryCreate(backend, request.RawUrl, out Uri target)
            || target.Authority != backend.Authority
            || !(target.AbsolutePath + "/").StartsWith(Root, StringComparison.Ordinal)
        )
        {
            await Refuse(response, 403, "Forbidden").ConfigureAwait(false);
            return;
        }

        bool stream = target.AbsolutePath.EndsWith(
            "/api/stream",
            StringComparison.OrdinalIgnoreCase
        );
        string mode = AdapterMode(request);
        bool slot = false;
        if (!stream)
        {
            slot = await slots
                .WaitAsync(TimeSpan.FromSeconds(15), stop.Token)
                .ConfigureAwait(false);
            if (!slot)
            {
                await Refuse(response, 503, "Busy").ConfigureAwait(false);
                return;
            }
        }

        try
        {
#pragma warning disable SYSLIB0014 // HttpWebRequest: the one client both Unity's Mono and the desktop test host have
            var upstream = (HttpWebRequest)WebRequest.Create(target);
#pragma warning restore SYSLIB0014
            upstream.Method = method;
            upstream.AllowAutoRedirect = false;
            upstream.KeepAlive = true;
            upstream.Timeout = 15000;
            // The stream says ": quiet" every 2 s, so a long silence means the server is gone.
            upstream.ReadWriteTimeout = 30000;
            upstream.AutomaticDecompression =
                DecompressionMethods.GZip | DecompressionMethods.Deflate;
            upstream.ServicePoint.ConnectionLimit = 96;
            upstream.UserAgent = "SatelliteOverlay/" + version;
            upstream.ServerCertificateValidationCallback = AcceptBackend;
            if (!string.IsNullOrEmpty(request.Headers["Accept"]))
                upstream.Accept = request.Headers["Accept"];
            if (!string.IsNullOrEmpty(request.Headers["Accept-Language"]))
                upstream.Headers["Accept-Language"] = request.Headers["Accept-Language"];
            if (mode == null)
            {
                if (!string.IsNullOrEmpty(request.Headers["If-None-Match"]))
                    upstream.Headers["If-None-Match"] = request.Headers["If-None-Match"];
                if (
                    DateTime.TryParseExact(
                        request.Headers["If-Modified-Since"],
                        "r",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out DateTime since
                    )
                )
                    upstream.IfModifiedSince = since;
            }

            using (stop.Token.Register(upstream.Abort))
            {
                HttpWebResponse answer;
                try
                {
                    // (a POST's body goes out first: an SPT server gone away fails there, and gets the same answer)
                    if (method == "POST")
                    {
                        if (!string.IsNullOrEmpty(request.ContentType))
                            upstream.ContentType = request.ContentType;
                        if (request.ContentLength64 >= 0)
                            upstream.ContentLength = request.ContentLength64;
                        else
                            upstream.SendChunked = true;
                        using Stream body = await upstream
                            .GetRequestStreamAsync()
                            .ConfigureAwait(false);
                        await request
                            .InputStream.CopyToAsync(body, 81920, stop.Token)
                            .ConfigureAwait(false);
                    }

                    answer = (HttpWebResponse)
                        await upstream.GetResponseAsync().ConfigureAwait(false);
                }
                catch (WebException ex) when (ex.Response is HttpWebResponse failed)
                {
                    // 304, 404 (a tile a map doesn't have) and the like are answers, not failures.
                    answer = failed;
                }
                catch (WebException ex)
                {
                    Warn(
                        $"the SPT server did not answer {method} {target.PathAndQuery}: {ex.Status}: {ex.Message}"
                    );
                    await Refuse(response, 503, Unreachable()).ConfigureAwait(false);
                    return;
                }

                using (answer)
                {
                    await Relay(request, response, answer, mode, stream).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (slot)
                slots.Release();
        }
    }

    private bool AcceptBackend(
        object sender,
        System.Security.Cryptography.X509Certificates.X509Certificate certificate,
        System.Security.Cryptography.X509Certificates.X509Chain chain,
        SslPolicyErrors errors
    )
    {
        if (errors == SslPolicyErrors.None)
            return true;
        // SPT's own self-signed certificate, for the server the game itself talks to and nothing else.
        return sender is HttpWebRequest asking && asking.RequestUri.Authority == backend.Authority;
    }

    private async Task Relay(
        HttpListenerRequest request,
        HttpListenerResponse response,
        HttpWebResponse answer,
        string mode,
        bool stream
    )
    {
        int status = (int)answer.StatusCode;
        bool html =
            answer.ContentType != null
            && answer.ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);
        bool injected =
            mode != null
            && html
            && status == 200
            && request.HttpMethod != "HEAD";
        response.StatusCode = status;
        if (!string.IsNullOrEmpty(answer.ContentType))
            response.ContentType = answer.ContentType;
        if (!injected)
        {
            foreach (string header in PassedHeaders)
            {
                string value = answer.Headers[header];
                if (!string.IsNullOrEmpty(value))
                    response.Headers[header] = value;
            }
        }

        string location = answer.Headers["Location"];
        if (!string.IsNullOrEmpty(location))
        {
            // The server redirects with paths; an absolute address to itself would leave the proxy.
            string self = backend.GetLeftPart(UriPartial.Authority);
            if (location.StartsWith(self, StringComparison.OrdinalIgnoreCase))
                location = Origin + location.Substring(self.Length);
            response.Headers["Location"] = location;
        }

        if (
            request.HttpMethod == "HEAD"
            || status == 204
            || status == 304
            || (status >= 300 && status < 400)
        )
        {
            response.ContentLength64 = 0;
            return;
        }

        using Stream input = answer.GetResponseStream();
        if (injected)
        {
            string page;
            using (var reader = new StreamReader(input, Encoding.UTF8))
                page = await reader.ReadToEndAsync().ConfigureAwait(false);
            byte[] bytes = Encoding.UTF8.GetBytes(Inject(page, mode));
            response.Headers["Cache-Control"] = "no-store";
            response.ContentLength64 = bytes.Length;
            await response
                .OutputStream.WriteAsync(bytes, 0, bytes.Length, stop.Token)
                .ConfigureAwait(false);
            return;
        }

        response.SendChunked = true;
        var buffer = new byte[stream ? 16384 : 65536];
        int read;
        while (
            (
                read = await input
                    .ReadAsync(buffer, 0, buffer.Length, stop.Token)
                    .ConfigureAwait(false)
            ) > 0
        )
        {
            await response
                .OutputStream.WriteAsync(buffer, 0, read, stop.Token)
                .ConfigureAwait(false);
            // Each read goes out at once: the SSE stream is only useful live, and on the loopback a chunk per read
            // costs nothing worth saving.
            await response.OutputStream.FlushAsync(stop.Token).ConfigureAwait(false);
        }
    }

    private static string AdapterMode(HttpListenerRequest request)
    {
        string mode = request.QueryString["ov"];
        if (mode == "mini" || mode == "panel")
            return mode;
        // Satellite's own top-bar links ("Live map" ./, "Raid history" raids/) drop ?ov=panel; any HTML loaded in
        // our flyout iframe still gets the panel adapter so keys, dialogs, file I/O and frame pacing stay intact.
        return string.Equals(request.Headers["Sec-Fetch-Dest"], "iframe", StringComparison.OrdinalIgnoreCase)
            ? "panel"
            : null;
    }

    /// <summary>The adapter goes in ahead of Satellite's own scripts, which load at the end of the body.</summary>
    private string Inject(string page, string mode)
    {
        int head = page.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (head < 0)
        {
            Warn("Satellite's page has no </head>; served without the overlay adapter.");
            return page;
        }

        var tags = new StringBuilder();
        tags.Append("<script>window.SatelliteOverlay=")
            .Append(pageConfig(mode) ?? "{}")
            .Append(";</script>");
        if (asset("adapter-" + mode + ".css") != null)
            tags.Append("<link rel=\"stylesheet\" href=\"")
                .Append(AssetRoot)
                .Append("adapter-")
                .Append(mode)
                .Append(".css?v=")
                .Append(version)
                .Append("\">");
        // What both adapters share first (the frame pacing Satellite's loop runs under), then the mode's own.
        Script(tags, "adapter-common.js");
        Script(tags, "adapter-" + mode + ".js");
        return page.Substring(0, head) + tags + page.Substring(head);
    }

    private void Script(StringBuilder tags, string name) =>
        tags.Append("<script src=\"")
            .Append(AssetRoot)
            .Append(name)
            .Append("?v=")
            .Append(version)
            .Append("\"></script>");

    private async Task ServeAsset(HttpListenerResponse response, string name)
    {
        byte[] bytes = name.IndexOf('/') < 0 && name.IndexOf('\\') < 0 ? asset(name) : null;
        if (bytes == null || !AssetTypes.TryGetValue(Path.GetExtension(name), out string type))
        {
            await Refuse(response, 404, "Not found").ConfigureAwait(false);
            return;
        }

        response.StatusCode = 200;
        response.ContentType = type;
        response.Headers["Cache-Control"] = "no-cache";
        response.ContentLength64 = bytes.Length;
        await response
            .OutputStream.WriteAsync(bytes, 0, bytes.Length, stop.Token)
            .ConfigureAwait(false);
    }

    private string Unreachable() =>
        "<!doctype html><meta charset=utf-8><body style=\"background:#0c0c12;color:#ccc;font:16px system-ui;padding:2em\">"
        + "<h3>Satellite is not reachable</h3><p>The SPT server at "
        + WebUtility.HtmlEncode(backend.GetLeftPart(UriPartial.Authority))
        + " did not answer. Start it with Satellite installed; this page reloads in 5 seconds.</p>"
        + "<script>setTimeout(()=>location.reload(),5000)</script>";

    private static async Task Refuse(HttpListenerResponse response, int status, string text)
    {
        response.StatusCode = status;
        bool page = text.StartsWith("<!doctype", StringComparison.Ordinal);
        response.ContentType = page ? "text/html; charset=utf-8" : "text/plain; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
    }

    // A dead server makes every tile fail; the log gets the first few and then a note that it went quiet.
    private void Warn(string message)
    {
        int count = Interlocked.Increment(ref warnings);
        if (count <= 20)
            warn(message);
        else if (count == 21)
            warn("more proxy errors follow; not logging them.");
    }

    public void Dispose()
    {
        stop.Cancel();
        try
        {
            listener?.Close();
        }
        catch { }
    }
}
