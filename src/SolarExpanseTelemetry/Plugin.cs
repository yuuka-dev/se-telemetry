using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using SolarExpanseTelemetry.GameAccess;
using SolarExpanseTelemetry.Http;
using SolarExpanseTelemetry.Telemetry;

namespace SolarExpanseTelemetry
{
    /// <summary>
    /// プラグインのエントリポイント．
    /// 月次 Tick のたびにテレメトリを JSON にし，ローカル HTTP サーバーから配信する．
    ///
    /// スレッドの分担:
    /// - メインスレッド: ゲームのオブジェクトを読み，JSON 文字列を作って <see cref="_latestJson"/> に代入する．
    ///   同じ JSON を履歴（<see cref="_samples"/>）にも足す．
    /// - HTTP スレッド: <see cref="_latestJson"/> と履歴を読んで返すだけ．Unity のオブジェクトには触らない．
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        /// <summary>プラグインの一意な識別子．設定ファイル名にも使われるため，公開後は変更しないこと．</summary>
        public const string PluginGuid = "yuuka-overdose.se-telemetry";

        /// <summary>BepInEx のログに表示される名前．</summary>
        public const string PluginName = "SolarExpanse-Telemetry";

        /// <summary>プラグインのバージョン．csproj の Version と揃えること．</summary>
        public const string PluginVersion = "0.1.0";

        private const int DefaultPort = 8765;

        /// <summary>採取の失敗をログに出す種類の上限．これを超えたら新しい種類でも出さない．</summary>
        private const int MaxCaptureErrorKinds = 20;

        /// <summary>最新のテレメトリ．メインスレッドが代入し，HTTP スレッドが読む．まだ無ければ null．</summary>
        private volatile string _latestJson;

        /// <summary>まだ 1 度も採取していないときに返す JSON．</summary>
        private string _waitingJson;

        private readonly SnapshotHistory _history = new SnapshotHistory();

        /// <summary>
        /// これまでに配信したテレメトリ（/api/history で返す履歴）．
        /// Awake で作り，以後は差し替えない．メモリの上にだけ持ち，セーブデータには書かない．
        /// </summary>
        private SampleLog _samples;

        /// <summary>建設費などの一時的な出入り．前回の採取から今回までのぶんを貯める．</summary>
        private readonly OneOffLedger _oneOff = new OneOffLedger();

        /// <summary>一時的な出入りを追跡できているか．できていなければ JSON の oneOff は null にする．</summary>
        private bool _oneOffTracking;

        private GameReader _reader;
        private Harmony _harmony;
        private TelemetryHttpServer _server;
        private bool _firstCaptureLogged;
        private bool _serverStartErrorLogged;
        private readonly HashSet<string> _captureErrors = new HashSet<string>();

        private void Awake()
        {
            ConfigEntry<int> port = Config.Bind(
                "Http",
                "Port",
                DefaultPort,
                "テレメトリを配信するローカル HTTP サーバーのポート番号．変更した場合は WebUI 側の接続先も合わせること．");

            ConfigEntry<int> historyCapacity = Config.Bind(
                "History",
                "Capacity",
                SampleLog.DefaultCapacity,
                "グラフ用に覚えておく記録の件数の上限（ゲーム内の 1 か月で 1 件）．超えたぶんは古いものから捨てる．"
                + "記録はメモリの上にだけ持ち，ゲームを閉じると消える．"
                + $"指定できるのは {SampleLog.MinCapacity}〜{SampleLog.MaxCapacity}．");

            _waitingJson = TelemetryJsonWriter.WriteWaiting(PluginVersion);
            _samples = new SampleLog(historyCapacity.Value, PluginVersion);

            // ここから先はどこで失敗しても，HTTP サーバーの起動までは進める（待機中の JSON は返せる）
            try
            {
                _reader = new GameReader(message => Logger.LogWarning(message));
                if (_reader.MissingMembers.Count == 0)
                {
                    Logger.LogInfo("ゲーム側の型・メンバーをすべて解決しました．");
                }
                else
                {
                    Logger.LogWarning(
                        "ゲーム側で見つからなかった型・メンバーがあります（ゲームの更新で変わった可能性があります）: "
                        + string.Join(", ", _reader.MissingMembers));
                }
            }
            catch (Exception ex)
            {
                _reader = null;
                Logger.LogError("ゲーム側の型の解決に失敗しました．テレメトリは更新されません: " + ex);
            }

            _harmony = new Harmony(PluginGuid);
            try
            {
                if (MonthTickPatch.Apply(_harmony, _reader, Capture, message => Logger.LogError(message)))
                {
                    Logger.LogInfo("月次 Tick にフックしました．");
                }
                else
                {
                    Logger.LogError("月次 Tick のフック先が見つかりません．テレメトリは更新されません．");
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("月次 Tick へのフックに失敗しました．テレメトリは更新されません: " + ex);
            }

            // 建設費の追跡は付加的な機能．失敗しても在庫の配信は続ける
            try
            {
                int patched = OneOffPatch.Apply(_harmony, _reader, _oneOff, message => Logger.LogError(message));
                _oneOffTracking = patched == GameReader.OneOffMethodCount;
                if (_oneOffTracking)
                {
                    Logger.LogInfo("建設費などの一時的な出入りを追跡します．");
                }
                else
                {
                    Logger.LogWarning("建設費の支払い処理が見つからないため，一時的な出入りは追跡しません（残り月数に建設費が混ざります）．");
                }
            }
            catch (Exception ex)
            {
                _oneOffTracking = false;
                Logger.LogError("建設費の追跡のフックに失敗しました．一時的な出入りは追跡しません: " + ex);
            }

            _server = new TelemetryHttpServer(
                port.Value,
                () => _latestJson ?? _waitingJson,
                message => Logger.LogError(message),
                (session, since) => _samples.BuildResponse(session, since));
            try
            {
                _server.Start();
                Logger.LogInfo($"HTTP サーバーを起動しました: http://localhost:{port.Value}{TelemetryHttpServer.TelemetryPath}");
            }
            catch (Exception ex)
            {
                // ポートが使用中など．採取のたびに起動し直しを試すので，原因が解消すれば復旧する
                _serverStartErrorLogged = true;
                Logger.LogError($"HTTP サーバーを起動できませんでした（ポート {port.Value}）: {ex.Message}");
            }
        }

        /// <summary>
        /// HTTP サーバーが止まっていたら起動し直す．
        /// 起動時にポートが使えなかった場合と，待ち受けが想定外に止まった場合の両方を拾う．
        /// </summary>
        private void EnsureServerRunning()
        {
            if (_server == null || _server.IsRunning)
            {
                return;
            }
            try
            {
                _server.Start();
                _serverStartErrorLogged = false;
                Logger.LogInfo("HTTP サーバーを起動し直しました．");
            }
            catch (Exception ex)
            {
                // 採取のたびに試すので，同じ失敗は 1 回だけ出す
                if (!_serverStartErrorLogged)
                {
                    _serverStartErrorLogged = true;
                    Logger.LogError("HTTP サーバーを起動し直せませんでした: " + ex.Message);
                }
            }
        }

        private void OnDestroy()
        {
            if (_server != null)
            {
                _server.Dispose();
                _server = null;
            }
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
            }
        }

        /// <summary>
        /// テレメトリを採取して配信用の JSON を差し替える．月次 Tick の Postfix からメインスレッドで呼ばれる．
        /// ゲームの FixedUpdate の中で動くので，例外は外に出さない．
        /// </summary>
        /// <returns>天体を 1 つ以上採取できたら true．false を返すと，呼び出し元が間隔を空けてやり直す．</returns>
        private bool Capture(CaptureRequest request)
        {
            try
            {
                EnsureServerRunning();
                return CaptureCore(request);
            }
            catch (Exception ex)
            {
                // 同じ失敗を毎回出すとログが埋まるので，内容ごとに 1 回だけ出す
                string key = ex.GetType().FullName + ": " + ex.Message;
                if (_captureErrors.Count < MaxCaptureErrorKinds && _captureErrors.Add(key))
                {
                    Logger.LogError("テレメトリの採取に失敗しました: " + ex);
                }
                return false;
            }
        }

        private bool CaptureCore(CaptureRequest request)
        {
            if (request.IsNewSession)
            {
                // 別のセーブに切り替わった．前のセーブの値を見せ続けないよう，いったん待機中に戻す
                _history.Reset();
                _latestJson = null;
                // 前のセーブで貯めたぶんと，ロード中の出入りは数えない
                _oneOff.Clear();
                // 別のセーブの記録がグラフに混ざらないよう，履歴も最初からにする
                _samples.Clear();
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            TelemetrySnapshot snapshot = _reader.Read(request.TimeController, _oneOffTracking ? _oneOff : null);
            bool empty = snapshot.Bodies.Count == 0;

            // 天体が 1 つも採れないのは，ロード直後で生成が終わっていないなど一時的な場合が多い．
            // 空のまま反映すると前回値が消えて翌月の ΔR が出せなくなるので，履歴にも配信にも反映せずやり直しを待つ．
            // 月次 Tick で最後までやり直しても空だったときだけ，実際に拠点が無いとみなして空を配信する
            if (empty && !(request.IsMonthTick && request.IsLastAttempt))
            {
                return false;
            }

            snapshot.MonthTick = request.IsMonthTick;
            _history.Apply(snapshot);
            // 前回値が今回の量に進んだので，台帳もここで空にして同じ区切りにそろえる
            // （値はスナップショットに写してある）．このあとの JSON 化で失敗しても，期間はずれない．
            // 上で配信を見送ったとき（天体が空）は空にせず，やり直しの採取に持ち越す
            _oneOff.Clear();
            string json = TelemetryJsonWriter.Write(snapshot, PluginVersion);
            // 配信する内容をそのまま履歴にも残す．履歴に足してから，最新として差し替える．
            // 逆の順にすると，最新を見て履歴を取りに来た WebUI に，その月がまだ入っていない履歴を返す瞬間ができる
            _samples.Append(snapshot.Sequence, snapshot.GameDate, json);
            _latestJson = json;
            stopwatch.Stop();

            if (!_firstCaptureLogged && !empty)
            {
                _firstCaptureLogged = true;
                Logger.LogInfo($"最初のテレメトリを採取しました（天体 {snapshot.Bodies.Count} 個，{stopwatch.ElapsedMilliseconds} ms）．");
            }
            else
            {
                Logger.LogDebug($"テレメトリを採取しました（天体 {snapshot.Bodies.Count} 個，{stopwatch.ElapsedMilliseconds} ms）．");
            }
            return !empty;
        }
    }
}
