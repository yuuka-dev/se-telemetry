using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// 建設費などの一時的な出入りを，在庫の持ち主と資源ごとに貯める台帳．
    ///
    /// 前月比は在庫の差で出すので，施設や宇宙船の建設費のような 1 回きりの支出も混ざる．
    /// それを分けて数えておき，「尽きるまで」の月数からは除けるようにする．
    ///
    /// 採取から次の採取までのぶんを貯め，配信に反映したら <see cref="Clear"/> で空にする．
    /// ゲームのメインスレッドからだけ使うこと（排他はしていない）．
    /// </summary>
    internal sealed class OneOffLedger
    {
        // 持ち主はゲームの ObjectInfoData（天体 × 会社の在庫）．型を知らなくても済むよう object で持ち，
        // 同じインスタンスかどうかだけで見分ける．
        // 在庫の行（RowResourcesData）をキーにしないのは，行はゲーム側で作り直されることがあるため．
        // 持ち主と資源 ID の組なら，行が入れ替わっても同じ在庫を指せる
        private readonly Dictionary<object, Dictionary<string, double>> _amounts =
            new Dictionary<object, Dictionary<string, double>>(ReferenceComparer.Instance);

        /// <summary>出入りを記録した（持ち主，資源）の組の数．</summary>
        public int Count
        {
            get
            {
                int count = 0;
                foreach (Dictionary<string, double> byResource in _amounts.Values)
                {
                    count += byResource.Count;
                }
                return count;
            }
        }

        /// <summary>一時的な出入りを足し込む．増えたら正，減ったら負．</summary>
        /// <param name="owner">在庫の持ち主（ゲームの ObjectInfoData）．</param>
        /// <param name="resourceId">資源の ID．</param>
        public void Record(object owner, string resourceId, double change)
        {
            if (owner == null || string.IsNullOrEmpty(resourceId)
                || change == 0.0 || double.IsNaN(change) || double.IsInfinity(change))
            {
                return;
            }
            Dictionary<string, double> byResource;
            if (!_amounts.TryGetValue(owner, out byResource))
            {
                byResource = new Dictionary<string, double>(StringComparer.Ordinal);
                _amounts[owner] = byResource;
            }
            double current;
            byResource.TryGetValue(resourceId, out current);
            byResource[resourceId] = current + change;
        }

        /// <summary>貯めた出入りの合計．記録が無ければ 0．</summary>
        public double Get(object owner, string resourceId)
        {
            Dictionary<string, double> byResource;
            double amount;
            if (owner != null && resourceId != null
                && _amounts.TryGetValue(owner, out byResource)
                && byResource.TryGetValue(resourceId, out amount))
            {
                return amount;
            }
            return 0.0;
        }

        /// <summary>貯めたぶんをすべて忘れる．</summary>
        public void Clear()
        {
            _amounts.Clear();
        }

        /// <summary>Equals の上書きに左右されず，参照が同じかどうかだけで比べる．</summary>
        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            bool IEqualityComparer<object>.Equals(object x, object y)
            {
                return ReferenceEquals(x, y);
            }

            int IEqualityComparer<object>.GetHashCode(object obj)
            {
                return RuntimeHelpers.GetHashCode(obj);
            }
        }
    }
}
