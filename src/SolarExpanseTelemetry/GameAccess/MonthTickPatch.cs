using System;
using HarmonyLib;

namespace SolarExpanseTelemetry.GameAccess
{
    /// <summary>採取の依頼 1 回ぶんの内容．</summary>
    internal struct CaptureRequest
    {
        /// <summary>ゲームの TimeController．</summary>
        public object TimeController;

        /// <summary>月次 Tick がきっかけなら true．ロード直後の採取なら false．</summary>
        public bool IsMonthTick;

        /// <summary>別のセーブに切り替わってから，まだ 1 度も採取に成功していないなら true．</summary>
        public bool IsNewSession;

        /// <summary>これで採れなければあきらめる，最後の試行なら true．</summary>
        public bool IsLastAttempt;
    }

    /// <summary>
    /// 月次 Tick を検出する Harmony パッチ．
    ///
    /// TimeController.DoThePeriodicEvents は FixedUpdate のたびに呼ばれ，月の境界を越えたときだけ
    /// 月次の処理を走らせて「次の月境界」（nextMonth）を 1 か月進める．
    /// そこで，呼び出しの前後で nextMonth を比べ，変わっていたら月次 Tick があったと判断する．
    /// Postfix で検出するので，ゲーム側の月次処理がすべて終わったあとの値を読める．
    ///
    /// ゲームをロードした直後は月が変わるまで何も出せないので，ロード直後にも採取を頼む．
    /// 採取に失敗したとき（天体の生成が終わっていない，など）は，間隔を空けて数回やり直す．
    /// </summary>
    internal static class MonthTickPatch
    {
        /// <summary>採取を頼むデリゲート．天体を 1 つ以上採取できたら true を返す．</summary>
        public delegate bool CaptureHandler(CaptureRequest request);

        /// <summary>
        /// 採取どうしの最短間隔（実時間）．
        /// ゲームを高速で進めると月次 Tick が立て続けに来るので，全天体の読み取りが重ならないよう間引く．
        /// 間引いても，前回値との差と日付は JSON に入るので整合は崩れない．
        /// </summary>
        private const float MinCaptureIntervalSeconds = 0.5f;

        /// <summary>採取に失敗したあと，次に試すまでの間隔（実時間）．</summary>
        private const float RetryIntervalSeconds = 1f;

        /// <summary>ロード直後の採取を試す回数．天体の生成が終わるのを待つため多めにする．</summary>
        private const int NewSessionMaxAttempts = 30;

        /// <summary>月次 Tick の採取を試す回数．</summary>
        private const int MonthTickMaxAttempts = 3;

        private static GameReader _reader;
        private static CaptureHandler _capture;
        private static Action<string> _logError;
        private static bool _errorLogged;

        /// <summary>最後に見た TimeController．作り直されたことを検出するのに使う．</summary>
        private static WeakReference _lastTimeController;

        /// <summary>前回の Postfix の時点での nextMonth．</summary>
        private static DateTime _lastNextMonth;

        private static bool _hasLastNextMonth;

        /// <summary>別のセーブに切り替わってから，まだ採取に成功していない．</summary>
        private static bool _newSession;

        /// <summary>月次 Tick があったが，まだ採取に成功していない．</summary>
        private static bool _monthTickPending;

        /// <summary>残りの試行回数．0 なら採取を頼まない．</summary>
        private static int _attemptsLeft;

        /// <summary>次に採取を試してよい時刻（Time.unscaledTime）．</summary>
        private static float _nextAttemptAt;

        /// <summary>
        /// パッチを適用する．フック先が見つからないときは何もせず false を返す．
        /// </summary>
        public static bool Apply(Harmony harmony, GameReader reader, CaptureHandler capture, Action<string> logError)
        {
            if (reader == null || !reader.CanHookMonthTick)
            {
                return false;
            }

            _reader = reader;
            _capture = capture;
            _logError = logError;

            harmony.Patch(
                reader.PeriodicEventsMethod,
                prefix: new HarmonyMethod(typeof(MonthTickPatch), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(MonthTickPatch), nameof(Postfix)));
            return true;
        }

        private static void Prefix(object __instance, out DateTime __state)
        {
            __state = _reader.ReadNextMonth(__instance);
        }

        private static void Postfix(object __instance, DateTime __state)
        {
            try
            {
                Detect(__instance, __state);
            }
            catch (Exception ex)
            {
                // ゲームの FixedUpdate の中なので，例外を外に出してゲームを止めない．
                // 採取そのものの失敗は依頼先が処理するので，ここに来るのは想定外の場合だけ
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    if (_logError != null)
                    {
                        _logError("月次 Tick の検出に失敗しました（以後は同じエラーを表示しません）: " + ex);
                    }
                }
            }
        }

        private static void Detect(object timeController, DateTime nextMonthBefore)
        {
            DateTime nextMonthAfter = _reader.ReadNextMonth(timeController);

            // 別のセーブに切り替わったかを 2 通りで見る．
            // 1. TimeController が作り直された
            // 2. 前回の呼び出しのあとに，DoThePeriodicEvents の外で nextMonth が書き換えられた
            //    （ゲームはロード時に月境界を設定し直す）
            bool instanceChanged = _lastTimeController == null || !ReferenceEquals(_lastTimeController.Target, timeController);
            bool timeBaseChanged = _hasLastNextMonth && nextMonthBefore != _lastNextMonth;
            if (instanceChanged || timeBaseChanged)
            {
                _lastTimeController = new WeakReference(timeController);
                _newSession = true;
                _monthTickPending = false;
                _attemptsLeft = NewSessionMaxAttempts;
            }
            _lastNextMonth = nextMonthAfter;
            _hasLastNextMonth = true;

            if (nextMonthAfter != nextMonthBefore)
            {
                _monthTickPending = true;
                _attemptsLeft = Math.Max(_attemptsLeft, MonthTickMaxAttempts);
            }

            if (_attemptsLeft <= 0)
            {
                return;
            }
            float now = UnityEngine.Time.unscaledTime;
            if (now < _nextAttemptAt)
            {
                return;
            }

            _attemptsLeft--;
            bool captured = _capture(new CaptureRequest
            {
                TimeController = timeController,
                IsMonthTick = _monthTickPending,
                IsNewSession = _newSession,
                IsLastAttempt = _attemptsLeft == 0,
            });

            if (captured)
            {
                _newSession = false;
                _monthTickPending = false;
                _attemptsLeft = 0;
                _nextAttemptAt = now + MinCaptureIntervalSeconds;
                return;
            }

            _nextAttemptAt = now + RetryIntervalSeconds;
            if (_attemptsLeft == 0)
            {
                // あきらめる．_newSession は残し，次に採取できたときに前回値を捨てさせる
                _monthTickPending = false;
            }
        }
    }
}
