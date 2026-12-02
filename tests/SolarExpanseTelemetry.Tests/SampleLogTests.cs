using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using SolarExpanseTelemetry.Telemetry;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class SampleLogTests
    {
        /// <summary>セッション ID を s1, s2, … と順に出す記録を作る（本番は推測できない ID を使う）．</summary>
        private static SampleLog NewLog(int capacity = 10)
        {
            int next = 0;
            return new SampleLog(capacity, "0.1.0", () => "s" + (++next));
        }

        /// <summary>採取 1 回ぶんの JSON の代わり．通し番号だけを入れた小さな JSON．</summary>
        private static string Json(long sequence)
        {
            return "{\"sequence\":" + sequence + "}";
        }

        private static DateTime Month(int offset)
        {
            return new DateTime(2053, 1, 8).AddMonths(offset);
        }

        private static void AppendMonths(SampleLog log, int from, int to)
        {
            for (int i = from; i <= to; i++)
            {
                log.Append(i, Month(i), Json(i));
            }
        }

        /// <summary>応答の断片をつないで 1 つの文字列にする（HTTP サーバーが送る内容と同じ）．</summary>
        private static string Join(byte[][] parts)
        {
            using (var stream = new MemoryStream())
            {
                foreach (byte[] part in parts)
                {
                    stream.Write(part, 0, part.Length);
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static Dictionary<string, object> Read(SampleLog log, string session = null, long? since = null)
        {
            string json = Join(log.BuildResponse(session, since));
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        }

        private static long[] Sequences(Dictionary<string, object> response)
        {
            return ((ArrayList)response["samples"])
                .Cast<Dictionary<string, object>>()
                .Select(sample => Convert.ToInt64(sample["sequence"]))
                .ToArray();
        }

        [Fact]
        public void 空のときも妥当なJSONを返す()
        {
            SampleLog log = NewLog();

            Dictionary<string, object> response = Read(log);

            Assert.Equal(1, Convert.ToInt32(response["schema"]));
            Assert.Equal("0.1.0", response["plugin"]);
            Assert.Equal("s1", response["session"]);
            Assert.Equal(10, Convert.ToInt32(response["capacity"]));
            Assert.Null(response["first"]);
            Assert.Null(response["last"]);
            Assert.Empty((ArrayList)response["samples"]);
            Assert.Equal(0, log.Count);
        }

        [Fact]
        public void 貯めた順にすべて返す()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 3);

            Dictionary<string, object> response = Read(log);

            Assert.Equal(new long[] { 1, 2, 3 }, Sequences(response));
            Assert.Equal(1, Convert.ToInt64(response["first"]));
            Assert.Equal(3, Convert.ToInt64(response["last"]));
            Assert.Equal(3, log.Count);
        }

        [Fact]
        public void 日本語を含むJSONをそのまま返す()
        {
            SampleLog log = NewLog();
            log.Append(1, Month(1), "{\"sequence\":1,\"name\":\"地球\"}");

            Dictionary<string, object> response = Read(log);

            var sample = (Dictionary<string, object>)Assert.Single((ArrayList)response["samples"]);
            Assert.Equal("地球", sample["name"]);
        }

        [Fact]
        public void 同じセッションならsinceより後だけを返す()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 5);

            Dictionary<string, object> response = Read(log, "s1", 3);

            Assert.Equal(new long[] { 4, 5 }, Sequences(response));
            // 持っている範囲は，絞り込みに関係なく全体を知らせる
            Assert.Equal(1, Convert.ToInt64(response["first"]));
            Assert.Equal(5, Convert.ToInt64(response["last"]));
        }

        [Fact]
        public void 追いついていれば空を返す()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 5);

            Assert.Empty(Sequences(Read(log, "s1", 5)));
            Assert.Empty(Sequences(Read(log, "s1", 99)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("s0")]
        public void セッションが合わなければsinceを無視してすべて返す(string session)
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 5);

            Dictionary<string, object> response = Read(log, session, 3);

            Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, Sequences(response));
        }

        [Fact]
        public void sinceが無ければすべて返す()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 5);

            Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, Sequences(Read(log, "s1", null)));
        }

        [Fact]
        public void 上限を超えたら古いものから捨てる()
        {
            SampleLog log = NewLog(capacity: 3);
            AppendMonths(log, 1, 5);

            Dictionary<string, object> response = Read(log);

            Assert.Equal(new long[] { 3, 4, 5 }, Sequences(response));
            Assert.Equal(3, Convert.ToInt64(response["first"]));
            Assert.Equal(3, log.Count);
            // 捨てただけではセッションは変わらない
            Assert.Equal("s1", response["session"]);
        }

        [Fact]
        public void 一度に返すのは決まった件数までで古いほうから返す()
        {
            int next = 0;
            var log = new SampleLog(10, "0.1.0", () => "s" + (++next), batchSize: 2);
            AppendMonths(log, 1, 5);

            // 初めての問い合わせ．全部は返さず，古いほうから 2 件
            Dictionary<string, object> first = Read(log);
            Assert.Equal(new long[] { 1, 2 }, Sequences(first));
            // 続きがあるかどうかは last で分かる
            Assert.Equal(5, Convert.ToInt64(first["last"]));

            // 受け取った最後の番号を伝えて，追いつくまで繰り返す
            Assert.Equal(new long[] { 3, 4 }, Sequences(Read(log, "s1", 2)));
            Assert.Equal(new long[] { 5 }, Sequences(Read(log, "s1", 4)));
            Assert.Empty(Sequences(Read(log, "s1", 5)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-3)]
        public void 一度に返す件数は1件を下回らない(int batchSize)
        {
            var log = new SampleLog(10, "0.1.0", () => "s1", batchSize);
            AppendMonths(log, 1, 3);

            // 0 件ずつでは，問い合わせる側がいつまでも追いつけない
            Assert.Equal(new long[] { 1 }, Sequences(Read(log)));
        }

        [Fact]
        public void 既定では一度に240件まで返す()
        {
            var log = new SampleLog(1000, "0.1.0", () => "s1");
            for (int i = 1; i <= 300; i++)
            {
                log.Append(i, null, Json(i));
            }

            long[] sequences = Sequences(Read(log));

            Assert.Equal(SampleLog.DefaultBatchSize, sequences.Length);
            Assert.Equal(240, SampleLog.DefaultBatchSize);
            Assert.Equal(1, sequences[0]);
            Assert.Equal(240, sequences[sequences.Length - 1]);
        }

        [Fact]
        public void Clearすると空になりセッションが変わる()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 3);

            log.Clear();

            Dictionary<string, object> response = Read(log, "s1", 3);
            Assert.Equal("s2", response["session"]);
            Assert.Empty(Sequences(response));
            Assert.Equal("s2", log.Session);

            // 別のセーブの記録を足しても，前のセーブのぶんは混ざらない
            log.Append(4, new DateTime(2040, 1, 1), Json(4));
            Assert.Equal(new long[] { 4 }, Sequences(Read(log, "s1", 3)));
        }

        [Fact]
        public void 日付が戻ったら別のセーブとみなして最初からにする()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 3);

            // 古いセーブをロードし直した
            log.Append(4, Month(2), Json(4));

            Dictionary<string, object> response = Read(log);
            Assert.Equal("s2", response["session"]);
            Assert.Equal(new long[] { 4 }, Sequences(response));
        }

        [Fact]
        public void 同じ日付や日付なしでは最初からにしない()
        {
            SampleLog log = NewLog();
            log.Append(1, Month(1), Json(1));
            // ロード直後の採取と最初の月次 Tick が同じ日になることがある
            log.Append(2, Month(1), Json(2));
            // 日付が読めなかった回は判断できないので，そのまま続ける
            log.Append(3, null, Json(3));
            log.Append(4, Month(2), Json(4));

            Dictionary<string, object> response = Read(log);
            Assert.Equal("s1", response["session"]);
            Assert.Equal(new long[] { 1, 2, 3, 4 }, Sequences(response));
        }

        [Fact]
        public void 日付なしをはさんでも戻りを見分ける()
        {
            SampleLog log = NewLog();
            log.Append(1, Month(5), Json(1));
            log.Append(2, null, Json(2));

            log.Append(3, Month(1), Json(3));

            Assert.Equal(new long[] { 3 }, Sequences(Read(log)));
        }

        [Fact]
        public void 通し番号が進んでいなければ最初からにする()
        {
            SampleLog log = NewLog();
            AppendMonths(log, 1, 3);

            // 番号が戻るのは想定外．続きとして扱うと since での絞り込みが狂うので，別の記録として始め直す
            log.Append(2, Month(4), Json(2));

            Dictionary<string, object> response = Read(log);
            Assert.Equal("s2", response["session"]);
            Assert.Equal(new long[] { 2 }, Sequences(response));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void 中身の無いJSONは貯めない(string json)
        {
            SampleLog log = NewLog();

            log.Append(1, Month(1), json);

            Assert.Equal(0, log.Count);
        }

        [Theory]
        [InlineData(0, SampleLog.MinCapacity)]
        [InlineData(-5, SampleLog.MinCapacity)]
        [InlineData(500, 500)]
        [InlineData(int.MaxValue, SampleLog.MaxCapacity)]
        public void 上限は決まった範囲に収める(int requested, int expected)
        {
            var log = new SampleLog(requested, "0.1.0");

            Assert.Equal(expected, log.Capacity);
        }

        [Fact]
        public void 既定のセッションIDは作るたびに変わる()
        {
            // ゲームを起動し直すと通し番号は 1 に戻る．ID まで同じだと，開いたままの WebUI が続きと取り違える
            var first = new SampleLog(10, "0.1.0");
            var second = new SampleLog(10, "0.1.0");

            Assert.False(string.IsNullOrEmpty(first.Session));
            Assert.NotEqual(first.Session, second.Session);

            string before = first.Session;
            first.Clear();
            Assert.NotEqual(before, first.Session);
        }

        [Fact]
        public void セッションIDとバージョンに特殊な文字があっても妥当なJSONになる()
        {
            var log = new SampleLog(10, "0.1.0-\"beta\"", () => "a\"b\\c");

            Dictionary<string, object> response = Read(log);

            Assert.Equal("0.1.0-\"beta\"", response["plugin"]);
            Assert.Equal("a\"b\\c", response["session"]);
        }

        [Fact]
        public void 書き込み中に別スレッドから読んでも壊れた応答にならない()
        {
            SampleLog log = NewLog(capacity: 50);
            var serializer = new JavaScriptSerializer();
            Exception failure = null;
            bool done = false;

            var reader = new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref done))
                    {
                        var response = serializer.Deserialize<Dictionary<string, object>>(Join(log.BuildResponse(null, null)));
                        long[] sequences = Sequences(response);
                        // 1 回の応答の中では，番号は必ず連続している（途中の状態が見えていない）
                        for (int i = 1; i < sequences.Length; i++)
                        {
                            Assert.Equal(sequences[i - 1] + 1, sequences[i]);
                        }
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            reader.Start();

            for (int i = 1; i <= 2000; i++)
            {
                log.Append(i, null, Json(i));
            }
            Volatile.Write(ref done, true);
            reader.Join(5000);

            Assert.Null(failure);
        }
    }
}
