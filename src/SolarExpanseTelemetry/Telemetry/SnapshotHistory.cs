using System;
using System.Collections.Generic;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// 前回採取した資源量を覚えておき，新しいスナップショットに前回値を埋める．
    /// WebUI を月の途中で開いても前月比（ΔR）を出せるよう，前回値はプラグイン側で持つ．
    /// </summary>
    internal sealed class SnapshotHistory
    {
        /// <summary>前回の資源量．キーは「天体 ID + 改行 + 資源 ID」．</summary>
        private Dictionary<string, double> _previous = new Dictionary<string, double>();

        private DateTime? _previousDate;

        private long _sequence;

        /// <summary>
        /// スナップショットに前回値・前回日付・通し番号を埋め，今回の値を次回のために覚える．
        /// 量がゼロで，前回もゼロ（または不明）の資源は一覧から取り除く．
        /// </summary>
        public void Apply(TelemetrySnapshot snapshot)
        {
            // 日付が戻ったら別のセーブをロードしたとみなす．前回値は別の世界のものなので使わない．
            // どちらかの日付が読めていないときは判断できないので，そのまま続ける
            if (_previousDate.HasValue && snapshot.GameDate.HasValue && snapshot.GameDate.Value < _previousDate.Value)
            {
                Reset();
            }

            var current = new Dictionary<string, double>();
            foreach (BodySnapshot body in snapshot.Bodies)
            {
                var kept = new List<ResourceAmount>(body.Stock.Count);
                foreach (ResourceAmount resource in body.Stock)
                {
                    string key = body.Id + "\n" + resource.Id;
                    resource.Prev = _previous.TryGetValue(key, out double prev) ? prev : (double?)null;

                    if (!resource.Value.HasValue)
                    {
                        // 読み取れなかった量をゼロ扱いにすると，本当のゼロと区別できず，一覧からも消えてしまう．
                        // 読めなかったことが分かるよう null のまま見せ，次回の前回値にはしない
                        kept.Add(resource);
                        continue;
                    }
                    current[key] = resource.Value.Value;

                    // 「ゼロ → ゼロ」と「不明 → ゼロ」は見せても意味が無いので省く．
                    // 「あった → ゼロ」は枯渇した月として 1 回だけ見せる
                    bool hadSome = resource.Prev.HasValue && resource.Prev.Value != 0.0;
                    if (resource.Value.Value != 0.0 || hadSome)
                    {
                        kept.Add(resource);
                    }
                }
                body.Stock = kept;
            }

            snapshot.PrevGameDate = _previousDate;
            snapshot.Sequence = ++_sequence;

            _previous = current;
            _previousDate = snapshot.GameDate;
        }

        /// <summary>前回値を忘れる．別のセーブをロードしたときに呼ぶ．通し番号は戻さない．</summary>
        public void Reset()
        {
            _previous.Clear();
            _previousDate = null;
        }
    }
}
