using System;
using System.Linq;
using SolarExpanseTelemetry.Telemetry;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class SnapshotHistoryTests
    {
        /// <summary>天体 1 つ・資源 1 つ以上のスナップショットを作る．引数は (資源 ID, 量) の並び．</summary>
        private static TelemetrySnapshot Snapshot(DateTime date, string bodyId, params object[] idAndValue)
        {
            var snapshot = new TelemetrySnapshot { GameDate = date };
            snapshot.Bodies.Add(Body(bodyId, idAndValue));
            return snapshot;
        }

        private static BodySnapshot Body(string bodyId, params object[] idAndValue)
        {
            var body = new BodySnapshot { Id = bodyId, Name = bodyId };
            for (int i = 0; i < idAndValue.Length; i += 2)
            {
                body.Stock.Add(new ResourceAmount
                {
                    Id = (string)idAndValue[i],
                    Name = (string)idAndValue[i],
                    Value = Convert.ToDouble(idAndValue[i + 1]),
                });
            }
            return body;
        }

        private static ResourceAmount Find(TelemetrySnapshot snapshot, string resourceId, int bodyIndex = 0)
        {
            return snapshot.Bodies[bodyIndex].Stock.SingleOrDefault(r => r.Id == resourceId);
        }

        [Fact]
        public void 初回は前回値も前回日付も無い()
        {
            var history = new SnapshotHistory();
            TelemetrySnapshot first = Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0);

            history.Apply(first);

            Assert.Null(Find(first, "Water").Prev);
            Assert.Null(first.PrevGameDate);
            Assert.Equal(1, first.Sequence);
        }

        [Fact]
        public void 二回目は前回の量と日付が入る()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0));
            TelemetrySnapshot second = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 80.0);

            history.Apply(second);

            Assert.Equal(100.0, Find(second, "Water").Prev);
            Assert.Equal(80.0, Find(second, "Water").Value);
            Assert.Equal(new DateTime(2031, 3, 1), second.PrevGameDate);
            Assert.Equal(2, second.Sequence);
        }

        [Fact]
        public void 量がゼロで前回もゼロか不明の資源は出さない()
        {
            var history = new SnapshotHistory();
            TelemetrySnapshot first = Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0, "Iron", 0.0);

            history.Apply(first);

            Assert.NotNull(Find(first, "Water"));
            Assert.Null(Find(first, "Iron"));

            TelemetrySnapshot second = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 100.0, "Iron", 0.0);
            history.Apply(second);

            Assert.Null(Find(second, "Iron"));
        }

        [Fact]
        public void ゼロになった月は出し次の月から出さない()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 50.0));

            // 枯渇した月は「50 → 0」として見せる
            TelemetrySnapshot depleted = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 0.0);
            history.Apply(depleted);
            Assert.Equal(0.0, Find(depleted, "Water").Value);
            Assert.Equal(50.0, Find(depleted, "Water").Prev);

            // その次の月は「0 → 0」なので出さない
            TelemetrySnapshot after = Snapshot(new DateTime(2031, 5, 1), "earth", "Water", 0.0);
            history.Apply(after);
            Assert.Null(Find(after, "Water"));
        }

        [Fact]
        public void ゼロから増えた資源は前回値ゼロで出す()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 0.0));
            TelemetrySnapshot second = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 30.0);

            history.Apply(second);

            Assert.Equal(0.0, Find(second, "Water").Prev);
        }

        [Fact]
        public void 同じ資源でも天体が違えば前回値は混ざらない()
        {
            var history = new SnapshotHistory();
            var first = new TelemetrySnapshot { GameDate = new DateTime(2031, 3, 1) };
            first.Bodies.Add(Body("earth", "Water", 100.0));
            first.Bodies.Add(Body("mars", "Water", 5.0));
            history.Apply(first);

            var second = new TelemetrySnapshot { GameDate = new DateTime(2031, 4, 1) };
            second.Bodies.Add(Body("earth", "Water", 90.0));
            second.Bodies.Add(Body("mars", "Water", 7.0));
            history.Apply(second);

            Assert.Equal(100.0, Find(second, "Water", 0).Prev);
            Assert.Equal(5.0, Find(second, "Water", 1).Prev);
        }

        [Fact]
        public void 新しく現れた天体は前回値が無い()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0));

            var second = new TelemetrySnapshot { GameDate = new DateTime(2031, 4, 1) };
            second.Bodies.Add(Body("earth", "Water", 90.0));
            second.Bodies.Add(Body("moon", "Water", 3.0));
            history.Apply(second);

            Assert.Null(Find(second, "Water", 1).Prev);
        }

        [Fact]
        public void Resetすると前回値を忘れる()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0));

            history.Reset();
            TelemetrySnapshot afterReset = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 80.0);
            history.Apply(afterReset);

            Assert.Null(Find(afterReset, "Water").Prev);
            Assert.Null(afterReset.PrevGameDate);
        }

        [Fact]
        public void 量が読めなかった資源はnullのまま出し次回の前回値にしない()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0));

            // ゼロ扱いにすると「枯渇した」と見分けがつかないので，null のまま残す
            TelemetrySnapshot unreadable = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 0.0);
            unreadable.Bodies[0].Stock[0].Value = null;
            history.Apply(unreadable);

            Assert.Null(Find(unreadable, "Water").Value);
            Assert.Equal(100.0, Find(unreadable, "Water").Prev);

            // 読めなかった回は前回値として使えない
            TelemetrySnapshot next = Snapshot(new DateTime(2031, 5, 1), "earth", "Water", 70.0);
            history.Apply(next);

            Assert.Equal(70.0, Find(next, "Water").Value);
            Assert.Null(Find(next, "Water").Prev);
        }

        [Fact]
        public void 日付が読めなくても前回値は引き継ぐ()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2031, 3, 1), "earth", "Water", 100.0));

            TelemetrySnapshot undated = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 80.0);
            undated.GameDate = null;
            history.Apply(undated);

            Assert.Equal(100.0, Find(undated, "Water").Prev);
            Assert.Equal(new DateTime(2031, 3, 1), undated.PrevGameDate);

            // 日付が読めなかった回のあとでも，例外にならず続けられる
            TelemetrySnapshot next = Snapshot(new DateTime(2031, 5, 1), "earth", "Water", 60.0);
            history.Apply(next);

            Assert.Equal(80.0, Find(next, "Water").Prev);
            Assert.Null(next.PrevGameDate);
        }

        [Fact]
        public void 日付が戻ったら別のセーブとみなして前回値を忘れる()
        {
            var history = new SnapshotHistory();
            history.Apply(Snapshot(new DateTime(2035, 1, 1), "earth", "Water", 100.0));

            TelemetrySnapshot older = Snapshot(new DateTime(2031, 4, 1), "earth", "Water", 80.0);
            history.Apply(older);

            Assert.Null(Find(older, "Water").Prev);
            Assert.Null(older.PrevGameDate);
        }
    }
}
