using System;
using System.Globalization;
using System.Text;

namespace SolarExpanseTelemetry.Telemetry
{
    /// <summary>
    /// スナップショットを JSON 文字列にする．
    /// 依存関係の衝突を避けるため外部の JSON ライブラリは使わず，StringBuilder で組み立てる．
    /// </summary>
    internal static class TelemetryJsonWriter
    {
        /// <summary>JSON の形を変えたら上げる番号．WebUI が互換性を判断するのに使う．</summary>
        public const int SchemaVersion = 1;

        /// <summary>採取済みのスナップショットを JSON にする．</summary>
        public static string Write(TelemetrySnapshot snapshot, string pluginVersion)
        {
            var sb = new StringBuilder(4096);
            sb.Append("{\"schema\":").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"status\":\"ok\"");
            sb.Append(",\"plugin\":");
            AppendString(sb, pluginVersion);
            sb.Append(",\"sequence\":").Append(snapshot.Sequence.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"monthTick\":").Append(snapshot.MonthTick ? "true" : "false");
            sb.Append(",\"gameDate\":");
            AppendDate(sb, snapshot.GameDate);
            sb.Append(",\"prevGameDate\":");
            AppendDate(sb, snapshot.PrevGameDate);
            sb.Append(",\"language\":");
            AppendString(sb, snapshot.Language);

            sb.Append(",\"bodies\":[");
            for (int i = 0; i < snapshot.Bodies.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }
                AppendBody(sb, snapshot.Bodies[i]);
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>まだ 1 度も採取していないときに返す JSON を作る．</summary>
        public static string WriteWaiting(string pluginVersion)
        {
            var sb = new StringBuilder(96);
            sb.Append("{\"schema\":").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"status\":\"waiting\"");
            sb.Append(",\"plugin\":");
            AppendString(sb, pluginVersion);
            sb.Append(",\"bodies\":[]}");
            return sb.ToString();
        }

        private static void AppendBody(StringBuilder sb, BodySnapshot body)
        {
            sb.Append("{\"id\":");
            AppendString(sb, body.Id);
            sb.Append(",\"name\":");
            AppendString(sb, body.Name);
            sb.Append(",\"type\":");
            AppendString(sb, body.Type);
            sb.Append(",\"population\":");
            if (body.Population.HasValue)
            {
                sb.Append(body.Population.Value.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append("null");
            }

            PowerSnapshot power = body.Power ?? new PowerSnapshot();
            sb.Append(",\"power\":{\"production\":");
            AppendNumber(sb, power.Production);
            sb.Append(",\"consumption\":");
            AppendNumber(sb, power.Consumption);
            sb.Append(",\"stored\":");
            AppendNumber(sb, power.Stored);
            sb.Append(",\"capacity\":");
            AppendNumber(sb, power.Capacity);
            sb.Append('}');

            sb.Append(",\"stock\":[");
            if (body.Stock != null)
            {
                for (int i = 0; i < body.Stock.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    ResourceAmount resource = body.Stock[i];
                    sb.Append("{\"id\":");
                    AppendString(sb, resource.Id);
                    sb.Append(",\"name\":");
                    AppendString(sb, resource.Name);
                    sb.Append(",\"value\":");
                    AppendNumber(sb, resource.Value);
                    sb.Append(",\"prev\":");
                    AppendNumber(sb, resource.Prev);
                    sb.Append(",\"oneOff\":");
                    AppendNumber(sb, resource.OneOff);
                    sb.Append('}');
                }
            }
            sb.Append("]}");
        }

        private static void AppendDate(StringBuilder sb, DateTime? date)
        {
            if (!date.HasValue)
            {
                sb.Append("null");
                return;
            }
            sb.Append('"').Append(date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('"');
        }

        /// <summary>
        /// 数値を出力する．値が無いときと，NaN・無限大のときは null にする．
        /// JSON には NaN や Infinity の表現が無く，そのまま出すとブラウザ側で構文エラーになる．
        /// </summary>
        private static void AppendNumber(StringBuilder sb, double? value)
        {
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            {
                sb.Append("null");
                return;
            }
            // カルチャによっては小数点がカンマになるので，必ず InvariantCulture を使う
            sb.Append(value.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        /// <summary>文字列を JSON の文字列として出力する．null なら null を出す．</summary>
        internal static void AppendString(StringBuilder sb, string value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
