using System;
using System.Reflection;
using HarmonyLib;
using SolarExpanseTelemetry.Telemetry;

namespace SolarExpanseTelemetry.GameAccess
{
    /// <summary>
    /// 建設費などの一時的な出入りを数える Harmony パッチ．
    ///
    /// ゲームは施設や宇宙船の建設費を ObjectInfoData.RemoveResource(ResourcePrice) で払い，
    /// 取り消しや解体の払い戻しを ObjectInfoData.AddResources(ResourcePrice) で戻す．
    /// 毎日・毎月続く生産や消費はこの 2 つを通らないので，ここで在庫が変わったぶんだけを
    /// 「一時的な出入り」として台帳に貯める（経路の調査は docs/dll-analysis.md の 8 節）．
    ///
    /// 呼び出しの前後で在庫を見比べるだけで，ゲームの状態は書き換えない．
    /// </summary>
    internal static class OneOffPatch
    {
        private static GameReader _reader;
        private static OneOffLedger _ledger;
        private static Action<string> _logError;
        private static bool _errorLogged;

        /// <summary>
        /// パッチを適用する．
        /// </summary>
        /// <returns>フックできたメソッドの数．<see cref="GameReader.OneOffMethodCount"/> と同じならすべて成功．</returns>
        public static int Apply(Harmony harmony, GameReader reader, OneOffLedger ledger, Action<string> logError)
        {
            if (reader == null || ledger == null)
            {
                return 0;
            }

            _reader = reader;
            _ledger = ledger;
            _logError = logError;

            int patched = 0;
            foreach (MethodInfo method in reader.OneOffMethods)
            {
                harmony.Patch(
                    method,
                    prefix: new HarmonyMethod(typeof(OneOffPatch), nameof(Prefix)),
                    postfix: new HarmonyMethod(typeof(OneOffPatch), nameof(Postfix)));
                patched++;
            }
            return patched;
        }

        // __state の型は object にしておく．非公開の型を使うと，Harmony が生成するコードから見えない環境がある
        private static void Prefix(object __instance, out object __state)
        {
            __state = null;
            try
            {
                __state = _reader.CaptureStock(__instance);
            }
            catch (Exception ex)
            {
                LogOnce(ex);
            }
        }

        private static void Postfix(object __state)
        {
            if (__state == null)
            {
                return;
            }
            try
            {
                _reader.RecordStockChanges(__state, _ledger);
            }
            catch (Exception ex)
            {
                LogOnce(ex);
            }
        }

        /// <summary>ゲームの処理の途中なので，例外は外に出さず 1 回だけログに出す．</summary>
        private static void LogOnce(Exception ex)
        {
            if (_errorLogged)
            {
                return;
            }
            _errorLogged = true;
            if (_logError != null)
            {
                _logError("一時的な出入りの記録に失敗しました（以後は同じエラーを表示しません）: " + ex);
            }
        }
    }
}
