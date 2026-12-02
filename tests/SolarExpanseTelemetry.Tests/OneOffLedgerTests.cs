using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using SolarExpanseTelemetry.Telemetry;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class OneOffLedgerTests
    {
        /// <summary>
        /// 在庫の持ち主（ゲームの ObjectInfoData）の代わり．
        /// 中身が同じでも別の持ち主として扱われることを確かめるため，等値比較を上書きする．
        /// </summary>
        private sealed class Owner
        {
            public override bool Equals(object obj)
            {
                return obj is Owner;
            }

            public override int GetHashCode()
            {
                return 1;
            }
        }

        [Fact]
        public void 何も記録していなければゼロ()
        {
            var ledger = new OneOffLedger();

            Assert.Equal(0.0, ledger.Get(new Owner(), "metal"));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void 同じ持ち主と資源への出入りは足し合わせる()
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();

            // 建設費を 2 回払い，1 件を取り消して払い戻された
            ledger.Record(earth, "metal", -500);
            ledger.Record(earth, "metal", -120.5);
            ledger.Record(earth, "metal", 500);

            Assert.Equal(-120.5, ledger.Get(earth, "metal"));
            Assert.Equal(1, ledger.Count);
        }

        [Fact]
        public void 資源が違えば混ざらない()
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();

            ledger.Record(earth, "metal", -500);
            ledger.Record(earth, "glass", -30);

            Assert.Equal(-500.0, ledger.Get(earth, "metal"));
            Assert.Equal(-30.0, ledger.Get(earth, "glass"));
            Assert.Equal(0.0, ledger.Get(earth, "water"));
            // 資源 ID は大文字小文字も含めて一致したものだけ
            Assert.Equal(0.0, ledger.Get(earth, "METAL"));
            Assert.Equal(2, ledger.Count);
        }

        [Fact]
        public void 持ち主は参照で見分ける()
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();
            var mars = new Owner();

            ledger.Record(earth, "metal", -500);
            ledger.Record(mars, "metal", -30);

            // Equals が等しいと答える持ち主でも，別のインスタンスなら混ざらない
            Assert.Equal(-500.0, ledger.Get(earth, "metal"));
            Assert.Equal(-30.0, ledger.Get(mars, "metal"));
            Assert.Equal(2, ledger.Count);
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void 変化なしや数として扱えない値は記録しない(double change)
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();

            ledger.Record(earth, "metal", change);

            Assert.Equal(0.0, ledger.Get(earth, "metal"));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void 持ち主や資源が欠けていても例外にならない()
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();

            ledger.Record(null, "metal", -10);
            ledger.Record(earth, null, -10);
            ledger.Record(earth, "", -10);

            Assert.Equal(0.0, ledger.Get(null, "metal"));
            Assert.Equal(0.0, ledger.Get(earth, null));
            Assert.Equal(0.0, ledger.Get(earth, ""));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void Clearすると貯めたぶんを忘れる()
        {
            var ledger = new OneOffLedger();
            var earth = new Owner();
            ledger.Record(earth, "metal", -500);

            ledger.Clear();

            Assert.Equal(0.0, ledger.Get(earth, "metal"));
            Assert.Equal(0, ledger.Count);

            // 忘れたあとも，また貯められる
            ledger.Record(earth, "metal", -20);
            Assert.Equal(-20.0, ledger.Get(earth, "metal"));
        }

        [Fact]
        public void 一時的な出入りはJSONのoneOffに出る()
        {
            var snapshot = new TelemetrySnapshot();
            var body = new BodySnapshot { Id = "66", Name = "地球" };
            body.Stock.Add(new ResourceAmount { Id = "metal", Name = "金属", Value = 14600, Prev = 15130, OneOff = -500 });
            body.Stock.Add(new ResourceAmount { Id = "water", Name = "水", Value = 820, Prev = 905, OneOff = 0 });
            // 追跡できないとき（フック先が見つからない，など）は null
            body.Stock.Add(new ResourceAmount { Id = "fuel", Name = "燃料", Value = 379, Prev = 412 });
            snapshot.Bodies.Add(body);

            string json = TelemetryJsonWriter.Write(snapshot, "0.1.0");

            var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var stock = (ArrayList)((Dictionary<string, object>)((ArrayList)root["bodies"])[0])["stock"];
            Assert.Equal(-500.0, System.Convert.ToDouble(((Dictionary<string, object>)stock[0])["oneOff"]));
            Assert.Equal(0.0, System.Convert.ToDouble(((Dictionary<string, object>)stock[1])["oneOff"]));
            Assert.Null(((Dictionary<string, object>)stock[2])["oneOff"]);
        }
    }
}
