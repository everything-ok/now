using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// A tiny local HTTP server that exposes the translator to other
    /// programs.
    ///
    /// This is the "external invocation" feature of pot: it listens on
    /// 127.0.0.1 and answers a handful of endpoints, so that tools like
    /// SnipDo, PopClip, browser extensions or shell scripts can trigger a
    /// translation without touching the UI.
    ///
    /// Endpoints (mirroring pot's API):
    ///   POST /              translate the request body
    ///   POST /translate     same as above
    ///   GET  /config        open the settings window
    ///   GET  /selection     translate the current clipboard selection
    ///   GET  /input         open a small input box and translate it
    ///   GET  /health        liveness probe
    ///   GET  /state         runtime state as JSON
    ///   POST /live          run the text through the live caption pipeline
    /// </summary>
    public sealed class LocalApiServer : IDisposable
    {
        /// <summary>
        /// Diagnostic sink. The application points this at its crash log;
        /// tests and tools leave it unset.
        /// </summary>
        public static Action<string>? Trace { get; set; }

        private static void Log(string message) => Trace?.Invoke(message);

        /// <summary>
        /// Default port for the local API.
        ///
        /// 60828 is pot's default port. Using the same number would make
        /// the two programs fight over the socket (Windows' HTTP stack
        /// happily registers a second prefix without owning the port), so
        /// Now uses 60830 instead.
        /// </summary>
        public const int DefaultPort = 60830;

        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private Thread? _thread;

        /// <summary>Raised for a request that should be translated.</summary>
        public event Func<string, Task<string>>? TranslateRequested;

        /// <summary>
        /// Supplies the runtime state reported by GET /state. The app
        /// fills this in so the endpoint stays independent of the UI.
        /// </summary>
        public static Func<string>? StateProvider { get; set; }

        /// <summary>
        /// Handles POST /live: pushes the text through the same pipeline
        /// the speech path uses, so that the context aware translation
        /// can be exercised without an audio device.
        /// </summary>
        public static Func<string, Task<string>>? LiveTranslateRequested { get; set; }

        /// <summary>Raised when /config is requested.</summary>
        public event Action? ConfigRequested;

        /// <summary>Raised when /input is requested (text entered by the user).</summary>
        public event Func<Task<string?>>? InputRequested;

        public int Port { get; private set; } = DefaultPort;

        public bool IsRunning { get; private set; }

        /// <summary>
        /// Starts the server. Tries the requested port and falls back to
        /// a random free port, so a port clash never prevents startup.
        /// </summary>
        public bool Start(int port = DefaultPort)
        {
            if (IsRunning)
                return true;

            for (int attempt = 0; attempt < 20; attempt++)
            {
                int candidate = port + attempt;

                // HttpListener.Start() does NOT fail when the port is
                // already taken by another process: Windows' HTTP stack
                // registers the prefix and silently shares the socket, so
                // every request ends up at the other program. The port
                // therefore has to be probed explicitly.
                if (!IsPortFree(candidate))
                    continue;

                try
                {
                    _listener.Prefixes.Clear();
                    _listener.Prefixes.Add($"http://127.0.0.1:{candidate}/");
                    _listener.Start();
                    Port = candidate;
                    IsRunning = true;
                    _cts.Token.ThrowIfCancellationRequested();

                    _thread = new Thread(ListenLoop)
                    {
                        IsBackground = true,
                        Name = "LocalApiServer",
                    };
                    _thread.Start();
                    return true;
                }
                catch (HttpListenerException)
                {
                    // Port in use, try the next one.
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
            return false;
        }

        /// <summary>
        /// Returns true when nothing is listening on the given TCP port.
        /// </summary>
        private static bool IsPortFree(int port)
        {
            try
            {
                var listener = new System.Net.Sockets.TcpListener(
                    System.Net.IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                return false;
            }
        }

        public void Stop()
        {
            if (!IsRunning)
                return;
            IsRunning = false;

            try
            {
                _cts.Cancel();
                if (_listener.IsListening)
                    _listener.Stop();
            }
            catch
            {
                // Ignore shutdown races.
            }
        }

        private void ListenLoop()
        {
            while (!_cts.IsCancellationRequested && _listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }

                // Handle each request on its own thread so that a slow
                // translation never blocks the next call.
                ThreadPool.QueueUserWorkItem(_ => HandleRequest(context));
            }
        }

        private async void HandleRequest(HttpListenerContext context)
        {
            try
            {
                string path = context.Request.Url?.AbsolutePath?.TrimEnd('/') ?? string.Empty;
                if (path.Length == 0)
                    path = "/";
                Log("api: " + context.Request.HttpMethod + " " + path);

                switch (path)
                {
                    case "/health":
                        await WriteText(context, 200, "ok");
                        break;

                    case "/state":
                    {
                        string state;
                        try
                        {
                            state = StateProvider?.Invoke() ?? "{}";
                        }
                        catch (Exception ex)
                        {
                            Log("state provider failed: " + ex);
                            state = "{\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
                        }
                        await WriteText(context, 200, state);
                        break;
                    }

                    case "/config":
                        ConfigRequested?.Invoke();
                        await WriteText(context, 200, "ok");
                        break;

                    case "/selection":
                    {
                        string? selection = ClipboardWatcher.GetClipboardText();
                        if (string.IsNullOrWhiteSpace(selection))
                        {
                            await WriteText(context, 400, "no selection");
                            break;
                        }
                        string result = await TranslateAsync(selection);
                        await WriteText(context, 200, result);
                        break;
                    }

                    case "/input":
                    {
                        string? text = InputRequested == null ? null : await InputRequested.Invoke();
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            await WriteText(context, 400, "no input");
                            break;
                        }
                        string result = await TranslateAsync(text);
                        await WriteText(context, 200, result);
                        break;
                    }

                    case "/live":
                    {
                        string body;
                        using (var reader = new StreamReader(context.Request.InputStream,
                                   context.Request.ContentEncoding ?? Encoding.UTF8))
                        {
                            body = await reader.ReadToEndAsync();
                        }

                        if (string.IsNullOrWhiteSpace(body))
                        {
                            await WriteText(context, 400, "empty body");
                            break;
                        }

                        if (LiveTranslateRequested == null)
                        {
                            await WriteText(context, 501, "live pipeline not available");
                            break;
                        }

                        string liveResult = await LiveTranslateRequested.Invoke(body);
                        await WriteText(context, 200, liveResult);
                        break;
                    }

                    case "/":
                    case "/translate":
                    {
                        string body;
                        using (var reader = new StreamReader(context.Request.InputStream,
                                   context.Request.ContentEncoding ?? Encoding.UTF8))
                        {
                            body = await reader.ReadToEndAsync();
                        }

                        if (string.IsNullOrWhiteSpace(body))
                        {
                            await WriteText(context, 400, "empty body");
                            break;
                        }

                        string result = await TranslateAsync(body);
                        await WriteText(context, 200, result);
                        break;
                    }

                    default:
                        await WriteText(context, 404, "not found");
                        break;
                }
            }
            catch (Exception ex)
            {
                Log("api error: " + ex);
                try
                {
                    await WriteText(context, 500, $"[ERROR] {ex.Message}");
                }
                catch
                {
                    // The client may have disconnected.
                }
            }
        }

        private async Task<string> TranslateAsync(string text)
        {
            if (TranslateRequested == null)
                return "[ERROR] No translator attached.";

            try
            {
                return await TranslateRequested.Invoke(text);
            }
            catch (Exception ex)
            {
                return $"[ERROR] {ex.Message}";
            }
        }

        private static async Task WriteText(HttpListenerContext context, int status, string body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        public void Dispose()
        {
            Stop();
            _cts.Dispose();
            _listener.Close();
            GC.SuppressFinalize(this);
        }
    }
}
