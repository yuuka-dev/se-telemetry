using System;
using System.Collections.Generic;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// 在庫の一覧に出さない資源を決める．
    ///
    /// ゲームは人口と蓄電量も「資源の 1 行」として在庫の一覧に持っている．
    /// この 2 つは population と power.stored として別に出しているので，在庫からは外す．
    /// 残しておくと，WebUI の表に「人間」の枯渇予測が出てしまう．
    /// </summary>
    internal static class StockFilter
    {
        /// <summary>人口を表す資源の ID．</summary>
        public const string HumanResourceId = "id_resource_human";

        /// <summary>蓄電量を表す資源の ID．</summary>
        public const string EnergyResourceId = "id_resource_energy";

        private static readonly HashSet<string> ExcludedIds = new HashSet<string>(StringComparer.Ordinal)
        {
            HumanResourceId,
            EnergyResourceId,
        };

        /// <summary>在庫の一覧に出さない資源なら true．</summary>
        public static bool IsExcluded(string resourceId)
        {
            return resourceId != null && ExcludedIds.Contains(resourceId);
        }

        /// <summary>在庫の一覧から，出さない資源を取り除く．</summary>
        public static void RemoveExcluded(List<ResourceAmount> stock)
        {
            if (stock == null)
            {
                return;
            }
            stock.RemoveAll(resource => resource == null || IsExcluded(resource.Id));
        }
    }
}
