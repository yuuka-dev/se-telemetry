# Assembly-CSharp.dll 解析メモ

Phase 1 の「DLL 解析とフック」のために，ゲーム本体の `Assembly-CSharp.dll` をデコンパイルして調べた結果．
ここに書くのは型・メンバーの名前と役割だけで，ゲーム本体のコードは載せない（デコンパイル結果は `decompiled/` に出力し，追跡対象外）．

## 解析対象

| 項目 | 値 |
|---|---|
| 解析日 | 2026-12-02 |
| ファイル | `Solar Expanse_Data/Managed/Assembly-CSharp.dll` |
| サイズ / 更新日時 | 3,462,144 bytes / 2026-12-02 05:28:20 |
| SHA-256（先頭 16 桁） | `689DA75AE046FE09` |
| Unity / BepInEx | 2022.3.22f1（Mono） / 5.4.21.0（HarmonyX 2.9.0） |

ゲームが更新されたら，このメモの名前が今も存在するかを確かめ直すこと．
型名・メンバー名は難読化されていない．

### 再現手順

```powershell
dotnet tool restore
$m = '<GamePath>\Solar Expanse_Data\Managed'
dotnet ilspycmd -p -o decompiled -r $m "$m\Assembly-CSharp.dll"
```

1,545 ファイル（約 7 MB）が出力される．所要時間は数秒．

## 1. 月経過（Month Tick）

`Manager.TimeController`（`MonoBehaviourSingleton<TimeController>`）が時間を管理している．

| メンバー | 種類 | 内容 |
|---|---|---|
| `DoThePeriodicEvents()` | private メソッド | `FixedUpdate()` から毎回呼ばれ，日・月・年の境界を越えたときに下のデリゲートを呼ぶ |
| `onEachDayChange` | public フィールド `Action<double>` | 日が変わるたびに呼ばれる．引数は前回からの経過日数 |
| `onEachMonthChange` | public フィールド `Action<double>` | 月が変わるたびに呼ばれる．引数は前回からの経過日数 |
| `onEachYearChange` | public フィールド `Action<double>` | 年が変わるたびに呼ばれる |
| `nextMonth` / `lastMonth` | private フィールド `DateTime` | 次回・前回の月境界．月の処理のあとに `nextMonth` が 1 か月進む |
| `CurrentTime` | public プロパティ `DateTime` | ゲーム内の現在日時 |

### フックの候補

| 案 | 方法 | 長所 | 短所 |
|---|---|---|---|
| A（推奨） | `DoThePeriodicEvents` に Prefix と Postfix を付け，`nextMonth` が前後で変わったときだけ処理する | ゲーム側の月次処理がすべて終わったあとに 1 回だけ動く．インスタンスが作り直されても付け直しが不要．CLAUDE.md の「`[HarmonyPostfix]` 内で JSON を生成」に合う | `FixedUpdate` ごとに比較が 1 回走る（`DateTime` の比較だけなので軽い） |
| B | `onEachMonthChange` に自前のデリゲートを足す | パッチ不要で最も単純 | ほかの購読者との呼び出し順が保証されない．セーブのロードなどで `TimeController` が作り直されるたびに登録し直す必要がある |
| C | 月に 1 回だけ呼ばれる既存メソッド（`ObjectInfoManager.OnEachMonthCheckSteamAchievementsForPlayerObjects`）に Postfix を付ける | 月 1 回だけ動く | 実績判定用のメソッドで，名前も役割も無関係．改名や削除に弱い |

## 2. 天体の一覧

`Manager.ObjectInfoManager`（`MonoBehaviourSingleton<ObjectInfoManager>`）

| メンバー | 種類 | 内容 |
|---|---|---|
| `allObjectInfos` | public フィールド `List<ObjectInfo>` | すべての天体 |

`Game.Info.ObjectInfo`（天体 1 つ）

| メンバー | 種類 | 内容 |
|---|---|---|
| `objectTypes` | public フィールド `Data.EObjectTypes` | 天体の種類 |
| `ObjectName` | public プロパティ `string` | 表示名（大文字）．`CustomName` があればそれ，無ければ `TrueObjectName` |
| `idTranslation` | public フィールド `string` | 翻訳用のキー（名前からの推測） |
| `parentObjectInfo` | public フィールド `ObjectInfo` | 親の天体（名前からの推測） |
| `ObjectsInfoData` | public プロパティ `List<ObjectInfoData>` | 会社ごとのデータ（下の 3 節） |
| `GetObjectInfoData(Company)` | public メソッド | 指定した会社のデータを返す |
| `ListRowResourcesData` | public プロパティ `List<RowResourcesData>` | 天体そのものの埋蔵資源（会社の在庫ではない） |

`Data.EObjectTypes` の値:
`Planet`，`Moons`，`Asteroid`，`Other`，`Orbit`，`Spacecraft`，`Belt`，`Comet`，`DwarfPlanet`，`Protoplanet`，`AllMainObject`，`None`，`SolarSystem`，`SolarOrbit`

軌道は `Game.Info.SubObjectInfo`（`ObjectInfo` の派生）として表されている．

## 3. 資源・人口・電力

会社ごと・天体ごとの値は `Game.ObjectInfoDataScripts.ObjectInfoData` が持つ．
プレイヤーの会社は `MonoBehaviourSingleton<GameManager>.Instance.Player`（`Game.Company`）で取れる．

| メンバー | 種類 | 内容 |
|---|---|---|
| `company` | public フィールド `Company` | このデータの持ち主 |
| `ObjectInfo` | public プロパティ | 対象の天体 |
| `ListRowResourcesData` | public プロパティ `List<RowResourcesData>` | その天体にある会社の資源在庫 |
| `CurrentCrew` | public プロパティ `int` | 人口．内部では `crewResource`（資源 1 行）の `Value` |
| `CrewValueInWork` / `CrewValueMaxWorkDemand` | public プロパティ `long` | 働いている人数 / 必要な人数（名前からの推測） |
| `EnergyProduction` | public プロパティ `double` | 発電量 |
| `EnergyConsumptionMax` | public プロパティ `double` | 稼働中の施設の最大消費電力 |
| `EnergyAvailable` | public プロパティ `double` | 発電量 − 最大消費電力 |
| `EnergyInBattery` / `EnergyMaxCapacityBattery` | public プロパティ `double` | 蓄電量 / 蓄電容量 |
| `ListFacility` | public プロパティ `List<Facility>` | 施設の一覧 |

資源 1 行は `Game.UI.Windows.Elements.ObjectInfoElements.RowResourcesData`．

| メンバー | 種類 | 内容 |
|---|---|---|
| `ResourcesType` | public プロパティ `ResourceDefinition` | 資源の種類 |
| `Value` | public プロパティ `double` | 現在の量 |
| `InTake` / `OutTake` / `Balance` | public プロパティ `double` | ゲーム側が毎日更新している 1 日あたりの増加・減少・収支 |
| `ResourceState` | public プロパティ `EResourceState` | `Solid` / `Liquid` / `Gas` / `Underground` |

資源の定義は `ScriptableObjectScripts.ResourceDefinition`（`MyIDScriptableObject` の派生）．

| メンバー | 種類 | 内容 |
|---|---|---|
| `ID` | public プロパティ `string` | 資源の ID．翻訳キーも兼ねる |
| `ShowOnUI` | public プロパティ `bool` | ゲームの UI に表示する資源かどうか（名前からの推測） |
| `Name` | public プロパティ `string` | 表示名だが TextMeshPro の装飾タグ付き．WebUI には `LEManager.Get(ID)` の値を使う |

## 4. 表示言語

`Language.LEManager`（`MonoBehaviourSingleton<LEManager>`）

| メンバー | 種類 | 内容 |
|---|---|---|
| `Get(string key, string defaultValue = null)` | public static メソッド | キーから現在の言語の文字列を返す |
| `CurrentLocSet` | public プロパティ `string` | 現在の言語（`en-US` のような形式） |
| `AvailableLaungage()` | public メソッド `List<string>` | 使える言語の一覧（綴りは原文のまま） |
| `OnLanguageChanged` | public static イベント | 言語が切り替わったときに呼ばれる |

`Data.ScriptableObject.ELanguage` に並ぶ言語は `en`，`pl`，`es`，`fr`，`jp`，`ko`，`de`，`pt`，`ru`，`zh` の 10 個（ほかに `all` と `enAndPl` がある）．

## 5. 実装前に決めること

1. **対象にする天体の範囲．** CLAUDE.md は「Planet / Asteroid」としているが，`Moons`・`DwarfPlanet`・`Comet`・`Orbit` もある．月や軌道上の拠点を落とさないよう，「プレイヤーのデータがある天体すべて」を対象にし，種類を JSON に含める案がある．
2. **「リソース残量」が指すもの．** 会社の在庫（`ObjectInfoData.ListRowResourcesData`）と天体の埋蔵量（`ObjectInfo.ListRowResourcesData`）の 2 つがある．TTL の式（現在庫 ÷ |ΔR|）からは前者と読める．
3. **ΔR をどこで計算するか．** WebUI は最新の JSON しか受け取らないので，月の途中で開くと前月の値が無い．プラグイン側で前月値（または差分）を JSON に入れる必要がある．

## 6. 実機で確かめたこと（2026-12-02）

- **月次 Tick はカレンダーの月初ではない．** セーブをロードした時点のゲーム内日付から 1 か月ごとに来る（2051-08-20 にロードすると，最初の Tick は 2051-09-20）．ゲームはロード時に `nextMonth` を「現在日時 + 1 か月」に設定し直す．
- **`LEManager.CurrentLocSet` は `jp-JP` のような形式を返す**（日本語の場合）．`ELanguage` の `jp` とは表記が違う．
- **`allObjectInfos` には軌道も含まれる．** `地球 [軌道]` や `地球 宇宙ステーション 1` が，種類 `Orbit` として取れる．
- **在庫の一覧には「エネルギー」（`id_resource_energy`）と「人間」（`id_resource_human`）も 1 行として入っている．** 値はそれぞれ蓄電量・人口と同じ．重複するので，プラグインは在庫からこの 2 つを外している（`Telemetry/StockFilter.cs`）．
- **`CurrentCrew` や在庫の値は，ゲーム画面の表示とほぼ一致する．**
- **全天体の読み取りは 7 ms で終わる**（拠点のある天体が 9 個のセーブで計測）．

## 7. 未確認のこと

- `ObjectInfoData` が「拠点のある天体だけ」に作られるのか，全天体・全会社ぶん作られるのか．
- `LEManager.CurrentLocSet` が日本語以外の言語で返す値．
- セーブのロード時に `TimeController` / `ObjectInfoManager` が作り直されるかどうか．
- `ObjectInfoData.ListRowResourcesData` の getter は，セーブ用に縮めたリストを元に戻す処理を含む．ゲーム自身も毎日の処理（`ObjectInfo.OnEachDayUpdateStorageAndDepositsBalance`）で全天体ぶんこの getter を呼んでいるので，プラグインが読んでも状態は変わらない見込み．実機では未確認．
- 天体の ID には `ObjectInfo.id`（public フィールド `int`，初期値 -1）を使っている．セーブをまたいで変わらないかは未確認．

## 8. 在庫が増減する経路（2026-12-02，issue #13）

前月比は在庫の差で出すので，1 回きりの支出が混ざる．建設費だけを分けて数えるために，在庫を変えるメソッドの使い分けを調べた．

### 建設費だけが通るメソッド

| メソッド（`ObjectInfoData`） | 通るもの |
|---|---|
| `RemoveResource(ResourcePrice)` | 施設・増築・宇宙船・打ち上げ機の建設費（プレイヤーも AI 会社も）．未払いの建造のために親天体から資源を引く処理（`UIRowFacility`・`UIRowRocket`） |
| `AddResources(ResourcePrice)` | 建設の取り消し（`Facility.CancelBuild`・`SpacecraftConstructData.CancelBuild`）と解体（`Facility.Scrap`・`Spacecraft.Scrap`）の払い戻し．上の「親天体から引く」の受け取り側．宇宙ステーションを撤去したときの，親天体の低軌道への在庫の移し替え（`TransferResourcesTo`．呼び出しは `UIObjectName` の 1 か所） |

- `ResourcePrice` の型は `Game.UI.Windows.Elements.SpaceCraftConstructElements.ResourcePrice`．
- `RemoveResource(ResourcePrice)` は，資源か資金が足りなければ何も引かずに `false` を返す．建設待ちの品目があると毎日呼ばれ，足りた日に 1 回で払う．
- 2 つとも戻り値は `bool`，public のインスタンスメソッド．

### 毎日・毎月続くものは別の経路

| 用途 | 経路 |
|---|---|
| 精製（`RefineryFacility`），発電所の燃料（`EnergyProductionFacility`），採掘（`ObjectInfoData.UpdateMining`） | `FastAddRemoveResource(ResourceDefinition, double)` |
| 副産物（`Facility.GenerateByproducts`） | `RowResourcesData.Value` への直接の加算 |
| 生命維持・人口による消費（`UpdateLifeSupport`） | `RemoveResource(ResourceDefinition, double)` |
| 輸送の積み込み・荷下ろし | `RemoveResource(ResourceDefinition, double, out TransactionRemoveResource, bool)`・`RemoveResource(CargoAll, bool)`・`AddResourcesAndModules(CargoAll, …)` |
| 市場の売買，契約の報酬 | `AddResources(ResourceDefinition, double)`・`RemoveResource(ResourceDefinition, double)` |

- `ObjectInfoData` の中から自分の `RemoveResource`・`AddResources` を呼んでいる箇所は，すべて `ResourcePriceOne` 版か `(ResourceDefinition, double)` 版だった．
- 周回ミッションの燃料（`VirtualStorageForFuel`）は `ResourcePriceOne` 型で，`ResourcePrice` 版は通らない．
- 輸送と市場の売買は，続くものと 1 回きりのものが同じ経路を通る．この調べ方では分けられない．

### ゲーム自身の収支

- `RowResourcesData` は `InTake`・`OutTake`・`Balance` を持つ．`Value` のセッターが増減を貯め，1 日ごとの `UpdateBalance` で 1 日あたりの値にする（`ObjectInfo.OnEachDayUpdateStorageAndDepositsBalance`）．
- ゲームも埋蔵量の枯渇までの時間を `Value ÷ −Balance` で出している（`UIRowExploredResources`）．
- `Balance` は在庫の変化をすべて数えるので，建設した日の値には建設費が入る．

### プラグインでの使い方

`GameAccess/OneOffPatch.cs` が上の 2 メソッドに Prefix と Postfix を付け，呼び出しの前後でその天体の在庫を見比べる．変わった量を `Telemetry/OneOffLedger.cs` に「在庫の持ち主（`ObjectInfoData`）と資源 ID」ごとに貯め，採取のとき JSON の `oneOff` に入れる．

- 引数の `ResourcePrice` の中身は読まない．実際に変わった量だけを見るので，払えなかった呼び出しは数えない．
- Prefix で `ListRowResourcesData` の getter を呼ぶ．この getter は 7 節のとおり状態を元に戻す処理を含むが，フック先のメソッド自身が直後に同じ getter を呼ぶので，動きは変わらない．
- ゲームの状態は書き換えない．

実機での確認（施設を建設して `oneOff` に建設費が出ること）は，まだしていない．
- 台帳のキーに在庫の行（`RowResourcesData`）を使わないのは，行が作り直されることがあるため．`ReduceForSave` はセーブの前に量がゼロの行を外した一覧に差し替え，`ListRowResourcesData` の getter が次に呼ばれたときに元の一覧へ戻す．同じセッションの中では元の行がそのまま戻るが，ロード後は足りない資源の行が新しく作られる．
