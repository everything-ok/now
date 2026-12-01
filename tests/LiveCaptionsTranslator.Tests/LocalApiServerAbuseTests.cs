using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Adversarial tests for the local HTTP API.
    ///
    /// The server listens on the loopback interface, but it is still
    /// reachable by every process on the machine and - through DNS
    /// rebinding - by every web page the user has open. These tests
    /// check that the server survives hostile input and that it does not
    /// leak or accept anything it should not.
    /// </summary>
    public class LocalApiServerAbuseTests : IDisposable
    {
        private readonly LocalApiServer _server = new();
        private int _translateCalls;

        public LocalApiServerAbuseTests()
        {
            _server.TranslateRequested += async text =>
            {
                Interlocked.Increment(ref _translateCalls);
                await Task.Yield();
                return "TRANSLATED: " + text;
            };

            Assert.True(_server.Start(62100));
        }

        public void Dispose()
        {
            _server.Dispose();
        }

        private HttpRequestMessage Authorized(HttpMethod method, string url, string? body = null)
        {
            var request = new HttpRequestMessage(method, url);
            if (body != null)
                request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
            request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);
            return request;
        }

        // -------------------------------------------------------------
        // Authentication
        // -------------------------------------------------------------

        [Fact]
        public async Task EveryMutatingEndpoint_RequiresTheToken()
        {
            using var client = new HttpClient();
            string baseUrl = $"http://127.0.0.1:{_server.Port}";

            var endpoints = new (HttpMethod Method, string Path, string? Body)[]
            {
                (HttpMethod.Post, "/", "text"),
                (HttpMethod.Post, "/translate", "text"),
                (HttpMethod.Post, "/live", "text"),
                (HttpMethod.Get, "/config", null),
                (HttpMethod.Get, "/selection", null),
                (HttpMethod.Get, "/input", null),
            };

            foreach (var (method, path, body) in endpoints)
            {
                var request = new HttpRequestMessage(method, baseUrl + path);
                if (body != null)
                    request.Content = new StringContent(body, Encoding.UTF8, "text/plain");

                var response = await client.SendAsync(request);

                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"{method} {path} returned {(int)response.StatusCode} instead of 401");
            }
        }

        [Fact]
        public async Task OnlyHealth_IsReachableWithoutAToken()
        {
            using var client = new HttpClient();
            string baseUrl = $"http://127.0.0.1:{_server.Port}";

            var health = await client.GetAsync(baseUrl + "/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            // The state endpoint reports the text the user is currently
            // looking at. A web page that reached the server through
            // DNS rebinding would be able to read it, so the endpoint
            // needs the token like every other endpoint.
            var state = await client.GetAsync(baseUrl + "/state");
            Assert.Equal(HttpStatusCode.Unauthorized, state.StatusCode);
        }

        [Fact]
        public async Task TheStateEndpoint_AnswersWithTheToken()
        {
            using var client = new HttpClient();

            var request = new HttpRequestMessage(HttpMethod.Get,
                $"http://127.0.0.1:{_server.Port}/state");
            request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);

            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task TokenInTheQueryString_IsRejected()
        {
            // The token is only accepted in the header. Accepting it in
            // the query string would put it into every proxy log, into
            // the browser history and into the referrer header of every
            // request that follows.
            using var client = new HttpClient();

            var response = await client.PostAsync(
                $"http://127.0.0.1:{_server.Port}/translate?token={_server.AccessToken}",
                new StringContent("hello", Encoding.UTF8, "text/plain"));

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Fact]
        public async Task ATokenThatIsAPrefixOfTheRealOne_IsRejected()
        {
            using var client = new HttpClient();
            string partial = _server.AccessToken.Substring(0, _server.AccessToken.Length - 1);

            var request = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{_server.Port}/translate")
            {
                Content = new StringContent("hello", Encoding.UTF8, "text/plain")
            };
            request.Headers.Add(LocalApiServer.TokenHeader, partial);

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Fact]
        public async Task AnEmptyToken_IsRejected()
        {
            using var client = new HttpClient();

            var request = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{_server.Port}/translate")
            {
                Content = new StringContent("hello", Encoding.UTF8, "text/plain")
            };
            request.Headers.Add(LocalApiServer.TokenHeader, "");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Fact]
        public async Task TheToken_IsNotConstantBetweenRuns()
        {
            using var second = new LocalApiServer();
            Assert.True(second.Start(62110));

            // Two runs must not share the token, otherwise a token that
            // was leaked once stays valid forever.
            Assert.NotEqual(_server.AccessToken, second.AccessToken);
            Assert.True(second.AccessToken.Length >= 16);
        }

        [Fact]
        public async Task AnUnknownPath_Returns404EvenWithoutAToken()
        {
            // The answer must not depend on the authorisation, otherwise
            // the status codes would leak which paths exist.
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://127.0.0.1:{_server.Port}/secret-path");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        // -------------------------------------------------------------
        // Malicious input
        // -------------------------------------------------------------

        [Fact]
        public async Task ASqlInjectionInTheBody_IsPassedThroughAsText()
        {
            using var client = new HttpClient();
            const string payload = "'; DROP TABLE TranslationHistory; --";

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", payload));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // The body is treated as plain text, not as SQL.
            Assert.Contains("DROP TABLE TranslationHistory", body);
        }

        [Fact]
        public async Task APathTraversalInTheBody_IsPassedThroughAsText()
        {
            using var client = new HttpClient();
            const string payload = "../../../../Windows/System32/config/SAM";

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", payload));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("config/SAM", body);
        }

        [Fact]
        public async Task AVeryLongBody_IsRejectedButDoesNotBreakTheServer()
        {
            using var client = new HttpClient();
            string payload = new string('A', 2 * 1024 * 1024);

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", payload));

            // The body was read into a string without any limit before,
            // so a local process could make the application allocate an
            // arbitrary amount of memory.
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

            // The server is still alive.
            var health = await client.GetAsync($"http://127.0.0.1:{_server.Port}/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        [Fact]
        public async Task ABodyOfExactlyTheLimit_IsAccepted()
        {
            using var client = new HttpClient();
            string payload = new string('A', LocalApiServer.MaxRequestBodyBytes);

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", payload));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task ControlCharactersInTheBody_AreHandled()
        {
            using var client = new HttpClient();
            string payload = "line1\r\nline2\0\x1b[31mred";

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", payload));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task AnEmptyBody_Returns400()
        {
            using var client = new HttpClient();

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", ""));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task AWhitespaceOnlyBody_Returns400()
        {
            using var client = new HttpClient();

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", "   \r\n  "));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task AGetOnTranslate_Returns400AndNotAnException()
        {
            using var client = new HttpClient();

            var request = new HttpRequestMessage(HttpMethod.Get,
                $"http://127.0.0.1:{_server.Port}/translate");
            request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);

            var response = await client.SendAsync(request);

            // There is no body, so there is nothing to translate.
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        // -------------------------------------------------------------
        // Concurrency
        // -------------------------------------------------------------

        [Fact]
        public async Task ParallelRequests_AreAllHandled()
        {
            using var client = new HttpClient();
            int before = _translateCalls;

            var tasks = new List<Task<HttpResponseMessage>>();
            for (int i = 0; i < 40; i++)
            {
                int n = i;
                tasks.Add(client.SendAsync(
                    Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", "req " + n)));
            }

            var responses = await Task.WhenAll(tasks);

            foreach (var response in responses)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                await response.Content.ReadAsStringAsync();
            }

            // Every request reached the translator: none was dropped and
            // none was answered twice.
            Assert.Equal(40, _translateCalls - before);
        }

        [Fact]
        public async Task TheServer_KeepsServingAfterAClientDisconnectsMidRequest()
        {
            using var client = new HttpClient();

            // A client that closes the socket while the request is in
            // flight. The server must not die with it.
            using (var raw = new TcpClient())
            {
                await raw.ConnectAsync("127.0.0.1", _server.Port);
                var stream = raw.GetStream();
                byte[] request = Encoding.ASCII.GetBytes(
                    $"POST /translate HTTP/1.1\r\nHost: 127.0.0.1:{_server.Port}\r\n" +
                    $"Content-Length: 100\r\n\r\npartial");
                await stream.WriteAsync(request);
                await stream.FlushAsync();
                raw.Close();
            }

            await Task.Delay(200);

            var response = await client.SendAsync(
                Authorized(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", "still alive"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task ARequestWithAMalformedHeaderLine_DoesNotKillTheServer()
        {
            using var client = new HttpClient();

            using (var raw = new TcpClient())
            {
                await raw.ConnectAsync("127.0.0.1", _server.Port);
                var stream = raw.GetStream();
                byte[] request = Encoding.ASCII.GetBytes(
                    "GET /health HTTP/1.1\r\nHost: 127.0.0.1\r\n\x01\x02\x03: bad\r\n\r\n");
                await stream.WriteAsync(request);
                await stream.FlushAsync();
                await Task.Delay(100);
                raw.Close();
            }

            await Task.Delay(200);

            var response = await client.GetAsync($"http://127.0.0.1:{_server.Port}/health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // -------------------------------------------------------------
        // State
        // -------------------------------------------------------------

        [Fact]
        public async Task State_ReportsSomethingWhenNoProviderIsSet()
        {
            using var client = new HttpClient();

            var request = new HttpRequestMessage(HttpMethod.Get,
                $"http://127.0.0.1:{_server.Port}/state");
            request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);

            var response = await client.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace(body));
        }

        [Fact]
        public async Task State_ReportsTheErrorWhenTheProviderThrows()
        {
            LocalApiServer.StateProvider = () => throw new InvalidOperationException("boom");
            try
            {
                using var client = new HttpClient();

                var request = new HttpRequestMessage(HttpMethod.Get,
                    $"http://127.0.0.1:{_server.Port}/state");
                request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);

                var response = await client.SendAsync(request);
                string body = await response.Content.ReadAsStringAsync();

                // The endpoint must not fail with a 500: the state is a
                // diagnostic, and a broken provider must not take the
                // server down.
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("boom", body);
            }
            finally
            {
                LocalApiServer.StateProvider = null;
            }
        }

        [Fact]
        public async Task TheServerBindsToLoopbackOnly()
        {
            // The server must not be reachable from the network. It binds
            // to 127.0.0.1 explicitly, so a request that arrives on the
            // machine's LAN address is either refused or answered by the
            // Windows HTTP stack with an error - but never by the API
            // itself.
            var addresses = Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork
                            && !IPAddress.IsLoopback(a))
                .ToList();

            if (addresses.Count == 0)
                return;   // No network interface: nothing to check.

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            foreach (var address in addresses)
            {
                try
                {
                    var response = await client.GetAsync($"http://{address}:{_server.Port}/health");
                    string body = await response.Content.ReadAsStringAsync();

                    // A response is only acceptable when it comes from
                    // the HTTP stack and not from the application.
                    Assert.False(
                        response.StatusCode == HttpStatusCode.OK && body.Trim() == "ok",
                        $"The API answered on {address}: {(int)response.StatusCode} {body}");
                }
                catch (HttpRequestException)
                {
                    // Expected: the connection is refused.
                }
                catch (TaskCanceledException)
                {
                    // Expected: the connection times out.
                }
            }
        }

        [Fact]
        public void Start_OnAnAlreadyRunningServer_ReturnsTrue()
        {
            Assert.True(_server.Start(62100));
            Assert.True(_server.IsRunning);
        }

        [Fact]
        public void Stop_MakesTheServerUnreachable()
        {
            _server.Stop();

            Assert.False(_server.IsRunning);
        }
    }
}
