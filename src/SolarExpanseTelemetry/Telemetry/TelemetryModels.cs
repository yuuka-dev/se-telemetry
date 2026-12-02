using System;
using System.Collections.Generic;

namespace SolarExpanseTelemetry.Telemetry
{
    // このフォルダの型は Unity にも BepInEx にも依存させない．
    // ゲーム本体が無い環境でも単体テストできるようにするため．

    /// <summary>ある時点のテレメトリ全体．</summary>
    internal sealed class TelemetrySnapshot
    {
        /// <summary>採取した時点のゲーム内日付．読み取れなければ null．</summary>
        public DateTime? GameDate;

        /// <summary>前回採取した時点のゲーム内日付．初回は null．</summary>
        public DateTime? PrevGameDate;

        /// <summary>採取のたびに 1 ずつ増える通し番号．WebUI が更新の有無を判断するのに使う．</summary>
        public long Sequence;

        /// <summary>月次 Tick で採取したなら true．ゲームをロードした直後の初回採取は false．</summary>
        public bool MonthTick;

        /// <summary>ゲームの表示言語．取得できなければ null．</summary>
        public string Language;

        /// <summary>プレイヤーのデータがある天体．</summary>
        public List<BodySnapshot> Bodies = new List<BodySnapshot>();
    }

    /// <summary>天体 1 つぶんのテレメトリ．</summary>
    internal sealed class BodySnapshot
    {
        /// <summary>天体を一意に表す ID．前回値の突き合わせに使う．</summary>
        public string Id;

        /// <summary>表示名．</summary>
        public string Name;

        /// <summary>天体の種類（Planet / Moons / Asteroid など）．取得できなければ null．</summary>
        public string Type;

        /// <summary>人口．取得できなければ null．</summary>
        public long? Population;

        /// <summary>電力．</summary>
        public PowerSnapshot Power = new PowerSnapshot();

        /// <summary>会社の資源在庫．</summary>
        public List<ResourceAmount> Stock = new List<ResourceAmount>();
    }

    /// <summary>天体 1 つぶんの電力．取得できなかった項目は null．</summary>
    internal sealed class PowerSnapshot
    {
        /// <summary>発電量．</summary>
        public double? Production;

        /// <summary>稼働中の施設の最大消費電力．</summary>
        public double? Consumption;

        /// <summary>蓄電量．</summary>
        public double? Stored;

        /// <summary>蓄電容量．</summary>
        public double? Capacity;
    }

    /// <summary>資源 1 種類の量．</summary>
    internal sealed class ResourceAmount
    {
        /// <summary>資源の ID．</summary>
        public string Id;

        /// <summary>ゲームの表示言語での資源名．</summary>
        public string Name;

        /// <summary>現在の量．読み取れなければ null（ゼロと区別するため）．</summary>
        public double? Value;

        /// <summary>前回採取したときの量．前回値が無ければ null．</summary>
        public double? Prev;

        /// <summary>
        /// 前回の採取から今回までの，建設費などの一時的な出入りの合計．支出なら負，払い戻しなら正．
        /// 何も無ければ 0．追跡できないとき（フック先が見つからない，など）は null．
        /// </summary>
        public double? OneOff;
    }
}
