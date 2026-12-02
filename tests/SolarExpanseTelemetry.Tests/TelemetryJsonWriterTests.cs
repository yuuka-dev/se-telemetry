using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Web.Script.Serialization;
using SolarExpanseTelemetry.Telemetry;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class TelemetryJsonWriterTests
    {
        private static Dictionary<string, object> Parse(string json)
        {
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        }

        private static TelemetrySnapshot Sample()
        {
            var snapshot = new TelemetrySnapshot
            {
                GameDate = new DateTime(2031, 4, 1),
                PrevGameDate = new DateTime(2031, 3, 1),
                Sequence = 3,
                MonthTick = true,
                Language = "jp",
            };
            var body = new BodySnapshot
            {
                Id = "12",
                Name = "EARTH",
                Type = "Planet",
                Population = 1200,
                Power = new PowerSnapshot { Production = 1.5, Consumption = 1.0, Stored = 0.0, Capacity = 10.0 },
            };
            body.Stock.Add(new ResourceAmount { Id = "Water", Name = "水", Value = 100.5, Prev = 90.0 });
            snapshot.Bodies.Add(body);
            return snapshot;
        }

        [Fact]
        public void 妥当なJSONで主要な項目がそろっている()
        {
            Dictionary<string, object> root = Parse(TelemetryJsonWriter.Write(Sample(), "0.1.0"));

            Assert.Equal(1, Convert.ToInt32(root["schema"]));
            Assert.Equal("ok", root["status"]);
            Assert.Equal("0.1.0", root["plugin"]);
            Assert.Equal(3, Convert.ToInt32(root["sequence"]));
            Assert.Equal(true, root["monthTick"]);
            Assert.Equal("2031-04-01", root["gameDate"]);
            Assert.Equal("2031-03-01", root["prevGameDate"]);
            Assert.Equal("jp", root["language"]);

            var bodies = (ArrayList)root["bodies"];
            var body = (Dictionary<string, object>)Assert.Single(bodies);
            Assert.Equal("12", body["id"]);
            Assert.Equal("EARTH", body["name"]);
            Assert.Equal("Planet", body["type"]);
            Assert.Equal(1200, Convert.ToInt32(body["population"]));

            var power = (Dictionary<string, object>)body["power"];
            Assert.Equal(1.5, Convert.ToDouble(power["production"]));
            Assert.Equal(1.0, Convert.ToDouble(power["consumption"]));
            Assert.Equal(0.0, Convert.ToDouble(power["stored"]));
            Assert.Equal(10.0, Convert.ToDouble(power["capacity"]));

            var stock = (Dictionary<string, object>)Assert.Single((ArrayList)body["stock"]);
            Assert.Equal("Water", stock["id"]);
            Assert.Equal("水", stock["name"]);
            Assert.Equal(100.5, Convert.ToDouble(stock["value"]));
            Assert.Equal(90.0, Convert.ToDouble(stock["prev"]));
        }

        [Fact]
        public void 文字列の特殊文字をエスケープする()
        {
            const string tricky = "引用符\" バックスラッシュ\\ 改行\n 復帰\r タブ\t 制御\u0001 日本語";
            TelemetrySnapshot snapshot = Sample();
            snapshot.Bodies[0].Name = tricky;

            string json = TelemetryJsonWriter.Write(snapshot, "0.1.0");

            // 生の制御文字が残っていると JSON として不正になる
            Assert.DoesNotContain("\n", json);
            Assert.DoesNotContain("\u0001", json);
            var body = (Dictionary<string, object>)((ArrayList)Parse(json)["bodies"])[0];
            Assert.Equal(tricky, body["name"]);
        }

        [Fact]
        public void 小数点はカルチャに関係なくピリオドで出す()
        {
            CultureInfo original = Thread.CurrentThread.CurrentCulture;
            try
            {
                // ドイツ語圏は小数点がカンマ．そのまま ToString すると JSON が壊れる
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                TelemetrySnapshot snapshot = Sample();
                snapshot.Bodies[0].Stock[0].Value = 1234.5;

                string json = TelemetryJsonWriter.Write(snapshot, "0.1.0");

                Assert.Contains("\"value\":1234.5", json);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = original;
            }
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void 有限でない数値はnullにする(double value)
        {
            TelemetrySnapshot snapshot = Sample();
            snapshot.Bodies[0].Stock[0].Value = value;
            snapshot.Bodies[0].Stock[0].Prev = value;
            snapshot.Bodies[0].Power.Production = value;

            Dictionary<string, object> root = Parse(TelemetryJsonWriter.Write(snapshot, "0.1.0"));

            var body = (Dictionary<string, object>)((ArrayList)root["bodies"])[0];
            var stock = (Dictionary<string, object>)((ArrayList)body["stock"])[0];
            Assert.Null(stock["value"]);
            Assert.Null(stock["prev"]);
            Assert.Null(((Dictionary<string, object>)body["power"])["production"]);
        }

        [Fact]
        public void 値が無い項目はnullにする()
        {
            TelemetrySnapshot snapshot = Sample();
            snapshot.GameDate = null;
            snapshot.PrevGameDate = null;
            snapshot.Language = null;
            snapshot.Bodies[0].Type = null;
            snapshot.Bodies[0].Population = null;
            snapshot.Bodies[0].Power = new PowerSnapshot();
            snapshot.Bodies[0].Stock[0].Value = null;
            snapshot.Bodies[0].Stock[0].Prev = null;

            Dictionary<string, object> root = Parse(TelemetryJsonWriter.Write(snapshot, "0.1.0"));

            Assert.Null(root["gameDate"]);
            Assert.Null(root["prevGameDate"]);
            Assert.Null(root["language"]);
            var body = (Dictionary<string, object>)((ArrayList)root["bodies"])[0];
            Assert.Null(body["type"]);
            Assert.Null(body["population"]);
            var power = (Dictionary<string, object>)body["power"];
            Assert.Null(power["production"]);
            Assert.Null(power["capacity"]);
            var stock = (Dictionary<string, object>)((ArrayList)body["stock"])[0];
            Assert.Null(stock["value"]);
            Assert.Null(stock["prev"]);
        }

        [Fact]
        public void 天体が無くても妥当なJSONになる()
        {
            var snapshot = new TelemetrySnapshot { GameDate = new DateTime(2031, 4, 1) };

            Dictionary<string, object> root = Parse(TelemetryJsonWriter.Write(snapshot, "0.1.0"));

            Assert.Empty((ArrayList)root["bodies"]);
        }

        [Fact]
        public void 待機中のJSONはstatusがwaitingで天体が空()
        {
            Dictionary<string, object> root = Parse(TelemetryJsonWriter.WriteWaiting("0.1.0"));

            Assert.Equal(1, Convert.ToInt32(root["schema"]));
            Assert.Equal("waiting", root["status"]);
            Assert.Equal("0.1.0", root["plugin"]);
            Assert.Empty((ArrayList)root["bodies"]);
        }
    }
}
