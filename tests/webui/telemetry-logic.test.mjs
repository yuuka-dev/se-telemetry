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

// ---- 建設費などの一時的な出入り ----

test('建設費を除いたペースで尽きるまでの月数を出す', () => {
  // 金属が 530 減ったうち，500 は施設の建設費．続いている消費は月 30
  const row = logic.analyze({ id: 'metal', value: 14600, prev: 15130, oneOff: -500 }, 1);

  // 前月比は実際の増減のまま
  assert.equal(row.delta, -530);
  assert.equal(row.oneOff, -500);
  assert.equal(row.steady, -30);
  assertClose(row.ttl, 14600 / 30);
  assert.equal(row.critical, false);
});

test('建設費だけで減った資源は警告しない', () => {
  // 建設費を除かないと 100 ÷ 500 = 0.2 か月で赤くなる
  const row = logic.analyze({ id: 'metal', value: 100, prev: 600, oneOff: -500 }, 1);

  assert.equal(row.delta, -500);
  assert.equal(row.steady, 0);
  assert.equal(row.ttl, null);
  assert.equal(row.critical, false);
});

test('建設で使い切っても，続く消費が無ければ枯渇扱いにしない', () => {
  const row = logic.analyze({ id: 'metal', value: 0, prev: 500, oneOff: -500 }, 1);

  assert.equal(row.steady, 0);
  assert.equal(row.ttl, null);
  assert.equal(row.critical, false);
});

test('払い戻しで増えて見えても，続く消費で警告する', () => {
  // 在庫は 100 増えたが，200 は建設の取り消しの払い戻し．実際は月 100 ずつ減っている
  const row = logic.analyze({ id: 'metal', value: 700, prev: 600, oneOff: 200 }, 1);

  assert.equal(row.delta, 100);
  assert.equal(row.oneOff, 200);
  assert.equal(row.steady, -100);
  assert.equal(row.ttl, 7);
  assert.equal(row.critical, true);
});

test('一時的な出入りも 1 か月あたりに換算する', () => {
  // 2 か月ぶんまとめて採取された．建設費 200 は期間の合計で届く
  const row = logic.analyze({ id: 'metal', value: 80, prev: 300, oneOff: -200 }, 2);

  assert.equal(row.delta, -110);
  assert.equal(row.oneOff, -100);
  assert.equal(row.steady, -10);
  assert.equal(row.ttl, 8);
});

test('一時的な出入りが無い・分からないときは前月比のまま計算する', () => {
  for (const oneOff of [0, null, undefined, 'x', NaN]) {
    const row = logic.analyze({ id: 'water', value: 80, prev: 100, oneOff }, 1);
    assert.equal(row.delta, -20);
    assert.equal(row.oneOff, null);
    assert.equal(row.steady, -20);
    assert.equal(row.ttl, 4);
    assert.equal(row.critical, true);
  }
});

test('建設費を引いた残りが小数の誤差だけならゼロとみなす', () => {
  // 0.1 + 0.2 のような誤差で，続くペースがわずかに負になり「999+ か月」と出るのを防ぐ
  const row = logic.analyze({ id: 'metal', value: 0.1 + 0.2, prev: 500.3, oneOff: -500 }, 1);

  assert.equal(row.steady, 0);
  assert.equal(row.ttl, null);
});

test('量が巨大なときは，量に見合った誤差までゼロとみなす', () => {
  // 10 の 13 乗の在庫では，倍精度の 1 目盛りが 0.002 ほどある
  const row = logic.analyze({ id: 'metal', value: 1e13, prev: 1e13 + 500, oneOff: -499.998 }, 1);

  assert.equal(row.delta, -500);
  assert.equal(row.steady, 0);
  assert.equal(row.ttl, null);
});

test('1 か月に満たない間隔でも一時的な出入りを同じ割合で換算する', () => {
  // 半月で 60 減り，うち 50 が建設費．続く消費は半月で 10，月あたり 20
  const row = logic.analyze({ id: 'metal', value: 240, prev: 300, oneOff: -50 }, 0.5);

  assert.equal(row.delta, -120);
  assert.equal(row.oneOff, -100);
  assert.equal(row.steady, -20);
  assert.equal(row.ttl, 12);
  assert.equal(row.critical, false);
});

test('誤差ほどの一時的な出入りは無かったものとして扱う', () => {
  // 実機で観測した値．支払いと払い戻しが打ち消し合い，1e-7 ほどの誤差だけが届いた
  const metal = logic.analyze(
    { id: 'metal', value: 12358.713978036825, prev: 12305.39397802691, oneOff: -3.399145498406142e-8 }, 1);
  assert.equal(metal.oneOff, null);
  assertClose(metal.steady, metal.delta);
  assert.equal(metal.ttl, null);

  const silicon = logic.analyze(
    { id: 'silicon', value: 5682.718372147228, prev: 5314.438372424647, oneOff: -4.529601937974803e-7 }, 1);
  assert.equal(silicon.oneOff, null);

  // 表示できる大きさ（小数 2 桁）からは，一時的な出入りとして扱う
  assert.equal(logic.analyze({ id: 'metal', value: 100, prev: 100, oneOff: -0.004 }, 1).oneOff, null);
  assert.equal(logic.analyze({ id: 'metal', value: 100, prev: 100.01, oneOff: -0.01 }, 1).oneOff, -0.01);
});

test('実機で観測した建設費を除くと，続く増減が元のペースに戻る', () => {
  // 地球でガラス 500 と合金 100 を建設に使った月（2053-03-08 → 2053-04-09）．
  // 建設していない月の前月比は，どちらも +6.2 だった
  const glass = logic.analyze(
    { id: 'glass', value: 872.6699520000012, prev: 1366.4699520000008, oneOff: -500.000000000001 }, 1);
  assertClose(glass.delta, -493.8, 'ガラスの前月比');
  assert.ok(Math.abs(glass.oneOff - -500) < 1e-9);
  assert.ok(Math.abs(glass.steady - 6.2) < 1e-6, `ガラスの続く増減 ${glass.steady}`);
  // 建設費を除かないと 872.67 ÷ 493.8 = 1.8 か月で赤くなっていた
  assert.equal(glass.ttl, null);
  assert.equal(glass.critical, false);

  const alloy = logic.analyze(
    { id: 'alloy', value: 1928.7754820000011, prev: 2022.5754820000082, oneOff: -100.00000000000841 }, 1);
  assert.ok(Math.abs(alloy.steady - 6.2) < 1e-6, `合金の続く増減 ${alloy.steady}`);
  assert.equal(alloy.critical, false);
});

test('前回値が無ければ一時的な出入りも出さない', () => {
  const row = logic.analyze({ id: 'metal', value: 100, prev: null, oneOff: -500 }, 1);

  assert.equal(row.delta, null);
  assert.equal(row.oneOff, null);
  assert.equal(row.steady, null);
  assert.equal(row.ttl, null);
});

test('尽きる資源の一覧は建設費を除いたペースで決める', () => {
  const data = payload('2051-11-18', '2051-10-18',
    ['66', '地球', [['metal', 100, 600], ['water', 80, 100]]]);
  data.bodies[0].stock[0].oneOff = -500;
  data.bodies[0].stock[1].oneOff = 0;

  const view = logic.buildView(data);

  assert.deepEqual(Array.from(view.shortages, item => item.id), ['water']);
  assert.equal(view.bodies[0].rows[0].critical, false);
  assert.equal(view.bodies[0].rows[0].oneOff, -500);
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

// ---- 数値の見せ方（詳細／整数／簡易） ----

test('見せ方を省くと詳細になる', () => {
  assert.equal(logic.formatAmount(15135.19, 'ja-JP'), logic.formatAmount(15135.19, 'ja-JP', 'full'));
  assert.equal(logic.formatDelta(53.32, 'ja-JP'), logic.formatDelta(53.32, 'ja-JP', 'full'));
  assert.deepEqual(Array.from(logic.NUMBER_MODES), ['full', 'integer', 'compact']);
});

test('知らない見せ方は詳細として扱う', () => {
  assert.equal(logic.normalizeMode('compact'), 'compact');
  assert.equal(logic.normalizeMode('integer'), 'integer');
  assert.equal(logic.normalizeMode('full'), 'full');
  // ブラウザに保存した値が壊れていても動く
  assert.equal(logic.normalizeMode('COMPACT'), 'full');
  assert.equal(logic.normalizeMode(''), 'full');
  assert.equal(logic.normalizeMode(null), 'full');
  assert.equal(logic.normalizeMode(undefined), 'full');
  assert.equal(logic.formatAmount(15135.19, 'ja-JP', 'oops'), '15,135.19');
});

test('整数の表示は小数を丸める', () => {
  assert.equal(logic.formatAmount(15135.19, 'ja-JP', 'integer'), '15,135');
  assert.equal(logic.formatAmount(1234567.89, 'ja-JP', 'integer'), '1,234,568');
  assert.equal(logic.formatAmount(0.4, 'ja-JP', 'integer'), '0');
  assert.equal(logic.formatDelta(53.32, 'ja-JP', 'integer'), '+53');
  assert.equal(logic.formatDelta(-32.66, 'ja-JP', 'integer'), '-33');
  // 丸めてゼロになる増減には符号を付けない
  assert.equal(logic.formatDelta(-0.4, 'ja-JP', 'integer'), '0');
  assert.equal(logic.formatAmount(null, 'ja-JP', 'integer'), null);
});

test('簡易の表示は 1000 倍ごとに K・M・B・T を付ける', () => {
  assert.equal(logic.formatAmount(15135.19, 'ja-JP', 'compact'), '15.1K');
  assert.equal(logic.formatAmount(1234567.89, 'ja-JP', 'compact'), '1.23M');
  assert.equal(logic.formatAmount(52702580.33, 'ja-JP', 'compact'), '52.7M');
  assert.equal(logic.formatAmount(2500000000, 'ja-JP', 'compact'), '2.5B');
  assert.equal(logic.formatAmount(7200000000000, 'ja-JP', 'compact'), '7.2T');
  assert.equal(logic.formatAmount(1000, 'ja-JP', 'compact'), '1K');
  assert.equal(logic.formatAmount(null, 'ja-JP', 'compact'), null);
});

test('簡易の表示で 1000 未満は接尾辞なしの 3 桁前後', () => {
  assert.equal(logic.formatAmount(999, 'ja-JP', 'compact'), '999');
  assert.equal(logic.formatAmount(379.44, 'ja-JP', 'compact'), '379');
  assert.equal(logic.formatAmount(41.5, 'ja-JP', 'compact'), '41.5');
  assert.equal(logic.formatAmount(1.2, 'ja-JP', 'compact'), '1.2');
  assert.equal(logic.formatAmount(0.2849, 'ja-JP', 'compact'), '0.28');
  assert.equal(logic.formatAmount(0, 'ja-JP', 'compact'), '0');
});

test('簡易の表示はゲームの画面と同じ切り方にする', () => {
  // ゲームは小数 2 桁に丸めてから先頭 4 文字で切る．15.16 は 15.2 ではなく 15.1 になる
  assert.equal(logic.formatAmount(15160, 'ja-JP', 'compact'), '15.1K');
  assert.equal(logic.formatAmount(123456, 'ja-JP', 'compact'), '123K');
  // 0.01 に満たない量は，ゼロと区別して出す
  assert.equal(logic.formatAmount(0.004, 'ja-JP', 'compact'), '<0.01');
  // 丸めで 1000 に届いても，ゲームと同じく接尾辞は繰り上げない
  assert.equal(logic.formatAmount(999999, 'ja-JP', 'compact'), '1000K');
});

test('簡易の表示の前月比は符号つき', () => {
  assert.equal(logic.formatDelta(53.32, 'ja-JP', 'compact'), '+53.3');
  assert.equal(logic.formatDelta(-32.66, 'ja-JP', 'compact'), '-32.6');
  assert.equal(logic.formatDelta(-1234567, 'ja-JP', 'compact'), '-1.23M');
  assert.equal(logic.formatDelta(120280, 'ja-JP', 'compact'), '+120K');
  assert.equal(logic.formatDelta(0, 'ja-JP', 'compact'), '0');
  assert.equal(logic.formatDelta(-0.004, 'ja-JP', 'compact'), '-<0.01');
  assert.equal(logic.formatDelta(null, 'ja-JP', 'compact'), null);
});

test('接尾辞を使い切るほど大きい値でも例外にならない', () => {
  // 最後の接尾辞 Q は 10 の 30 乗．それより上は Q のまま桁が伸びる
  assert.equal(logic.formatAmount(2.5e30, 'ja-JP', 'compact'), '2.5Q');
  assert.equal(logic.formatAmount(1e33, 'ja-JP', 'compact'), '1000Q');
  assert.equal(logic.formatAmount(1e36, 'ja-JP', 'compact'), '1000000Q');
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

// ---- 履歴（/api/history） ----

/**
 * 中身が同じかを比べる．
 * 計算部分は別の実行環境（vm）で動かしているので，そこで作られた配列やオブジェクトは
 * そのままでは「型が違う」と判定される．JSON を経由して，こちら側の値に直してから比べる．
 */
function same(actual, expected) {
  assert.deepEqual(JSON.parse(JSON.stringify(actual)), expected);
}

/**
 * 履歴の 1 件ぶん（＝その月の /api/telemetry の応答）を作る．
 * stock は [id, value, prev, oneOff] の並び．
 */
function sample(sequence, gameDate, prevGameDate, stock, extra = {}) {
  return {
    schema: 1,
    status: 'ok',
    plugin: '0.1.0',
    sequence,
    monthTick: prevGameDate !== null,
    gameDate,
    prevGameDate,
    language: 'jp-JP',
    bodies: [{
      id: '66',
      name: '地球',
      type: 'Planet',
      population: 1000 + sequence,
      power: { production: 10, consumption: 8, stored: 5, capacity: 20 },
      stock: stock.map(([id, value, prev, oneOff = 0]) => ({ id, name: id + 'の名前', value, prev, oneOff })),
      ...extra,
    }],
  };
}

function historyResponse(session, samples, extra = {}) {
  return { schema: 1, plugin: '0.1.0', session, capacity: 1200, first: null, last: null, samples, ...extra };
}

/** 2053 年 1〜4 月の 4 件．金属は毎月 +10，水は毎月 -5（3 月に建設で 100 を使った）． */
function fourMonths() {
  return logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 100, null], ['water', 200, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['metal', 110, 100], ['water', 195, 200]]),
    sample(3, '2053-03-08', '2053-02-08', [['metal', 120, 110], ['water', 90, 195, -100]]),
    sample(4, '2053-04-08', '2053-03-08', [['metal', 130, 120], ['water', 85, 90]]),
  ]));
}

function seriesOf(model, id) {
  const found = model.series.find(series => series.id === id);
  assert.ok(found, `系列 ${id} が無い`);
  return found;
}

test('履歴: 応答を取り込むと古い順に並ぶ', () => {
  const history = fourMonths();

  assert.equal(history.session, 's1');
  same(history.samples.map(s => s.sequence), [1, 2, 3, 4]);
  same(history.samples.map(s => s.gameDate), ['2053-01-08', '2053-02-08', '2053-03-08', '2053-04-08']);
});

test('履歴: 同じセッションの続きは末尾に足す', () => {
  const before = fourMonths();

  const after = logic.mergeHistory(before, historyResponse('s1', [
    sample(5, '2053-05-08', '2053-04-08', [['metal', 140, 130]]),
  ]));

  same(after.samples.map(s => s.sequence), [1, 2, 3, 4, 5]);
  // 元の履歴は書き換えない
  assert.equal(before.samples.length, 4);
});

test('履歴: 新しい記録が無ければ同じ履歴をそのまま返す', () => {
  const before = fourMonths();

  assert.equal(logic.mergeHistory(before, historyResponse('s1', [])), before);
  // すでに持っている番号が重ねて届いても増えない
  const again = logic.mergeHistory(before, historyResponse('s1', [
    sample(4, '2053-04-08', '2053-03-08', [['metal', 130, 120]]),
  ]));
  assert.equal(again, before);
});

test('履歴: セッションが変わったら手元の記録を捨てて置き換える', () => {
  const before = fourMonths();

  // 別のセーブをロードした．通し番号は続いているが，日付は戻っている
  const after = logic.mergeHistory(before, historyResponse('s2', [
    sample(5, '2040-01-01', null, [['metal', 5, null]]),
  ]));

  assert.equal(after.session, 's2');
  same(after.samples.map(s => s.sequence), [5]);

  // 空になっただけ（ロード直後）のときも置き換わる
  const cleared = logic.mergeHistory(before, historyResponse('s3', []));
  assert.equal(cleared.session, 's3');
  assert.equal(cleared.samples.length, 0);
});

test('履歴: 読めない記録は飛ばす', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    null,
    'text',
    { schema: 1, status: 'waiting', plugin: '0.1.0', bodies: [] },
    { ...sample(1, '2053-01-08', null, []), schema: 2 },
    { ...sample(2, 'いつか', null, []) },
    { ...sample(3, '2053-03-08', null, []), sequence: 'x' },
    sample(4, '2053-04-08', null, [['metal', 1, null]]),
    // 番号や日付が戻っているものは，並びを壊すので入れない
    sample(3, '2053-05-08', null, [['metal', 1, null]]),
    sample(5, '2053-03-08', null, [['metal', 1, null]]),
    sample(6, '2053-05-08', '2053-04-08', [['metal', 2, 1]]),
  ]));

  same(history.samples.map(s => s.sequence), [4, 6]);
});

test('履歴: 形式の違う応答は取り込まない', () => {
  const before = fourMonths();

  assert.equal(logic.mergeHistory(before, null), null);
  assert.equal(logic.mergeHistory(before, []), null);
  assert.equal(logic.mergeHistory(before, { schema: 2, session: 's1', samples: [] }), null);
  assert.equal(logic.mergeHistory(before, { schema: 1, session: '', samples: [] }), null);
  assert.equal(logic.mergeHistory(before, { schema: 1, session: 's1' }), null);
  // 古いプラグインの 404 の本文
  assert.equal(logic.mergeHistory(before, { error: 'not found' }), null);
});

test('履歴: プラグインの上限を超えたぶんは古いものから捨てる', () => {
  const before = fourMonths();

  const after = logic.mergeHistory(before, historyResponse('s1', [
    sample(5, '2053-05-08', '2053-04-08', [['metal', 140, 130]]),
  ], { capacity: 3 }));

  same(after.samples.map(s => s.sequence), [3, 4, 5]);
});

test('履歴: 上限で切り詰めたあとも続きを取り込める', () => {
  let history = fourMonths();
  history = logic.mergeHistory(history, historyResponse('s1', [
    sample(5, '2053-05-08', '2053-04-08', [['metal', 140, 130]]),
  ], { capacity: 3 }));
  history = logic.mergeHistory(history, historyResponse('s1', [
    sample(6, '2053-06-08', '2053-05-08', [['metal', 150, 140]]),
  ], { capacity: 3 }));

  same(history.samples.map(s => s.sequence), [4, 5, 6]);
  assert.equal(history.cursor, 6);
});

test('履歴: 続きを問い合わせる番号は，読めなかった記録も含めた最後の番号', () => {
  assert.equal(logic.emptyHistory().cursor, null);
  assert.equal(fourMonths().cursor, 4);

  // 末尾の記録が読めなくても，番号は進める（同じ記録を取り直し続けない）
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 1, null]]),
    { ...sample(2, 'いつか', null, []) },
  ]));
  assert.equal(history.cursor, 2);
  same(history.samples.map(s => s.sequence), [1]);
});

test('履歴: 読めない記録だけの応答でも先へ進む', () => {
  const before = fourMonths();

  const after = logic.mergeHistory(before, historyResponse('s1', [{ ...sample(5, 'いつか', null, []) }]));

  assert.notEqual(after, before);
  assert.equal(after.cursor, 5);
  assert.equal(after.samples.length, 4);
});

test('履歴: セッションが変わったら番号も引き継がない', () => {
  const after = logic.mergeHistory(fourMonths(), historyResponse('s2', []));

  assert.equal(after.cursor, null);
});

test('履歴: 続きが残っているかどうかを応答の last で見分ける', () => {
  // プラグインは 1 回の応答で返す件数を絞る．5 件のうち 2 件だけが届いた
  const partial = historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 100, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['metal', 110, 100]]),
  ], { first: 1, last: 5 });
  const history = logic.mergeHistory(logic.emptyHistory(), partial);
  assert.equal(logic.historyBehind(history, partial), true);

  const rest = historyResponse('s1', [
    sample(3, '2053-03-08', '2053-02-08', [['metal', 120, 110]]),
    sample(4, '2053-04-08', '2053-03-08', [['metal', 130, 120]]),
    sample(5, '2053-05-08', '2053-04-08', [['metal', 140, 130]]),
  ], { first: 1, last: 5 });
  const caughtUp = logic.mergeHistory(history, rest);
  assert.equal(logic.historyBehind(caughtUp, rest), false);

  // まだ何も受け取っていなければ，記録があるかぎり続きがある
  assert.equal(logic.historyBehind(logic.emptyHistory(), { last: 3 }), true);
  // 記録が 1 件も無い，last が読めない，といった応答では，続きがあるとはみなさない
  assert.equal(logic.historyBehind(logic.emptyHistory(), historyResponse('s1', [])), false);
  assert.equal(logic.historyBehind(history, { last: 'x' }), false);
  assert.equal(logic.historyBehind(history, null), false);
});

test('履歴: あいだの記録がプラグインで捨てられていたら，手元の古い記録も捨てる', () => {
  const before = fourMonths();

  // 長く問い合わせないうちに上限を超え，プラグインは 10 番より前を捨てていた
  const after = logic.mergeHistory(before, historyResponse('s1', [
    sample(10, '2053-10-08', '2053-09-08', [['metal', 190, 180]]),
    sample(11, '2053-11-08', '2053-10-08', [['metal', 200, 190]]),
  ], { first: 10, last: 11 }));
  // 4 番と 10 番を線でつなぐと，無かった月をまっすぐ結んでしまう
  same(after.samples.map(s => s.sequence), [10, 11]);

  // 手元の最後のすぐ次から持っているなら，欠けは無い
  const next = logic.mergeHistory(before, historyResponse('s1', [
    sample(5, '2053-05-08', '2053-04-08', [['metal', 140, 130]]),
  ], { first: 5, last: 5 }));
  same(next.samples.map(s => s.sequence), [1, 2, 3, 4, 5]);
});

test('履歴: 記録の範囲と件数', () => {
  same(logic.historyRange(fourMonths()), { from: '2053-01-08', to: '2053-04-08', count: 4, last: 4 });
  same(logic.historyRange(logic.emptyHistory()), { from: null, to: null, count: 0, last: null });
});

test('履歴: 天体と資源の一覧は出てきた順で，名前は最後に見たもの', () => {
  let history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 100, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['metal', 110, 100], ['water', 5, 0]]),
  ]));
  const renamed = sample(3, '2053-03-08', '2053-02-08', [['water', 6, 5]]);
  renamed.bodies[0].name = 'Earth';
  renamed.bodies.push({ id: '87', name: '月', type: 'Moons', population: 1, power: {}, stock: [] });
  history = logic.mergeHistory(history, historyResponse('s1', [renamed]));

  const bodies = logic.listBodies(history);

  same(bodies.map(b => [b.id, b.name, b.type]), [['66', 'Earth', 'Planet'], ['87', '月', 'Moons']]);
  same(bodies[0].resources.map(r => r.id), ['metal', 'water']);
  same(bodies[1].resources, []);
});

test('系列: 在庫は月ごとの量になる', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  assert.equal(model.metric, 'stock');
  same(model.dates, ['2053-01-08', '2053-02-08', '2053-03-08', '2053-04-08']);
  assert.equal(model.days.length, 4);
  assert.equal(model.days[1] - model.days[0], 31);
  same(seriesOf(model, 'metal').values, [100, 110, 120, 130]);
  same(seriesOf(model, 'water').values, [200, 195, 90, 85]);
  assert.equal(seriesOf(model, 'metal').name, 'metalの名前');
});

test('系列: 記録に無い資源はゼロ，読めなかった量と天体の無い月は空き', () => {
  const absent = sample(3, '2053-03-08', '2053-02-08', []);
  absent.bodies = [];
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    // 水はまだ持っていない（量がゼロの資源は記録に出ない）
    sample(1, '2053-01-08', null, [['metal', 100, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['metal', null, 100], ['water', 5, 0]]),
    absent,
    sample(4, '2053-04-08', '2053-03-08', [['metal', 130, null], ['water', 7, null]]),
  ]));

  const model = logic.buildSeries(history, '66', 'stock');

  same(seriesOf(model, 'metal').values, [100, null, null, 130]);
  same(seriesOf(model, 'water').values, [0, 5, null, 7]);
});

test('系列: 増減は建設費などを除いた 1 か月あたりのペース', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'flow');

  // 最初の月は前回値が無いので出せない
  same(seriesOf(model, 'metal').values, [null, 10, 10, 10]);
  // 3 月は 195 → 90 だが，うち 100 は建設費．続くペースは -5
  same(seriesOf(model, 'water').values, [null, -5, -5, -5]);
});

test('系列: 増減は採取の間隔が 1 か月でなくても月あたりに直す', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 100, null]]),
    // 高速で進めて 2 か月ぶんがまとめて採取された
    sample(2, '2053-03-08', '2053-01-08', [['metal', 120, 100]]),
  ]));

  same(seriesOf(logic.buildSeries(history, '66', 'flow'), 'metal').values, [null, 10]);
});

test('系列: 人口と電力', () => {
  const history = fourMonths();

  const population = logic.buildSeries(history, '66', 'population');
  same(population.series.map(s => s.id), ['population']);
  same(population.series[0].values, [1001, 1002, 1003, 1004]);

  const power = logic.buildSeries(history, '66', 'power');
  same(power.series.map(s => s.id), ['production', 'consumption', 'stored', 'capacity']);
  same(seriesOf(power, 'stored').values, [5, 5, 5, 5]);
});

test('系列: 知らない天体や指標でも例外にならない', () => {
  const history = fourMonths();

  same(logic.buildSeries(history, 'nope', 'stock').series, []);
  assert.equal(logic.buildSeries(history, '66', 'nope').metric, 'stock');
  same(logic.buildSeries(logic.emptyHistory(), '66', 'stock'), { metric: 'stock', days: [], dates: [], series: [] });
});

test('集計: 範囲の初めと終わり・最小と最大・月あたりの増減', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  const summary = logic.summarize(model, model.days[0], model.days[3]);

  assert.equal(summary.from, '2053-01-08');
  assert.equal(summary.to, '2053-04-08');
  assert.equal(summary.months, 3);
  const metal = summary.rows.find(row => row.id === 'metal');
  assert.equal(metal.first, 100);
  assert.equal(metal.last, 130);
  assert.equal(metal.min, 100);
  assert.equal(metal.max, 130);
  assertClose(metal.perMonth, 10);
  assert.equal(metal.oneOffPerMonth, null);
  assertClose(metal.steadyPerMonth, 10);
  assert.equal(metal.ttl, null);
  assert.equal(metal.critical, false);
});

test('集計: 尽きる見込みは建設費などを除いた平均のペースで出す', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  const water = logic.summarize(model, model.days[0], model.days[3]).rows.find(row => row.id === 'water');

  // 200 → 85 で月あたり -38.33…．うち建設費 100 を除くと月あたり -5
  assertClose(water.perMonth, -115 / 3);
  assertClose(water.oneOffPerMonth, -100 / 3);
  assertClose(water.steadyPerMonth, -5);
  // 85 ÷ 5 = 17 か月
  assertClose(water.ttl, 17);
  assert.equal(water.critical, false);
  assert.equal(water.emptyOn, '2054-09-08');
});

test('集計: 範囲を絞ると，その中だけで数える', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  // 3 月〜4 月だけ．3 月の建設費は範囲の初めより前の出来事なので入らない
  const summary = logic.summarize(model, model.days[2], model.days[3]);

  const water = summary.rows.find(row => row.id === 'water');
  assert.equal(summary.from, '2053-03-08');
  assert.equal(summary.months, 1);
  assert.equal(water.first, 90);
  assert.equal(water.last, 85);
  assert.equal(water.oneOffPerMonth, null);
  assertClose(water.steadyPerMonth, -5);
  assertClose(water.ttl, 17);
});

test('集計: 12 か月以内に尽きるなら警告にする', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['fuel', 100, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['fuel', 80, 100]]),
    sample(3, '2053-03-08', '2053-02-08', [['fuel', 60, 80]]),
  ]));
  const model = logic.buildSeries(history, '66', 'stock');

  const fuel = logic.summarize(model, model.days[0], model.days[2]).rows[0];

  assertClose(fuel.ttl, 3);
  assert.equal(fuel.critical, true);
  assert.equal(fuel.emptyOn, '2053-06-08');
});

test('集計: 枯渇した月をまたいでも，その後はゼロとして数える', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['fuel', 30, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['fuel', 10, 30]]),
    // 枯渇した月．量 0 が 1 回だけ届く
    sample(3, '2053-03-08', '2053-02-08', [['fuel', 0, 10]]),
    // 以後は記録に出ない
    sample(4, '2053-04-08', '2053-03-08', []),
  ]));
  const model = logic.buildSeries(history, '66', 'stock');
  same(seriesOf(model, 'fuel').values, [30, 10, 0, 0]);

  const fuel = logic.summarize(model, model.days[0], model.days[3]).rows[0];

  assert.equal(fuel.first, 30);
  assert.equal(fuel.last, 0);
  assert.equal(fuel.min, 0);
  assertClose(fuel.perMonth, -10);
  // すでに尽きている
  assert.equal(fuel.ttl, 0);
  assert.equal(fuel.critical, true);
  assert.equal(fuel.emptyOn, null);
});

test('集計: 範囲の初めの月の建設費は数えない', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    // 1 月の記録の建設費は「12 月から 1 月まで」の出来事．1 月からの範囲には入らない
    sample(1, '2053-01-08', '2052-12-08', [['glass', 100, 160, -50]]),
    sample(2, '2053-02-08', '2053-01-08', [['glass', 90, 100]]),
    sample(3, '2053-03-08', '2053-02-08', [['glass', 80, 90]]),
  ]));
  const model = logic.buildSeries(history, '66', 'stock');

  const glass = logic.summarize(model, model.days[0], model.days[2]).rows[0];

  assert.equal(glass.oneOffPerMonth, null);
  assertClose(glass.steadyPerMonth, -10);
  assertClose(glass.ttl, 8);
});

test('集計: 記録が 1 件だけなら増減は出さない', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  const summary = logic.summarize(model, model.days[1], model.days[1]);

  const metal = summary.rows.find(row => row.id === 'metal');
  assert.equal(summary.months, null);
  assert.equal(metal.first, 110);
  assert.equal(metal.last, 110);
  assert.equal(metal.perMonth, null);
  assert.equal(metal.ttl, null);
});

test('集計: 範囲に記録が無ければ空の行になる', () => {
  const model = logic.buildSeries(fourMonths(), '66', 'stock');

  const summary = logic.summarize(model, model.days[3] + 1, model.days[3] + 100);

  assert.equal(summary.from, null);
  assert.equal(summary.rows.length, 2);
  assert.equal(summary.rows[0].first, null);
  assert.equal(summary.rows[0].last, null);
  assert.equal(summary.rows[0].min, null);
});

test('集計: 人口や電力では尽きる見込みを出さない', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [], { population: 100 }),
    sample(2, '2053-02-08', '2053-01-08', [], { population: 50 }),
  ]));
  const model = logic.buildSeries(history, '66', 'population');

  const row = logic.summarize(model, model.days[0], model.days[1]).rows[0];

  assertClose(row.perMonth, -50);
  assert.equal(row.ttl, null);
  assert.equal(row.critical, false);
  assert.equal(row.emptyOn, null);
});

test('日付を月数ぶん先へ進める', () => {
  assert.equal(logic.shiftMonths('2053-04-08', 17), '2054-09-08');
  assert.equal(logic.shiftMonths('2053-01-31', 1), '2053-02-28');
  // 端数は，その月の日数で按分する
  assert.equal(logic.shiftMonths('2053-04-01', 0.5), '2053-04-16');
  assert.equal(logic.shiftMonths('2053-04-08', 0), '2053-04-08');
  // 遠すぎる先や，読めない入力は出さない
  assert.equal(logic.shiftMonths('2053-04-08', 5000), null);
  assert.equal(logic.shiftMonths('2053-04-08', -1), null);
  assert.equal(logic.shiftMonths('いつか', 3), null);
  assert.equal(logic.shiftMonths('2053-04-08', NaN), null);
});

test('小さな推移の線: 範囲の中の値を枠いっぱいに収める', () => {
  // 上が大きい値（y は下向きに増える）
  assert.equal(logic.sparkPoints([0, 50, 100], [0, 10, 20], 0, 20, 100, 20), '0,20 50,10 100,0');
  // 範囲の外の点は使わない
  assert.equal(logic.sparkPoints([999, 0, 100], [0, 10, 20], 10, 20, 100, 20), '0,20 100,0');
  // 空きは飛ばす
  assert.equal(logic.sparkPoints([0, null, 100], [0, 10, 20], 0, 20, 100, 20), '0,20 100,0');
});

test('小さな推移の線: 変化が無ければ真ん中の水平線，点が足りなければ描かない', () => {
  assert.equal(logic.sparkPoints([7, 7, 7], [0, 10, 20], 0, 20, 100, 20), '0,10 50,10 100,10');
  assert.equal(logic.sparkPoints([7], [0], 0, 20, 100, 20), null);
  assert.equal(logic.sparkPoints([null, null], [0, 10], 0, 20, 100, 20), null);
  assert.equal(logic.sparkPoints([], [], 0, 20, 100, 20), null);
});

test('グラフに出す系列: 空いている色の枠を順に使い，外しても残りの色は変わらない', () => {
  let slots = [];
  slots = logic.toggleSlot(slots, 'metal', 3);
  slots = logic.toggleSlot(slots, 'water', 3);
  slots = logic.toggleSlot(slots, 'fuel', 3);
  same(slots, ['metal', 'water', 'fuel']);

  // 上限に達しているあいだは増えない
  same(logic.toggleSlot(slots, 'glass', 3), ['metal', 'water', 'fuel']);

  // 外しても，残った系列の枠（＝色）は動かない
  slots = logic.toggleSlot(slots, 'water', 3);
  same(slots, ['metal', null, 'fuel']);

  // 次に足した系列は，空いた枠に入る
  slots = logic.toggleSlot(slots, 'glass', 3);
  same(slots, ['metal', 'glass', 'fuel']);
});

test('グラフに出す系列: 最初は警告のある資源を先に選ぶ', () => {
  const rows = [
    { id: 'metal', critical: false },
    { id: 'water', critical: true },
    { id: 'fuel', critical: false },
    { id: 'food', critical: true },
    { id: 'glass', critical: false },
  ];

  same(logic.defaultSlots(rows, 4), ['water', 'food', 'metal', 'fuel']);
  same(logic.defaultSlots(rows.slice(0, 2), 4), ['water', 'metal']);
  same(logic.defaultSlots([], 4), []);
});

test('グラフに出す系列: 記録に無くなった資源は外す', () => {
  same(logic.keepSlots(['metal', null, 'gone', 'fuel'], ['fuel', 'metal']), ['metal', null, null, 'fuel']);
});

// ---- エクスポート ----

test('CSV: 見出しと，在庫・人口・電力の行が出る', () => {
  const history = logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [
    sample(1, '2053-01-08', null, [['metal', 100, null]]),
    sample(2, '2053-02-08', '2053-01-08', [['metal', 80.5, 100, -30]]),
  ]));

  const lines = logic.toCsv(history).split('\r\n');

  assert.equal(lines[0],
    'gameDate,sequence,monthTick,bodyId,body,bodyType,category,itemId,item,value,prev,oneOff,months,deltaPerMonth,steadyPerMonth');
  assert.ok(lines.includes('2053-01-08,1,false,66,地球,Planet,population,population,,1001,,,,,'));
  assert.ok(lines.includes('2053-01-08,1,false,66,地球,Planet,power,production,,10,,,,,'));
  assert.ok(lines.includes('2053-01-08,1,false,66,地球,Planet,power,capacity,,20,,,,,'));
  // 最初の月は前回値が無いので，増減は空欄
  assert.ok(lines.includes('2053-01-08,1,false,66,地球,Planet,stock,metal,metalの名前,100,,0,,,'));
  // 100 → 80.5 で -19.5．うち建設費 -30 を除くと +10.5
  assert.ok(lines.includes('2053-02-08,2,true,66,地球,Planet,stock,metal,metalの名前,80.5,100,-30,1,-19.5,10.5'));
  // 末尾は改行で終わる
  assert.equal(lines[lines.length - 1], '');
  // 天体 1 つにつき 人口 1 + 電力 4 + 資源 1 = 6 行．それが 2 か月ぶんと見出し
  assert.equal(lines.length, 1 + 6 * 2 + 1);
});

test('CSV: 区切り文字や引用符を含む名前は引用符で囲む', () => {
  const tricky = sample(1, '2053-01-08', null, [['a,b', 1, null]]);
  tricky.bodies[0].name = '地球 "本部"';
  tricky.bodies[0].stock[0].name = '行が\n分かれる';
  const csv = logic.toCsv(logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [tricky])));

  assert.ok(csv.includes(',"地球 ""本部""",Planet,stock,"a,b","行が\n分かれる",1,'));
});

test('CSV: 表計算ソフトで式として実行されそうな名前は無害にする', () => {
  const tricky = sample(1, '2053-01-08', null, [['=1+1', 1, null], ['-x', 2, null], ['+x', 3, null], ['@x', 4, null]]);
  tricky.bodies[0].name = '=HYPERLINK("http://example.invalid")';
  const csv = logic.toCsv(logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [tricky])));

  assert.ok(csv.includes(',"\'=HYPERLINK(""http://example.invalid"")",'));
  assert.ok(csv.includes(",stock,'=1+1,"));
  assert.ok(csv.includes(",stock,'-x,"));
  assert.ok(csv.includes(",stock,'+x,"));
  assert.ok(csv.includes(",stock,'@x,"));
  // 負の数値はそのまま（数として読めるように）
  const negative = sample(1, '2053-01-08', null, [['debt', -5, null]]);
  assert.ok(logic.toCsv(logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [negative]))).includes(',-5,'));
});

test('CSV: 値が無い項目は空欄にする', () => {
  const blank = sample(1, '2053-01-08', null, [['metal', null, null, null]]);
  blank.bodies[0].population = null;
  blank.bodies[0].power = { production: null, consumption: 1 };
  blank.bodies[0].type = null;
  const lines = logic.toCsv(logic.mergeHistory(logic.emptyHistory(), historyResponse('s1', [blank]))).split('\r\n');

  // 読めなかった人口・電力の行は出さない
  assert.equal(lines.filter(line => line.includes(',population,')).length, 0);
  same(lines.filter(line => line.includes(',power,')), ['2053-01-08,1,false,66,地球,,power,consumption,,1,,,,,']);
  assert.ok(lines.includes('2053-01-08,1,false,66,地球,,stock,metal,metalの名前,,,,,,'));
});

test('JSON の書き出しは，受け取った記録をそのまま並べる', () => {
  const history = fourMonths();

  const exported = JSON.parse(logic.toExportJson(history));

  assert.equal(exported.format, 'se-telemetry-history');
  assert.equal(exported.schema, 1);
  assert.equal(exported.samples.length, 4);
  assert.equal(exported.samples[2].gameDate, '2053-03-08');
  assert.equal(exported.samples[2].bodies[0].stock[1].oneOff, -100);
});

test('書き出すファイルの名前に記録の範囲を入れる', () => {
  assert.equal(logic.exportName(fourMonths(), 'csv'), 'se-telemetry_2053-01-08_2053-04-08.csv');
  assert.equal(logic.exportName(logic.emptyHistory(), 'json'), 'se-telemetry.json');
});

test('目盛りの自動判定: 桁が大きく違う系列を並べたら対数にする', () => {
  const days = [0, 30, 60];
  const big = { values: [50000000, 60000000, 70000000] };
  const small = { values: [400, 300, 200] };
  const medium = { values: [9000, 9500, 9800] };

  assert.equal(logic.autoScale([big, small], days, 0, 60), 'log');
  // 同じくらいの大きさなら通常の目盛り
  assert.equal(logic.autoScale([medium, { values: [4000, 5000, 6000] }], days, 0, 60), 'linear');
  // 1 つだけなら比べる相手がいない
  assert.equal(logic.autoScale([big], days, 0, 60), 'linear');
  assert.equal(logic.autoScale([], days, 0, 60), 'linear');
});

test('目盛りの自動判定: 範囲の中の値だけで決め，ずっとゼロや空きの系列は比べない', () => {
  const days = [0, 30, 60];
  // 範囲の外（最初の月）にだけ大きな値がある
  const spike = { values: [9000000, 500, 400] };
  const steady = { values: [300, 300, 300] };

  assert.equal(logic.autoScale([spike, steady], days, 0, 60), 'log');
  assert.equal(logic.autoScale([spike, steady], days, 30, 60), 'linear');
  assert.equal(logic.autoScale([steady, { values: [0, 0, 0] }], days, 0, 60), 'linear');
  assert.equal(logic.autoScale([steady, { values: [null, null, null] }], days, 0, 60), 'linear');
  // 負の値は大きさで比べる
  assert.equal(logic.autoScale([steady, { values: [-90000, null, null] }], days, 0, 60), 'log');
});

test('年と月だけの日付の書き方', () => {
  assert.equal(logic.formatYearMonth('2054-09-08', 'ja-JP'), '2054年9月');
  // 実行環境のタイムゾーンで月がずれない
  assert.equal(logic.formatYearMonth('2054-01-01', 'ja-JP'), '2054年1月');
  assert.equal(logic.formatYearMonth(null, 'ja-JP'), null);
  assert.equal(logic.formatYearMonth('2054-13-01', 'ja-JP'), null);
  assert.equal(typeof logic.formatYearMonth('2054-09-08', 'xx-invalid-locale-zz'), 'string');
});

test('最新のテレメトリから通し番号を読む', () => {
  assert.equal(logic.buildView(payload('2051-11-18', '2051-10-18', ['1', 'A', [['x', 1, 1]]])).sequence, 2);
  assert.equal(logic.buildView({ schema: 1, status: 'waiting', plugin: '0.1.0', bodies: [] }).sequence, null);
});
