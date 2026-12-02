using System;
using System.Globalization;
using System.Text;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// 配信したテレメトリを採取の順に貯めておき，/api/history の応答を組み立てる．
    /// 貯めるのは /api/telemetry で返した JSON そのもの．履歴は「過去に配信した内容の並び」になる．
    ///
    /// 貯めるのはメモリの上だけで，ゲームを閉じると消える．ゲームのセーブデータには何も書かない．
    ///
    /// スレッドの分担:
    /// - <see cref="Append"/> と <see cref="Clear"/> はメインスレッドだけが呼ぶ．
    /// - <see cref="BuildResponse"/> は HTTP スレッドから呼んでよい．
    /// 中身は書き換えず，新しい状態を作って差し替える（<see cref="_state"/>）．
    /// 読む側は差し替え前か後のどちらかを丸ごと見るので，ロックは要らない．
    /// </summary>
    internal sealed class SampleLog
    {
        /// <summary>応答の形を変えたら上げる番号．</summary>
        public const int SchemaVersion = 1;

        /// <summary>貯める件数の既定の上限．月に 1 件として 100 年ぶん．</summary>
        public const int DefaultCapacity = 1200;

        /// <summary>上限として指定できる最小の件数．</summary>
        public const int MinCapacity = 1;

        /// <summary>上限として指定できる最大の件数．メモリを使い切らないための歯止め．</summary>
        public const int MaxCapacity = 12000;

        /// <summary>
        /// 1 回の応答で返す件数の既定の上限．月に 1 件として 20 年ぶん．
        /// 全件を 1 回で返すと，記録が多いときに応答が数十 MB になり，読む側が時間切れになる．
        /// </summary>
        public const int DefaultBatchSize = 240;

        private static readonly byte[] Comma = { (byte)',' };
        private static readonly byte[] Footer = { (byte)']', (byte)'}' };
        private static readonly Entry[] NoEntries = new Entry[0];

        /// <summary>採取 1 回ぶん．作ったあとは書き換えない．</summary>
        private sealed class Entry
        {
            public long Sequence;

            /// <summary>配信した JSON を UTF-8 にしたもの．応答ではこれをそのまま送る．</summary>
            public byte[] Json;
        }

        /// <summary>ある時点の中身．作ったあとは書き換えない．</summary>
        private sealed class State
        {
            public string Session;

            /// <summary>古い順．</summary>
            public Entry[] Entries;

            /// <summary>これまでに貯めた中で最も新しいゲーム内日付．日付が読めた回が無ければ null．</summary>
            public DateTime? LatestDate;
        }

        private readonly int _capacity;
        private readonly int _batchSize;
        private readonly string _pluginVersion;
        private readonly Func<string> _newSession;

        private volatile State _state;

        /// <param name="capacity">貯める件数の上限．範囲の外なら <see cref="MinCapacity"/>〜<see cref="MaxCapacity"/> に収める．</param>
        /// <param name="pluginVersion">応答に入れるプラグインのバージョン．</param>
        /// <param name="newSession">セッション ID を作るデリゲート．省くと推測できない ID を使う．</param>
        /// <param name="batchSize">1 回の応答で返す件数の上限．1 を下回る値は 1 にする．</param>
        public SampleLog(int capacity, string pluginVersion, Func<string> newSession = null, int batchSize = DefaultBatchSize)
        {
            _capacity = Math.Max(MinCapacity, Math.Min(MaxCapacity, capacity));
            // 0 件ずつでは，問い合わせる側がいつまでも追いつけない
            _batchSize = Math.Max(1, batchSize);
            _pluginVersion = pluginVersion;
            // ゲームを起動し直すと通し番号は 1 に戻る．連番の ID だと，開いたままの WebUI が
            // 前の起動の続きと取り違えるので，起動をまたいでも重ならない ID にする
            _newSession = newSession ?? (() => Guid.NewGuid().ToString("N"));
            _state = Empty();
        }

        /// <summary>貯める件数の上限．</summary>
        public int Capacity
        {
            get { return _capacity; }
        }

        /// <summary>いま貯めている件数．</summary>
        public int Count
        {
            get { return _state.Entries.Length; }
        }

        /// <summary>いまの記録のまとまりを表す ID．<see cref="Clear"/> のたびに変わる．</summary>
        public string Session
        {
            get { return _state.Session; }
        }

        /// <summary>
        /// 採取 1 回ぶんを末尾に足す．上限を超えたら古いものから捨てる．
        /// ゲーム内日付か通し番号が戻っていたら，別のセーブをロードしたとみなして最初から貯め直す．
        /// </summary>
        /// <param name="sequence">採取の通し番号．</param>
        /// <param name="gameDate">採取した時点のゲーム内日付．読めなければ null．</param>
        /// <param name="json">配信した JSON．null や空なら何もしない．</param>
        public void Append(long sequence, DateTime? gameDate, string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return;
            }

            State state = _state;
            Entry[] entries = state.Entries;
            Entry last = entries.Length > 0 ? entries[entries.Length - 1] : null;

            // 日付が読めなかった回は判断できないので，読めた中で最も新しい日付と比べる
            bool dateWentBack = gameDate.HasValue && state.LatestDate.HasValue && gameDate.Value < state.LatestDate.Value;
            // 番号が進んでいないものを続きとして貯めると，since での絞り込みが狂う
            bool sequenceWentBack = last != null && sequence <= last.Sequence;
            if (dateWentBack || sequenceWentBack)
            {
                state = Empty();
                entries = state.Entries;
            }

            var entry = new Entry { Sequence = sequence, Json = Encoding.UTF8.GetBytes(json) };
            int dropped = entries.Length >= _capacity ? entries.Length - _capacity + 1 : 0;
            var next = new Entry[entries.Length - dropped + 1];
            Array.Copy(entries, dropped, next, 0, entries.Length - dropped);
            next[next.Length - 1] = entry;

            _state = new State
            {
                Session = state.Session,
                Entries = next,
                LatestDate = gameDate ?? state.LatestDate,
            };
        }

        /// <summary>貯めたぶんをすべて忘れ，新しいセッションを始める．別のセーブをロードしたときに呼ぶ．</summary>
        public void Clear()
        {
            _state = Empty();
        }

        /// <summary>
        /// /api/history の応答を組み立てる．断片を順につなぐと 1 つの JSON になる
        /// （大きな配列を作り直さずに送れるよう，貯めてある JSON をそのまま並べて返す）．
        /// </summary>
        /// <param name="session">問い合わせ側が前回受け取ったセッション ID．無ければ null．</param>
        /// <param name="since">問い合わせ側がすでに持っている最後の通し番号．無ければ null．</param>
        /// <returns>
        /// セッション ID が合っていれば <paramref name="since"/> より後のぶん，
        /// 合っていなければ（別のセーブに切り替わった，初めての問い合わせ，など）持っているぶんの最初から．
        /// どちらも古いほうから，1 回の応答の上限の件数まで．続きがあるかどうかは，応答の last で分かる．
        /// </returns>
        public byte[][] BuildResponse(string session, long? since)
        {
            // 以降はこの時点の中身だけを見る．途中でメインスレッドが差し替えても影響を受けない
            State state = _state;
            Entry[] entries = state.Entries;

            int start = 0;
            if (since.HasValue && session != null && session == state.Session)
            {
                start = entries.Length;
                while (start > 0 && entries[start - 1].Sequence > since.Value)
                {
                    start--;
                }
            }

            var header = new StringBuilder(160);
            header.Append("{\"schema\":").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            header.Append(",\"plugin\":");
            TelemetryJsonWriter.AppendString(header, _pluginVersion);
            header.Append(",\"session\":");
            TelemetryJsonWriter.AppendString(header, state.Session);
            header.Append(",\"capacity\":").Append(_capacity.ToString(CultureInfo.InvariantCulture));
            header.Append(",\"first\":");
            AppendSequence(header, entries.Length > 0 ? entries[0] : null);
            header.Append(",\"last\":");
            AppendSequence(header, entries.Length > 0 ? entries[entries.Length - 1] : null);
            header.Append(",\"samples\":[");

            int count = Math.Min(entries.Length - start, _batchSize);
            var parts = new byte[count == 0 ? 2 : count * 2 + 1][];
            int index = 0;
            parts[index++] = Encoding.UTF8.GetBytes(header.ToString());
            for (int i = start; i < start + count; i++)
            {
                if (i > start)
                {
                    parts[index++] = Comma;
                }
                parts[index++] = entries[i].Json;
            }
            parts[index] = Footer;
            return parts;
        }

        private State Empty()
        {
            return new State { Session = _newSession(), Entries = NoEntries, LatestDate = null };
        }

        private static void AppendSequence(StringBuilder sb, Entry entry)
        {
            if (entry == null)
            {
                sb.Append("null");
                return;
            }
            sb.Append(entry.Sequence.ToString(CultureInfo.InvariantCulture));
        }
    }
}
