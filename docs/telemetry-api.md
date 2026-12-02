# テレメトリ API

プラグインが配信する JSON の仕様．WebUI はこの JSON だけを見て表示する．

## エンドポイント

| メソッド | パス | 内容 |
|---|---|---|
| `GET` | `/api/telemetry` | 最新のテレメトリ |
| `OPTIONS` | 任意 | CORS のプリフライトに 204 で応える |

- 既定の接続先は `http://localhost:8765/api/telemetry`．ポートは BepInEx の設定（`Http` セクションの `Port`）で変えられる．
- すべての応答に `Access-Control-Allow-Origin: *` と `Cache-Control: no-store` が付く．
- 上記以外のパスは 404 を返す．

## 公開範囲

- 待ち受けるのは `localhost` と `127.0.0.1` だけ．ほかの PC から届かないことは，実機では未確認．
- `Access-Control-Allow-Origin: *` を付けているので，ゲームの起動中は，同じ PC のブラウザで開いている任意のページからこの JSON を読める．
- 返すのはゲームのテレメトリだけで，個人情報や書き込みの操作は含まない．今後エンドポイントを足すときも，読み取り専用にとどめること．
- `Access-Control-Allow-Private-Network` は返さない．
- WebUI をプラグインから配信するようにしたら（#5），許可するオリジンを絞れる．

## 更新のタイミング

- ゲームの月次 Tick のたび．月次 Tick はカレンダーの月初ではなく，セーブをロードした時点のゲーム内日付から 1 か月ごとに来る（2051-08-20 にロードすると，次は 2051-09-20）．
- セーブをロードした直後に 1 回．この回は `monthTick` が `false` になる．
- まだ 1 度も採取していないあいだは，`status` が `waiting` の JSON を返す．
- 採取どうしは実時間で 0.5 秒以上空ける．ゲームを高速で進めて月次 Tick が立て続けに来たときは，まとめて 1 回になる．そのため `prevGameDate` から `gameDate` までが 1 か月を超えることがある．
- 天体が 1 つも採れなかった回は，一時的な失敗とみなして配信に反映せず，1 秒おきにやり直す（ロード直後は 30 回まで，月次 Tick は 3 回まで）．月次 Tick で最後まで空だったときだけ，`bodies` が空の JSON を配信する．

## 形式

```json
{
  "schema": 1,
  "status": "ok",
  "plugin": "0.1.0",
  "sequence": 3,
  "monthTick": true,
  "gameDate": "2031-04-01",
  "prevGameDate": "2031-03-01",
  "language": "en-US",
  "bodies": [
    {
      "id": "12",
      "name": "EARTH",
      "type": "Planet",
      "population": 1200,
      "power": { "production": 1.5, "consumption": 1.0, "stored": 0, "capacity": 10 },
      "stock": [
        { "id": "Water", "name": "Water", "value": 100.5, "prev": 90, "oneOff": 0 }
      ]
    }
  ]
}
```

上の値は形を示すための例で，実機の出力ではない．

### 全体

| 項目 | 型 | 内容 |
|---|---|---|
| `schema` | 数値 | JSON の形の版．既存の項目の意味や型を変えたら上げる．項目を足すだけなら上げない（読む側は知らない項目を無視すること） |
| `status` | 文字列 | `ok`（採取済み）か `waiting`（未採取）．`waiting` のときは `schema`・`status`・`plugin`・`bodies`（空）だけが入る |
| `plugin` | 文字列 | プラグインのバージョン |
| `sequence` | 数値 | 採取のたびに 1 ずつ増える通し番号．前回と同じなら内容は変わっていない |
| `monthTick` | 真偽 | 月次 Tick で採取したなら `true` |
| `gameDate` | 文字列 / null | 採取した時点のゲーム内日付（`yyyy-MM-dd`）．読み取れなければ `null` |
| `prevGameDate` | 文字列 / null | 前回採取した時点のゲーム内日付．`prev` の値はこの日付のもの |
| `language` | 文字列 / null | ゲームの表示言語．日本語なら `jp-JP` |
| `bodies` | 配列 | プレイヤーの施設・人・在庫のいずれかがある天体 |

### 天体（`bodies` の要素）

| 項目 | 型 | 内容 |
|---|---|---|
| `id` | 文字列 | 天体の ID |
| `name` | 文字列 | 表示名 |
| `type` | 文字列 / null | 天体の種類（`Planet`，`Moons`，`Asteroid` など） |
| `population` | 数値 / null | 人口 |
| `power.production` | 数値 / null | 発電量 |
| `power.consumption` | 数値 / null | 稼働中の施設の最大消費電力 |
| `power.stored` | 数値 / null | 蓄電量 |
| `power.capacity` | 数値 / null | 蓄電容量 |
| `stock` | 配列 | 会社の資源在庫 |

### 資源（`stock` の要素）

| 項目 | 型 | 内容 |
|---|---|---|
| `id` | 文字列 | 資源の ID |
| `name` | 文字列 | ゲームの表示言語での資源名．翻訳できなければ ID |
| `value` | 数値 / null | 現在の量 |
| `prev` | 数値 / null | 前回採取したときの量．前回値が無ければ `null` |
| `oneOff` | 数値 / null | 前回の採取から今回までの，建設費などの一時的な出入りの合計．支出なら負，払い戻しなら正．無ければ `0`．追跡できないときは `null` |

## 表示側で気を付けること

- **ΔR と TTL は入っていない．** `value - prev` と，`prevGameDate` から `gameDate` までの日数から計算する．採取の間隔はちょうど 1 か月とは限らない（ロード直後の採取をはさむと短く，高速進行でまとめられると長くなる）ので，月あたりに換算するなら日数で割る．
- **在庫の差には建設費が混ざる．** `value - prev` は実際の増減で，施設や宇宙船の建設費のような 1 回きりの支出も入っている．枯渇の予測には，`oneOff` を引いた `value - prev - oneOff` を使う．WebUI は前月比を実際の増減のまま出し，「尽きるまで」だけをこの値で計算している．
- **`oneOff` に入るのは建設まわりだけ．** 施設・増築・宇宙船・打ち上げ機の建設費と，その取り消し・解体の払い戻し．輸送と市場の売買は入らない（`docs/dll-analysis.md` の 8 節）．`null` のときは追跡できていないので，`value - prev` をそのまま使う．
- **`oneOff` は `prev` と同じ期間の合計．** 月あたりに換算するなら，`value - prev` と同じ日数で割る．セーブをロードし直すと，その期間に貯めていたぶんは消える．
- **量がゼロの資源は基本的に出ない．** 例外は枯渇した月で，`value` が 0，`prev` が正の値として 1 回だけ出る．
- **数値が `null` になることがある．** ゲーム側の値が無限大や NaN のとき，または読み取りに失敗したとき．`value` が `null` の資源は，ゼロではなく「読めなかった」を意味する．
- **在庫に「人間」（`id_resource_human`）と「エネルギー」（`id_resource_energy`）は出ない．** ゲーム内部ではこの 2 つも在庫の 1 行だが，`population`・`power.stored` と重複するのでプラグイン側で外している．
- **別のセーブをロードすると，いったん `waiting` に戻る．** `prev` もそこで消える．
