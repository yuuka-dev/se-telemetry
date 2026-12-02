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
