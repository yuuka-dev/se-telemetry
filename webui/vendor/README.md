# 同梱している外部ライブラリ

WebUI が読み込む外部のライブラリは，ここに置いたファイルだけ．CDN などの外部には取りに行かない
（ゲームと同じ PC の中だけで動かすため．`index.html` の Content-Security-Policy でも外部の読み込みを禁じている）．

## Apache ECharts

推移のグラフの描画に使う．

| 項目 | 内容 |
|---|---|
| バージョン | 6.1.0 |
| ライセンス | Apache License 2.0（`echarts/LICENSE`，`echarts/NOTICE`，`echarts/licenses/`） |
| 入手元 | npm の `echarts@6.1.0`（<https://registry.npmjs.org/echarts/-/echarts-6.1.0.tgz>）の `dist/echarts.common.min.js` |
| ファイル | `echarts/echarts.common.min.js`（配布物のまま．書き換えていない） |
| SHA-256 | `61f13280aba3161f77fc801bf5f9c786f55f10432153a0683fc5cc0700b013d5` |

`echarts.common.min.js` は，折れ線・棒などの基本のグラフと，凡例・ツールチップ・範囲の選択だけを入れた公式のビルド．
全部入りの `echarts.min.js` より 400 KB ほど小さい．

### 確かめ方

```sh
npm pack echarts@6.1.0
tar -xzf echarts-6.1.0.tgz
sha256sum package/dist/echarts.common.min.js webui/vendor/echarts/echarts.common.min.js
```

2 つのハッシュが同じなら，配布物のままになっている．

### 更新のしかた

1. 上の手順で新しいバージョンを取得し，`dist/echarts.common.min.js`・`LICENSE`・`NOTICE`・`licenses/` を置き換える．
2. この表のバージョンと SHA-256 を書き換える．
3. `webui/index.html` を開き，推移のグラフが表示されることを確かめる．
