using System;
using System.Net;
using System.Text;
using System.Threading;

namespace SolarExpanseTelemetry.Http
{
    /// <summary>
    /// テレメトリの JSON を返すだけのローカル HTTP サーバー．
    /// JSON は提供元のデリゲートから文字列で受け取る．このクラスは Unity にも BepInEx にも触らないので，
    /// 専用スレッドで動かしてもメインスレッドと競合しない．
    /// </summary>
    internal sealed class TelemetryHttpServer : IDisposable
    {
        /// <summary>テレメトリを返すパス．</summary>
        public const string TelemetryPath = "/api/telemetry";

        private readonly int _port;
        private readonly Func<string> _jsonProvider;
        private readonly Action<string> _logError;

        /// <summary>_listener と _thread を守るロック．Start / Stop と HTTP スレッドの両方から触るため．</summary>
        private readonly object _gate = new object();

        /// <summary>待ち受け中のリスナー．null なら止まっている．</summary>
        private HttpListener _listener;

        private Thread _thread;

        /// <param name="port">待ち受けるポート番号．</param>
        /// <param name="jsonProvider">最新の JSON 文字列を返すデリゲート．HTTP スレッドから呼ばれる．</param>
        /// <param name="logError">エラーの通知先．HTTP スレッドから呼ばれる．省略可．</param>
        public TelemetryHttpServer(int port, Func<string> jsonProvider, Action<string> logError = null)
        {
            if (jsonProvider == null)
            {
                throw new ArgumentNullException(nameof(jsonProvider));
            }
            _port = port;
            _jsonProvider = jsonProvider;
            _logError = logError;
        }

        /// <summary>待ち受け中か．待ち受けが想定外に止まった場合も false になる．</summary>
        public bool IsRunning
        {
            get
            {
                lock (_gate)
                {
                    return _listener != null;
                }
            }
        }

        /// <summary>
        /// 待ち受けを始める．すでに動いていれば何もしない．
        /// ポートが使用中などで始められないときは例外を投げる．止まったあとに呼べば起動し直せる．
        /// </summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_listener != null)
                {
                    return;
                }

                HttpListener listener = StartListener();
                _listener = listener;
                _thread = new Thread(() => Loop(listener))
                {
                    IsBackground = true,
                    Name = "SolarExpanseTelemetry HTTP",
                };
                _thread.Start();
            }
        }

        /// <summary>待ち受けをやめてポートを解放する．動いていなければ何もしない．</summary>
        public void Stop()
        {
            HttpListener listener;
            Thread thread;
            lock (_gate)
            {
                listener = _listener;
                thread = _thread;
                _listener = null;
                _thread = null;
            }
            if (listener == null)
            {
                return;
            }

            // 閉じると，待機中の GetContext が例外で抜けてスレッドが終わる
            CloseQuietly(listener);

            // ロックの外で待つ（HTTP スレッドが終了処理でロックを取りに来ても詰まらないように）
            if (thread != null && thread != Thread.CurrentThread)
            {
                thread.Join(1000);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private HttpListener StartListener()
        {
            // ブラウザが localhost と 127.0.0.1 のどちらで来ても応えられるよう，両方で待ち受ける
            HttpListener listener = CreateListener(includeLoopbackAddress: true);
            try
            {
                listener.Start();
                return listener;
            }
            catch (Exception ex)
            {
                // 失敗したリスナーは必ず閉じる（閉じないとソケットが残る）
                CloseQuietly(listener);
                if (!(ex is HttpListenerException))
                {
                    throw;
                }
            }

            // 127.0.0.1 の登録に管理者権限が要る環境がある．その場合は localhost だけで待ち受ける．
            // ポートが使用中のときはこちらも失敗し，例外が呼び出し側に伝わる
            listener = CreateListener(includeLoopbackAddress: false);
            try
            {
                listener.Start();
                return listener;
            }
            catch (Exception)
            {
                CloseQuietly(listener);
                throw;
            }
        }

        private HttpListener CreateListener(bool includeLoopbackAddress)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://localhost:" + _port + "/");
            if (includeLoopbackAddress)
            {
                listener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
            }
            return listener;
        }

        private static void CloseQuietly(HttpListener listener)
        {
            try
            {
                listener.Close();
            }
            catch (Exception)
            {
                // すでに閉じられている場合は何もしなくてよい
            }
        }

        private void Loop(HttpListener listener)
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = listener.GetContext();
                }
                catch (Exception ex)
                {
                    // Stop で閉じられたのなら _listener はもう別物（null）になっている．
                    // まだ自分が現役なら想定外の停止なので，Start で起動し直せるよう状態を片付ける
                    bool unexpected;
                    lock (_gate)
                    {
                        unexpected = ReferenceEquals(_listener, listener);
                        if (unexpected)
                        {
                            _listener = null;
                            _thread = null;
                        }
                    }
                    if (unexpected)
                    {
                        CloseQuietly(listener);
                        Report("HTTP の待ち受けが止まりました: " + ex.Message);
                    }
                    return;
                }

                try
                {
                    Handle(context);
                }
                catch (Exception ex)
                {
                    // 相手が途中で切断しただけ，という場合もある．サーバーは止めない
                    Report("HTTP リクエストの処理に失敗しました: " + ex.Message);
                }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            try
            {
                // WebUI をローカルファイルとして開いた場合でも読めるよう，どのオリジンからでも許可する（CLAUDE.md の要件）．
                // その代わり，同じ PC のブラウザで開いている任意のページからも読める．
                // 返すのはゲームのテレメトリだけで，書き込みの操作は持たせないこと．
                response.AddHeader("Access-Control-Allow-Origin", "*");
                // 値は月ごとに変わるので，どの応答もキャッシュさせない
                response.AddHeader("Cache-Control", "no-store");

                if (request.HttpMethod == "OPTIONS")
                {
                    // Access-Control-Allow-Private-Network は付けない．
                    // 付けると，公開サイトからローカルへのアクセスをブラウザが止める仕組みをわざわざ解除してしまう
                    response.AddHeader("Access-Control-Allow-Methods", "GET, OPTIONS");
                    response.AddHeader("Access-Control-Allow-Headers", "*");
                    response.StatusCode = 204;
                    return;
                }

                if (request.HttpMethod == "GET" && request.Url.AbsolutePath == TelemetryPath)
                {
                    string json;
                    try
                    {
                        json = _jsonProvider() ?? "{}";
                    }
                    catch (Exception ex)
                    {
                        Report("JSON の取得に失敗しました: " + ex.Message);
                        WriteJson(response, 500, "{\"error\":\"internal error\"}");
                        return;
                    }
                    WriteJson(response, 200, json);
                    return;
                }

                WriteJson(response, 404, "{\"error\":\"not found\"}");
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch (Exception)
                {
                    // 相手が先に切断していると Close が失敗するが，できることは無い
                }
            }
        }

        private static void WriteJson(HttpListenerResponse response, int statusCode, string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = body.Length;
            response.OutputStream.Write(body, 0, body.Length);
        }

        private void Report(string message)
        {
            Action<string> log = _logError;
            if (log == null)
            {
                return;
            }
            try
            {
                log(message);
            }
            catch (Exception)
            {
                // ログの出力先が壊れていても，サーバーは巻き添えにしない
            }
        }
    }
}
