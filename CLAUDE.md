# SolarExpanse-Telemetry (MVP版)

## 目的
『Solar Expanse』からゲーム内「月単位（Monthly Tick）」で各天体の資源・人口・電力を抽出し、ローカルHTTPサーバー経由でリアルタイム監視できる BepInEx 5 プラグインおよび単一HTML WebUIの **MVP（最小動作版）** を作成する。

## 制約・技術選定（枯れた安定技術・半減期重視）
- **ライセンス:** MIT License（ルートに `LICENSE` を作成）
- **言語:** ソースコード内のコメント、ログはすべて**日本語**で記述すること。ただし"README.md"については英語版，日本語版の２つを用意する
- **ターゲット:** `.NET Framework 4.7.2` / BepInEx 5 + HarmonyX
- **禁止事項:** `System.Text.Json` や `Newtonsoft.Json` 等の外部NuGetパッケージは **Dependency Hell 回避のため使用禁止**。`StringBuilder` による手動JSON生成、または `UnityEngine.JsonUtility` のみ使用すること。
- **パス管理:** ゲームパスは `.gitignore` 対象の `Local.props` から読み込み、未存在時は `C:\Program Files (x86)\Steam\steamapps\common\Solar Expanse` にフォールバックする。`*.dll` は絶対にGit追跡しないこと。

## MVP実装仕様（Phase 1）
1. **DLL解析とフック:**
   - `Solar Expanse_Data/Managed/Assembly-CSharp.dll` を解析し、全天体（Planet / Asteroid）のリストと、各天体のリソース・人口・電力フィールド、および「月経過（Month Tick）」処理を特定する。
   - ベータ更新耐性のため `HarmonyLib.AccessTools` でNull安全に取得すること。
2. **ロックフリーHTTP配信:**
   - `System.Net.HttpListener` をポート `8765` で起動（`Access-Control-Allow-Origin: *` 必須）。
   - メインスレッドの月次Tick `[HarmonyPostfix]` 内で最新JSON文字列を生成し、`private volatile string _latestJson` に代入するだけにする（HTTPスレッドからUnityオブジェクトへ直接触らないこと）。
3. **最小WebUI (`webui/index.html`):**
   - フレームワーク不要の素のHTML/JSで、2秒ごとに `http://localhost:8765/api/telemetry` をポーリング。
   - 天体ごとのリソース残量・前月比（$\Delta R$）・枯渇予測月数（$\text{TTL} = \text{現在庫} / |\Delta R|$）をテーブル表示し、TTLが12ヶ月未満の資源を赤くハイライトする。
4. **表示言語**
   - ゲーム内の言語設定に応じて，日本語をベースとしてゲーム内で対応している言語にすべて対応

## 調査・決定の記録
- DLL 解析の結果（月次 Tick・天体一覧・資源／人口／電力・言語の取得元）: [docs/dll-analysis.md](docs/dll-analysis.md)
- 配信する JSON の仕様（WebUI はこれだけを見る）: [docs/telemetry-api.md](docs/telemetry-api.md)
- WebUI の構成，推移のグラフで決めたこと，CSV / JSON の形式: [docs/webui.md](docs/webui.md)．グラフには同梱の Apache ECharts（`webui/vendor/`）を使い，CDN からは読まない
- テストは `dotnet test tests/SolarExpanseTelemetry.Tests`．Unity / BepInEx に依存しない `Telemetry/` と `Http/` だけが対象で，ゲーム本体が無くても動く
- WebUI のテストは `node --test tests/webui/telemetry-logic.test.mjs`（npm の依存なし）．`webui/index.html` のうち，計算だけを置いた `<script id="telemetry-logic">` が対象．DOM に触る処理はそこに書かない