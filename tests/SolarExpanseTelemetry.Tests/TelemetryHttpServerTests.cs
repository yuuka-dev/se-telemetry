using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using SolarExpanseTelemetry.Http;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class TelemetryHttpServerTests
    {
        /// <summary>空いているポートを 1 つ探す．</summary>
        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        /// <summary>4xx / 5xx でも例外にせず応答を返す．</summary>
        private static HttpWebResponse Send(string method, string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Timeout = 5000;
            request.Proxy = null;
            try
            {
                return (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex) when (ex.Response != null)
            {
                return (HttpWebResponse)ex.Response;
            }
        }

        private static string ReadBody(HttpWebResponse response)
        {
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        [Fact]
        public void テレメトリのJSONをCORSヘッダー付きで返す()
        {
            int port = FreePort();
            const string json = "{\"name\":\"地球\"}";
            using (var server = new TelemetryHttpServer(port, () => json))
            {
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Equal("*", response.Headers["Access-Control-Allow-Origin"]);
                    Assert.Equal("no-store", response.Headers["Cache-Control"]);
                    Assert.StartsWith("application/json", response.ContentType);
                    Assert.Contains("utf-8", response.ContentType);
                    Assert.Equal(json, ReadBody(response));
                }
            }
        }

        [Fact]
        public void 提供元の値が変われば次の応答に反映される()
        {
            int port = FreePort();
            string current = "{\"n\":1}";
            using (var server = new TelemetryHttpServer(port, () => current))
            {
                server.Start();
                string url = "http://localhost:" + port + "/api/telemetry";

                using (HttpWebResponse first = Send("GET", url))
                {
                    Assert.Equal("{\"n\":1}", ReadBody(first));
                }

                current = "{\"n\":2}";

                using (HttpWebResponse second = Send("GET", url))
                {
                    Assert.Equal("{\"n\":2}", ReadBody(second));
                }
            }
        }

        [Fact]
        public void 知らないパスは404を返す()
        {
            int port = FreePort();
            using (var server = new TelemetryHttpServer(port, () => "{}"))
            {
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/nope"))
                {
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                    Assert.Equal("*", response.Headers["Access-Control-Allow-Origin"]);
                }
            }
        }

        [Fact]
        public void プリフライトのOPTIONSに204で応える()
        {
            int port = FreePort();
            using (var server = new TelemetryHttpServer(port, () => "{}"))
            {
                server.Start();

                using (HttpWebResponse response = Send("OPTIONS", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    Assert.Equal("*", response.Headers["Access-Control-Allow-Origin"]);
                    Assert.Contains("GET", response.Headers["Access-Control-Allow-Methods"]);
                    Assert.Equal("no-store", response.Headers["Cache-Control"]);
                    // 公開サイトからローカルへのアクセスを許すヘッダーは返さない
                    Assert.Null(response.Headers["Access-Control-Allow-Private-Network"]);
                }
            }
        }

        [Fact]
        public void 提供元が例外を投げても500を返して動き続ける()
        {
            int port = FreePort();
            bool fail = true;
            var errors = new List<string>();
            Func<string> provider = () =>
            {
                if (fail)
                {
                    throw new InvalidOperationException("boom");
                }
                return "{\"ok\":true}";
            };
            using (var server = new TelemetryHttpServer(port, provider, errors.Add))
            {
                server.Start();
                string url = "http://localhost:" + port + "/api/telemetry";

                using (HttpWebResponse failed = Send("GET", url))
                {
                    Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
                }
                Assert.NotEmpty(errors);

                fail = false;

                using (HttpWebResponse recovered = Send("GET", url))
                {
                    Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
                    Assert.Equal("{\"ok\":true}", ReadBody(recovered));
                }
            }
        }

        [Fact]
        public void 止めたあと同じポートで起動し直せる()
        {
            int port = FreePort();
            using (var first = new TelemetryHttpServer(port, () => "{\"n\":1}"))
            {
                first.Start();
            }

            using (var second = new TelemetryHttpServer(port, () => "{\"n\":2}"))
            {
                second.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal("{\"n\":2}", ReadBody(response));
                }
            }
        }

        [Fact]
        public void ポートが使用中なら起動時に例外を投げる()
        {
            int port = FreePort();
            using (var first = new TelemetryHttpServer(port, () => "{}"))
            using (var second = new TelemetryHttpServer(port, () => "{}"))
            {
                first.Start();

                // 呼び出し側（プラグイン）がログに出せるよう，黙って失敗しない
                Assert.ThrowsAny<Exception>(() => second.Start());
            }
        }

        [Fact]
        public void 待ち受けが想定外に止まってもStartで復旧できる()
        {
            int port = FreePort();
            var errors = new ConcurrentQueue<string>();
            using (var server = new TelemetryHttpServer(port, () => "{\"n\":1}", errors.Enqueue))
            {
                server.Start();
                Assert.True(server.IsRunning);

                // 内部のリスナーを外から閉じて，Stop を経ない想定外の停止を再現する
                FieldInfo field = typeof(TelemetryHttpServer).GetField("_listener", BindingFlags.NonPublic | BindingFlags.Instance);
                ((HttpListener)field.GetValue(server)).Close();

                // HTTP スレッドが停止に気づき，状態を片付けてエラーを通知するのを待つ
                Assert.True(SpinWait.SpinUntil(() => !server.IsRunning && !errors.IsEmpty, 5000));

                server.Start();

                Assert.True(server.IsRunning);
                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Equal("{\"n\":1}", ReadBody(response));
                }
            }
        }

        [Fact]
        public void 止めたあとはIsRunningがfalseになる()
        {
            int port = FreePort();
            var errors = new ConcurrentQueue<string>();
            var server = new TelemetryHttpServer(port, () => "{}", errors.Enqueue);
            server.Start();

            server.Stop();

            Assert.False(server.IsRunning);
            // 自分で止めたときはエラーとして通知しない
            Assert.True(errors.IsEmpty);
        }

        private static byte[] Utf8(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        [Fact]
        public void 履歴は断片をつないで返す()
        {
            int port = FreePort();
            Func<string, long?, byte[][]> history = (session, since) => new[]
            {
                Utf8("{\"samples\":["),
                Utf8("{\"name\":\"地球\"}"),
                Utf8(","),
                Utf8("{\"name\":\"月\"}"),
                Utf8("]}"),
            };
            using (var server = new TelemetryHttpServer(port, () => "{}", null, history))
            {
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/history"))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Equal("*", response.Headers["Access-Control-Allow-Origin"]);
                    Assert.Equal("no-store", response.Headers["Cache-Control"]);
                    Assert.StartsWith("application/json", response.ContentType);
                    Assert.Contains("utf-8", response.ContentType);
                    Assert.Equal("{\"samples\":[{\"name\":\"地球\"},{\"name\":\"月\"}]}", ReadBody(response));
                }
            }
        }

        [Theory]
        [InlineData("", null, null)]
        [InlineData("?since=12", null, 12L)]
        [InlineData("?session=abc&since=0", "abc", 0L)]
        [InlineData("?session=a%20b", "a b", null)]
        // 数として読めない since は，指定が無いものとして扱う（全件を返すことになる）
        [InlineData("?session=abc&since=x", "abc", null)]
        [InlineData("?session=abc&since=-1", "abc", null)]
        [InlineData("?session=abc&since=", "abc", null)]
        [InlineData("?session=abc&since=99999999999999999999", "abc", null)]
        public void 履歴の問い合わせの条件を提供元に渡す(string query, string expectedSession, long? expectedSince)
        {
            int port = FreePort();
            string gotSession = "(呼ばれていない)";
            long? gotSince = -999;
            Func<string, long?, byte[][]> history = (session, since) =>
            {
                gotSession = session;
                gotSince = since;
                return new[] { Utf8("{}") };
            };
            using (var server = new TelemetryHttpServer(port, () => "{}", null, history))
            {
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/history" + query))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                }
            }

            Assert.Equal(expectedSession, gotSession);
            Assert.Equal(expectedSince, gotSince);
        }

        [Fact]
        public void 履歴の提供元が無ければ404を返す()
        {
            int port = FreePort();
            using (var server = new TelemetryHttpServer(port, () => "{}"))
            {
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/history"))
                {
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
            }
        }

        [Fact]
        public void 履歴の提供元が例外を投げても500を返して動き続ける()
        {
            int port = FreePort();
            var errors = new List<string>();
            Func<string, long?, byte[][]> history = (session, since) =>
            {
                throw new InvalidOperationException("boom");
            };
            using (var server = new TelemetryHttpServer(port, () => "{\"ok\":true}", errors.Add, history))
            {
                server.Start();

                using (HttpWebResponse failed = Send("GET", "http://localhost:" + port + "/api/history"))
                {
                    Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
                }
                Assert.NotEmpty(errors);

                using (HttpWebResponse telemetry = Send("GET", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal(HttpStatusCode.OK, telemetry.StatusCode);
                }
            }
        }

        [Fact]
        public void 履歴はGET以外を受け付けない()
        {
            int port = FreePort();
            Func<string, long?, byte[][]> history = (session, since) => new[] { Utf8("{}") };
            using (var server = new TelemetryHttpServer(port, () => "{}", null, history))
            {
                server.Start();

                // 読み取り専用．書き込みの操作は持たせない
                using (HttpWebResponse response = Send("DELETE", "http://localhost:" + port + "/api/history"))
                {
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
            }
        }

        [Fact]
        public void Startを二度呼んでも問題ない()
        {
            int port = FreePort();
            using (var server = new TelemetryHttpServer(port, () => "{}"))
            {
                server.Start();
                server.Start();

                using (HttpWebResponse response = Send("GET", "http://localhost:" + port + "/api/telemetry"))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                }
            }
        }
    }
}
