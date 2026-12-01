using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Checks that the local API server cannot be reached from outside
    /// the machine.
    ///
    /// The server registers the prefix "http://127.0.0.1:port/", so
    /// Windows' HTTP stack only routes requests whose Host header
    /// matches the loopback address. A request that arrives on the
    /// network address is answered by HTTP.sys itself, and the question
    /// is whether it is answered with the API of the application or only
    /// with an error.
    /// </summary>
    public class LocalApiServerNetworkExposureTests : IDisposable
    {
        private readonly LocalApiServer _server = new();

        public LocalApiServerNetworkExposureTests()
        {
            _server.TranslateRequested += async text => "TRANSLATED: " + text;
            Assert.True(_server.Start(62200));
        }

        public void Dispose()
        {
            _server.Dispose();
        }

        [Fact]
        public async Task TheApiIsNotServedOnTheNetworkAddress()
        {
            var addresses = Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork
                            && !IPAddress.IsLoopback(a))
                .ToList();

            if (addresses.Count == 0)
                return;   // No network interface: nothing to check.

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

            foreach (var address in addresses)
            {
                string body;
                HttpStatusCode status;

                try
                {
                    var response = await client.GetAsync($"http://{address}:{_server.Port}/health");
                    status = response.StatusCode;
                    body = await response.Content.ReadAsStringAsync();
                }
                catch (HttpRequestException)
                {
                    // The connection was refused: the port is not open
                    // on the network interface at all.
                    continue;
                }
                catch (TaskCanceledException)
                {
                    continue;
                }

                // The API answered. That is only acceptable if the
                // answer is the HTTP stack rejecting the wrong host -
                // the API itself must not answer.
                Assert.False(
                    body.Trim() == "ok" && status == HttpStatusCode.OK,
                    $"The API answered on the network address {address}: "
                    + $"{(int)status} {status} body=[{body}]");

                // The token protected endpoints must not work either.
                try
                {
                    var translate = await client.PostAsync(
                        $"http://{address}:{_server.Port}/translate",
                        new StringContent("secret", System.Text.Encoding.UTF8, "text/plain"));
                    string translateBody = await translate.Content.ReadAsStringAsync();

                    Assert.DoesNotContain("TRANSLATED", translateBody);
                }
                catch (HttpRequestException)
                {
                    // The Windows HTTP stack closed the connection
                    // because the host does not match the registered
                    // prefix. That is exactly the expected behaviour.
                }
                catch (TaskCanceledException)
                {
                }
            }
        }

        [Fact]
        public async Task TheApiWorksOnTheLoopbackAddress()
        {
            // The counterpart of the test above: the server has to work
            // on the loopback address, otherwise the protection would be
            // useless.
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://127.0.0.1:{_server.Port}/health");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("ok", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task TheApiDoesNotLeakTheTranslationOnTheNetworkAddress()
        {
            var addresses = Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork
                            && !IPAddress.IsLoopback(a))
                .ToList();

            if (addresses.Count == 0)
                return;

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

            foreach (var address in addresses)
            {
                var request = new HttpRequestMessage(HttpMethod.Post,
                    $"http://{address}:{_server.Port}/translate")
                {
                    Content = new StringContent("secret", System.Text.Encoding.UTF8, "text/plain")
                };
                request.Headers.Add(LocalApiServer.TokenHeader, _server.AccessToken);

                try
                {
                    var response = await client.SendAsync(request);
                    string body = await response.Content.ReadAsStringAsync();

                    Assert.DoesNotContain("TRANSLATED", body);
                }
                catch (HttpRequestException)
                {
                    // Expected: the connection is refused.
                }
                catch (TaskCanceledException)
                {
                }
            }
        }
    }
}
