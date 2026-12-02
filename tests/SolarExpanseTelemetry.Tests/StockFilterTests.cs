using System.Collections.Generic;
using System.Linq;
using SolarExpanseTelemetry.Telemetry;
using Xunit;

namespace SolarExpanseTelemetry.Tests
{
    public class StockFilterTests
    {
        private static ResourceAmount Resource(string id, double value)
        {
            return new ResourceAmount { Id = id, Name = id, Value = value };
        }

        [Theory]
        [InlineData("id_resource_human")]
        [InlineData("id_resource_energy")]
        public void 人口と蓄電量を表す資源は除外対象(string resourceId)
        {
            Assert.True(StockFilter.IsExcluded(resourceId));
        }

        [Theory]
        [InlineData("id_resource_metal")]
        [InlineData("id_resource_oxygen")]
        [InlineData("id_resource_fuel")]
        // 大文字小文字や前後の違いで巻き込まない
        [InlineData("ID_RESOURCE_HUMAN")]
        [InlineData("id_resource_human_food")]
        [InlineData("id_resource_energy_cell")]
        [InlineData("")]
        [InlineData(null)]
        public void それ以外の資源は除外しない(string resourceId)
        {
            Assert.False(StockFilter.IsExcluded(resourceId));
        }

        [Fact]
        public void 在庫の一覧から人間とエネルギーだけを取り除く()
        {
            // 実機の地球の在庫に近い並び
            var stock = new List<ResourceAmount>
            {
                Resource("id_resource_alloy", 30),
                Resource("id_resource_energy", 75),
                Resource("id_resource_fuel", 379.44),
                Resource("id_resource_human", 1670),
                Resource("id_resource_metal", 15081.87),
            };

            StockFilter.RemoveExcluded(stock);

            Assert.Equal(
                new[] { "id_resource_alloy", "id_resource_fuel", "id_resource_metal" },
                stock.Select(resource => resource.Id).ToArray());
        }

        [Fact]
        public void 除外対象しか無ければ空になる()
        {
            var stock = new List<ResourceAmount>
            {
                Resource("id_resource_human", 10),
                Resource("id_resource_energy", 5),
            };

            StockFilter.RemoveExcluded(stock);

            Assert.Empty(stock);
        }

        [Fact]
        public void 空やnullの一覧でも例外にならない()
        {
            var empty = new List<ResourceAmount>();

            StockFilter.RemoveExcluded(empty);
            StockFilter.RemoveExcluded(null);

            Assert.Empty(empty);
        }

        [Fact]
        public void 除外したあとのJSONに人間とエネルギーは出ない()
        {
            var snapshot = new TelemetrySnapshot();
            var body = new BodySnapshot { Id = "66", Name = "地球", Population = 1670 };
            body.Power.Stored = 75;
            body.Stock.Add(Resource("id_resource_energy", 75));
            body.Stock.Add(Resource("id_resource_human", 1670));
            body.Stock.Add(Resource("id_resource_metal", 15081.87));
            snapshot.Bodies.Add(body);

            StockFilter.RemoveExcluded(body.Stock);
            new SnapshotHistory().Apply(snapshot);
            string json = TelemetryJsonWriter.Write(snapshot, "0.1.0");

            Assert.DoesNotContain("id_resource_human", json);
            Assert.DoesNotContain("id_resource_energy", json);
            Assert.Contains("id_resource_metal", json);
            // 人口と蓄電量そのものは，専用の欄に残っている
            Assert.Contains("\"population\":1670", json);
            Assert.Contains("\"stored\":75", json);
        }
    }
}
