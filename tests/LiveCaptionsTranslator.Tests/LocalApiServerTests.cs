using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for the local HTTP API, the "external invocation" feature
    /// that lets other programs request a translation.
    /// </summary>
    public class LocalApiServerTests : IDisposable
    {
        private readonly LocalApiServer _server = new();

        public LocalApiServerTests()
        {
            // Use a high port range to avoid clashing with a running app.
            _server.TranslateRequested += async text =>
            {
                await Task.Yield();
                return "TRANSLATED: " + text;
            };

            Assert.True(_server.Start(61900));
        }

        public void Dispose()
        {
            _server.Dispose();
        }

        [Fact]
        public async Task Post_TranslatesRequestBody()
        {
            using var client = new HttpClient();

            var response = await client.SendAsync(
                MakeAuthorizedRequest(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/", "hello world"));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("TRANSLATED: hello world", body);
        }

        [Fact]
        public async Task Post_TranslateEndpointWorksToo()
        {
            using var client = new HttpClient();

            var response = await client.SendAsync(
                MakeAuthorizedRequest(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/translate", "another phrase"));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("TRANSLATED: another phrase", body);
        }

        [Fact]
        public async Task Post_WithoutTokenIsRejected()
        {
            using var client = new HttpClient();
            var content = new StringContent("hello world", Encoding.UTF8, "text/plain");

            var response = await client.PostAsync($"http://127.0.0.1:{_server.Port}/", content);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Fact]
        public async Task Post_WithWrongTokenIsRejected()
        {
            using var client = new HttpClient();
            var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/")
            {
                Content = new StringContent("hello world", Encoding.UTF8, "text/plain")
            };
            request.Headers.Add(LocalApiServer.TokenHeader, "not-the-token");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Fact]
        public async Task Get_HealthDoesNotNeedAToken()
        {
            using var client = new HttpClient();

            string response = await client.GetStringAsync($"http://127.0.0.1:{_server.Port}/health");

            Assert.Equal("ok", response);
        }

        [Fact]
        public async Task Get_UnknownPathReturns404()
        {
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://127.0.0.1:{_server.Port}/nope");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task Post_EmptyBodyReturns400()
        {
            using var client = new HttpClient();

            var response = await client.SendAsync(
                MakeAuthorizedRequest(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/", ""));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        /// <summary>
        /// Builds a request that carries the access token.
        /// </summary>
        private HttpRequestMessage MakeAuthorizedRequest(HttpMethod method, string url, string body)
        {
            var request = new HttpRequestMessage(method, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/plain")
            };
            request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);
            return request;
        }

        [Fact]
        public void Server_ReportsItsPort()
        {
            Assert.True(_server.Port >= 61900);
            Assert.True(_server.IsRunning);
        }

        [Fact]
        public async Task Server_FallsBackWhenThePortIsTaken()
        {
            // Occupy a port and let the server try to use it.
            var blocker = new System.Net.Sockets.TcpListener(
                System.Net.IPAddress.Loopback, 61950);
            blocker.Start();
            try
            {
                using var server = new LocalApiServer();
                server.TranslateRequested += async text =>
                {
                    await Task.Yield();
                    return "TRANSLATED: " + text;
                };

                Assert.True(server.Start(61950));

                // The blocked port must not be used: HttpListener would
                // have "succeeded" while actually routing every request
                // to the other program.
                Assert.NotEqual(61950, server.Port);

                // And the fallback port has to work.
                using var client = new HttpClient();
                string body = await client.GetStringAsync(
                    $"http://127.0.0.1:{server.Port}/health");
                Assert.Equal("ok", body);
            }
            finally
            {
                blocker.Stop();
            }
        }
    }
}
