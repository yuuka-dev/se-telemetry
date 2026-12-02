using BepInEx;

namespace SolarExpanseTelemetry
{
    /// <summary>
    /// プラグインのエントリポイント．
    /// 現時点では開発環境の動作確認用の骨組みのみで，テレメトリ本体（Harmony フック・HTTP 配信）は未実装．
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

        private void Awake()
        {
            Logger.LogInfo($"{PluginName} v{PluginVersion} を読み込みました．");
        }
    }
}
