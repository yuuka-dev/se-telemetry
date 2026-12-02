using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// 建設費などの一時的な出入りを，在庫の行ごとに貯める台帳．
    ///
    /// 前月比は在庫の差で出すので，施設や宇宙船の建設費のような 1 回きりの支出も混ざる．
    /// それを分けて数えておき，「尽きるまで」の月数からは除けるようにする．
    ///
    /// 採取から次の採取までのぶんを貯め，配信に反映したら <see cref="Clear"/> で空にする．
    /// ゲームのメインスレッドからだけ使うこと（排他はしていない）．
    /// </summary>
    internal sealed class OneOffLedger
    {
        // キーはゲームの在庫の行（RowResourcesData）そのもの．
        // 行の型を知らなくても済むよう object で持ち，同じインスタンスかどうかだけで見分ける
        private readonly Dictionary<object, double> _amounts = new Dictionary<object, double>(ReferenceComparer.Instance);

        /// <summary>出入りを記録した行の数．</summary>
        public int Count
        {
            get { return _amounts.Count; }
        }

        /// <summary>行の一時的な出入りを足し込む．増えたら正，減ったら負．</summary>
        public void Record(object row, double change)
        {
            if (row == null || change == 0.0 || double.IsNaN(change) || double.IsInfinity(change))
            {
                return;
            }
            double current;
            _amounts.TryGetValue(row, out current);
            _amounts[row] = current + change;
        }

        /// <summary>行に貯めた出入りの合計．記録が無ければ 0．</summary>
        public double Get(object row)
        {
            double amount;
            return row != null && _amounts.TryGetValue(row, out amount) ? amount : 0.0;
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
