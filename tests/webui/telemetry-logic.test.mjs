// WebUI の計算部分の単体テスト．
// 実行: node --test tests/webui/telemetry-logic.test.mjs
// （Node 22 はフォルダを指定できないので，ファイルを指定する）
//
// WebUI は単一の HTML なので，DOM に触らない計算だけを置いた
// <script id="telemetry-logic"> を取り出して評価する．npm の依存は使わない．
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const htmlPath = fileURLToPath(new URL('../../webui/index.html', import.meta.url));
const html = readFileSync(htmlPath, 'utf8');
const match = html.match(/<script id="telemetry-logic">([\s\S]*?)<\/script>/);
assert.ok(match, 'index.html に <script id="telemetry-logic"> が見つからない');

// ブラウザ固有のもの（document / window / fetch）は渡さない．触れば ReferenceError で気づける
const context = vm.createContext({ Intl });
vm.runInContext(match[1], context, { filename: 'index.html#telemetry-logic' });
const logic = context.TelemetryLogic;

/** 小数の誤差を許して比べる． */
function assertClose(actual, expected, message) {
  assert.ok(
    typeof actual === 'number' && Math.abs(actual - expected) < 1e-9,
    `${message ?? ''} 期待 ${expected}，実際 ${actual}`);
}

/** 天体 1 つ・資源 1 つ以上の JSON を作る．stock は [id, value, prev] の並び． */
function payload(gameDate, prevGameDate, ...bodies) {
  return {
    schema: 1,
    status: 'ok',
    plugin: '0.1.0',
    sequence: 2,
    monthTick: true,
    gameDate,
    prevGameDate,
    language: 'jp-JP',
    bodies: bodies.map(([id, name, stock]) => ({
      id,
      name,
      type: 'Planet',
      population: 100,
      power: { production: 10, consumption: 8, stored: 5, capacity: 20 },
      stock: stock.map(([resourceId, value, prev]) => ({ id: resourceId, name: resourceId, value, prev })),
    })),
  };
}

// ---- 採取の間隔（月数） ----

test('ちょうど 1 か月なら 1 になる', () => {
  assert.equal(logic.monthsBetween('2051-10-18', '2051-11-18'), 1);
  // 月の日数が違っても 1 か月は 1 か月
  assert.equal(logic.monthsBetween('2051-02-20', '2051-03-20'), 1);
  assert.equal(logic.monthsBetween('2051-12-18', '2052-01-18'), 1);
});

test('まとめて採取されたときは月数ぶんになる', () => {
  assert.equal(logic.monthsBetween('2051-08-20', '2051-10-20'), 2);
  assert.equal(logic.monthsBetween('2051-11-20', '2053-01-20'), 14);
});

test('月末に丸められた日付も 1 か月と数える', () => {
  // ゲーム側は .NET の AddMonths で進めるので，1/31 の次は 2/28 になる
  assert.equal(logic.monthsBetween('2031-01-31', '2031-02-28'), 1);
  assert.equal(logic.monthsBetween('2032-01-31', '2032-02-29'), 1);
});

test('月末に丸められたあとは，丸められた日のまま数える', () => {
  // ゲームは AddMonths(1) を重ねるので 1/31 → 2/28 → 3/28 → 4/28 と進む．
  // 高速進行で 2 回ぶんがまとまると，1/31 から 3/28 までが 2 か月になる
  assert.equal(logic.monthsBetween('2031-01-31', '2031-03-28'), 2);
  assert.equal(logic.monthsBetween('2031-01-31', '2031-04-28'), 3);
  // うるう年は 2/29 で止まる
  assert.equal(logic.monthsBetween('2032-01-31', '2032-03-29'), 2);
});

test('1 か月に満たない間隔は日数で按分する', () => {
  // 3 月は 31 日
  assertClose(logic.monthsBetween('2031-03-01', '2031-03-16'), 15 / 31);
  // 1/31 → 2/28 が 1 か月．次の 3/28 までの 28 日のうち 1 日
  assertClose(logic.monthsBetween('2031-01-31', '2031-03-01'), 1 + 1 / 28);
});

test('日付が無い・不正・進んでいないときは null', () => {
  assert.equal(logic.monthsBetween(null, '2031-04-01'), null);
  assert.equal(logic.monthsBetween('2031-03-01', null), null);
  assert.equal(logic.monthsBetween('2031-03-01', '2031-03-01'), null);
  assert.equal(logic.monthsBetween('2031-04-01', '2031-03-01'), null);
  assert.equal(logic.monthsBetween('2031-13-01', '2031-14-01'), null);
  assert.equal(logic.monthsBetween('2031-02-30', '2031-03-30'), null);
  assert.equal(logic.monthsBetween('2031/03/01', '2031/04/01'), null);
  assert.equal(logic.monthsBetween(20310301, 20310401), null);
  // .NET の DateTime の初期値（0001-01-01）が紛れても，日付として扱わない
  assert.equal(logic.monthsBetween('0001-01-01', '2031-04-01'), null);
});

// ---- 資源 1 行ぶんの計算 ----

test('減っている資源は前月比と尽きるまでの月数が出る', () => {
  const row = logic.analyze({ id: 'water', name: '水', value: 80, prev: 100 }, 1);

  assert.equal(row.id, 'water');
  assert.equal(row.name, '水');
  assert.equal(row.value, 80);
  assert.equal(row.delta, -20);
  assert.equal(row.ttl, 4);
  assert.equal(row.critical, true);
});

test('尽きるまでちょうど 12 か月は警告しない', () => {
  const row = logic.analyze({ id: 'water', value: 120, prev: 130 }, 1);

  assert.equal(row.ttl, 12);
  assert.equal(row.critical, false);
});

test('12 か月をわずかに切れば警告する', () => {
  const row = logic.analyze({ id: 'water', value: 119, prev: 129 }, 1);

  assertClose(row.ttl, 11.9);
  assert.equal(row.critical, true);
});

test('増えている・変わらない資源は尽きない', () => {
  const up = logic.analyze({ id: 'metal', value: 15135.19, prev: 15081.87 }, 1);
  assertClose(up.delta, 53.32);
  assert.equal(up.ttl, null);
  assert.equal(up.critical, false);

  const flat = logic.analyze({ id: 'metal', value: 30, prev: 30 }, 1);
  assert.equal(flat.delta, 0);
  assert.equal(flat.ttl, null);
  assert.equal(flat.critical, false);
});

test('間隔が 1 か月でなければ 1 か月あたりに換算する', () => {
  const row = logic.analyze({ id: 'water', value: 80, prev: 100 }, 2);

  assert.equal(row.delta, -10);
  assert.equal(row.ttl, 8);
});

test('枯渇した月は残り 0 か月として警告する', () => {
  const row = logic.analyze({ id: 'water', value: 0, prev: 50 }, 1);

  assert.equal(row.delta, -50);
  assert.equal(row.ttl, 0);
  assert.equal(row.critical, true);
});

test('前回値が無ければ前月比も月数も出さない', () => {
  for (const prev of [null, undefined]) {
    const row = logic.analyze({ id: 'water', value: 80, prev }, 1);
    assert.equal(row.value, 80);
    assert.equal(row.delta, null);
    assert.equal(row.ttl, null);
    assert.equal(row.critical, false);
  }
});

test('間隔が分からなければ前月比も月数も出さない', () => {
  for (const months of [null, undefined, 0, -1, NaN]) {
    const row = logic.analyze({ id: 'water', value: 80, prev: 100 }, months);
    assert.equal(row.delta, null);
    assert.equal(row.ttl, null);
    assert.equal(row.critical, false);
  }
});

test('量が読めなかった資源はゼロ扱いにしない', () => {
  const row = logic.analyze({ id: 'water', value: null, prev: 100 }, 1);

  assert.equal(row.value, null);
  assert.equal(row.delta, null);
  assert.equal(row.ttl, null);
  assert.equal(row.critical, false);
});

test('名前が無ければ ID を名前にする', () => {
  assert.equal(logic.analyze({ id: 'id_resource_metal', value: 1, prev: 1 }, 1).name, 'id_resource_metal');
  assert.equal(logic.analyze({ id: 'id_resource_metal', name: '', value: 1, prev: 1 }, 1).name, 'id_resource_metal');
});

// ---- 画面に出す内容の組み立て ----

test('未採取の JSON は待機中になる', () => {
  const view = logic.buildView({ schema: 1, status: 'waiting', plugin: '0.1.0', bodies: [] });

  assert.equal(view.state, 'waiting');
  assert.equal(view.plugin, '0.1.0');
  assert.equal(view.bodies.length, 0);
  assert.equal(view.shortages.length, 0);
});

test('知らない形式の JSON は未対応として扱う', () => {
  assert.equal(logic.buildView({ schema: 2, status: 'ok', bodies: [] }).state, 'unsupported');
  assert.equal(logic.buildView({ schema: 2, status: 'ok', bodies: [] }).schema, 2);
  assert.equal(logic.buildView({ status: 'ok', bodies: [] }).state, 'unsupported');
  assert.equal(logic.buildView(null).state, 'unsupported');
  assert.equal(logic.buildView('oops').state, 'unsupported');
  assert.equal(logic.buildView([]).state, 'unsupported');
});

test('仕様に無い status は未対応として扱う', () => {
  const unknown = payload('2051-11-18', '2051-10-18', ['66', '地球', [['water', 80, 100]]]);
  unknown.status = 'paused';

  assert.equal(logic.buildView(unknown).state, 'unsupported');
  assert.equal(logic.buildView({ schema: 1, bodies: [] }).state, 'unsupported');
});

test('天体が無ければ空として扱う', () => {
  assert.equal(logic.buildView(payload('2051-11-18', '2051-10-18')).state, 'empty');
});

test('前回より日付が戻っていたら前月比を出さない', () => {
  // 別のセーブをロードした直後などに起こりうる
  const view = logic.buildView(payload('2051-03-18', '2051-10-18', ['66', '地球', [['water', 80, 100]]]));

  assert.equal(view.state, 'ok');
  assert.equal(view.months, null);
  assert.equal(view.bodies[0].rows[0].delta, null);
  assert.equal(view.shortages.length, 0);
});

test('天体ごとに人口・電力・資源の行を組み立てる', () => {
  const view = logic.buildView(payload('2051-11-18', '2051-10-18',
    ['66', '地球', [['metal', 15135.19, 15081.87], ['water', 80, 100]]]));

  assert.equal(view.state, 'ok');
  assert.equal(view.gameDate, '2051-11-18');
  assert.equal(view.prevGameDate, '2051-10-18');
  assert.equal(view.months, 1);
  assert.equal(view.bodies.length, 1);

  const earth = view.bodies[0];
  assert.equal(earth.id, '66');
  assert.equal(earth.name, '地球');
  assert.equal(earth.type, 'Planet');
  assert.equal(earth.population, 100);
  assert.equal(earth.power.production, 10);
  assert.equal(earth.power.consumption, 8);
  assert.equal(earth.power.stored, 5);
  assert.equal(earth.power.capacity, 20);
  assert.deepEqual(Array.from(earth.rows, row => row.id), ['metal', 'water']);
  assert.equal(earth.rows[1].delta, -20);
  assert.equal(earth.rows[1].critical, true);
});

test('初回の採取は前月比が無い', () => {
  const view = logic.buildView(payload('2051-11-18', null, ['66', '地球', [['water', 80, null]]]));

  assert.equal(view.state, 'ok');
  assert.equal(view.months, null);
  assert.equal(view.bodies[0].rows[0].delta, null);
  assert.equal(view.shortages.length, 0);
});

test('12 か月以内に尽きる資源を全天体から集めて短い順に並べる', () => {
  const view = logic.buildView(payload('2051-11-18', '2051-10-18',
    ['66', '地球', [['metal', 200, 100], ['water', 80, 100], ['food', 300, 310]]],
    ['59', '火星', [['oxygen', 10, 20], ['fuel', 110, 120]]]));

  assert.deepEqual(
    Array.from(view.shortages, item => `${item.bodyName}/${item.id}/${item.ttl}`),
    ['火星/oxygen/1', '地球/water/4', '火星/fuel/11']);
  assert.equal(view.shortages[0].bodyId, '59');
  assert.equal(view.shortages[0].value, 10);
  assert.equal(view.shortages[0].delta, -10);
});

test('尽きるまでの月数が同じなら天体の並びのまま', () => {
  const view = logic.buildView(payload('2051-11-18', '2051-10-18',
    ['66', '地球', [['water', 80, 100]]],
    ['59', '火星', [['water', 40, 50], ['oxygen', 8, 10]]],
    ['87', '月', [['water', 4, 5]]]));

  assert.deepEqual(
    Array.from(view.shortages, item => `${item.bodyName}/${item.id}`),
    ['地球/water', '火星/water', '火星/oxygen', '月/water']);
});

test('欠けた項目があっても例外にならない', () => {
  const view = logic.buildView({
    schema: 1,
    status: 'ok',
    gameDate: null,
    prevGameDate: null,
    bodies: [
      { id: '1', name: null, type: null, population: null, power: null, stock: null },
      { id: '2', name: '月', stock: [null, { id: 'water', value: 'x', prev: 1 }] },
      null,
    ],
  });

  assert.equal(view.state, 'ok');
  assert.equal(view.gameDate, null);
  assert.equal(view.bodies.length, 2);
  assert.equal(view.bodies[0].name, '1');
  assert.equal(view.bodies[0].type, null);
  assert.equal(view.bodies[0].population, null);
  assert.equal(view.bodies[0].power.production, null);
  assert.equal(view.bodies[0].power.capacity, null);
  assert.equal(view.bodies[0].rows.length, 0);
  assert.equal(view.bodies[1].rows.length, 1);
  assert.equal(view.bodies[1].rows[0].value, null);
});

// ---- 数値の表記 ----

test('量は桁区切りつきで小数 2 桁まで', () => {
  assert.equal(logic.formatAmount(15135.19, 'ja-JP'), '15,135.19');
  assert.equal(logic.formatAmount(1670, 'ja-JP'), '1,670');
  assert.equal(logic.formatAmount(379.444, 'ja-JP'), '379.44');
  assert.equal(logic.formatAmount(0, 'ja-JP'), '0');
  assert.equal(logic.formatAmount(null, 'ja-JP'), null);
});

test('前月比は符号つき', () => {
  assert.equal(logic.formatDelta(53.32, 'ja-JP'), '+53.32');
  assert.equal(logic.formatDelta(-20, 'ja-JP'), '-20');
  assert.equal(logic.formatDelta(0, 'ja-JP'), '0');
  assert.equal(logic.formatDelta(null, 'ja-JP'), null);
});

test('尽きるまでの月数は切り捨てて多めに見せない', () => {
  assert.equal(logic.formatTtl(4, 'ja-JP'), '4.0');
  assert.equal(logic.formatTtl(9.96, 'ja-JP'), '9.9');
  // 11.96 を「12」と出すと，赤い行なのに 12 か月あるように見える
  assert.equal(logic.formatTtl(11.96, 'ja-JP'), '11');
  assert.equal(logic.formatTtl(38.4, 'ja-JP'), '38');
  assert.equal(logic.formatTtl(0, 'ja-JP'), '0.0');
  assert.equal(logic.formatTtl(1234.5, 'ja-JP'), '999+');
  assert.equal(logic.formatTtl(null, 'ja-JP'), null);
});

test('尽きるまでの月数の表記の境目', () => {
  assert.equal(logic.formatTtl(0.04, 'ja-JP'), '0.0');
  // 小数の誤差で 3 に届いていない値は，切り捨てて 2.9
  assert.equal(logic.formatTtl(2.9999999999999996, 'ja-JP'), '2.9');
  assert.equal(logic.formatTtl(9.99, 'ja-JP'), '9.9');
  assert.equal(logic.formatTtl(10, 'ja-JP'), '10');
  assert.equal(logic.formatTtl(999.9, 'ja-JP'), '999');
  assert.equal(logic.formatTtl(1000, 'ja-JP'), '999+');
});

test('日付はその言語の書き方にする', () => {
  assert.equal(logic.formatDate('2051-11-18', 'ja-JP'), '2051年11月18日');
  // 実行環境のタイムゾーンで日付がずれない
  assert.equal(logic.formatDate('2051-01-01', 'ja-JP'), '2051年1月1日');
  assert.equal(logic.formatDate(null, 'ja-JP'), null);
  assert.equal(logic.formatDate('2051-02-30', 'ja-JP'), null);
});

test('知らないロケールでも例外にならない', () => {
  assert.equal(typeof logic.formatAmount(1234.5, 'xx-invalid-locale-zz'), 'string');
  assert.equal(typeof logic.formatDate('2051-11-18', 'xx-invalid-locale-zz'), 'string');
});
