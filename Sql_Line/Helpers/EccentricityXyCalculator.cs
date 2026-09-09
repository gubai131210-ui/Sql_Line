using System;
using System.Globalization;

namespace Sql_Line.Helpers

{

    /// <summary>

    /// 由 12 点上下测距差拟合偏心 (X,Y)。

    /// 拟合直接使用入库的 P（PLC 上减下，采集为 |raw|×0.01）；不取反，D = P。

    /// 12 点一次谐波（与 6 对对径差代数等价），Kahan 求和降低舍入误差。

    /// 详见 Docs/偏心XY算法说明.md

    /// </summary>

    public static class EccentricityXyCalculator

    {

        /// <summary>

        /// 入库时保留的小数位（高于库字段历史 4 位；库升到 DECIMAL(18,8) 后可完整写入）。

        /// </summary>

        public const int StoredDecimalPlaces = 8;

        public const int LegendDecimalPlaces = 4;

        public const int TooltipDecimalPlaces = 6;

        /// <summary>

        /// 机台角 θ（度），点 1～12：θ_k = 90 + 30·k（点12 ≡ 90°）。

        /// </summary>

        public static readonly double[] ThetaDegrees12 =

        {

            120, 150, 180, 210, 240, 270, 300, 330, 0, 30, 60, 90

        };



        /// <summary>

        /// 点 1～6 的机台角（对径对的前半；与雷达点号朝向一致）。

        /// </summary>

        public static readonly double[] ThetaDegrees =

        {

            120, 150, 180, 210, 240, 270

        };



        private static readonly double[] Cos12 = new double[12];

        private static readonly double[] Sin12 = new double[12];



        static EccentricityXyCalculator()

        {

            for (var k = 0; k < 12; k++)

            {

                var rad = ThetaDegrees12[k] * Math.PI / 180.0;

                Cos12[k] = Math.Cos(rad);

                Sin12[k] = Math.Sin(rad);

            }



            // 0° 用精确值，避免 330/0 附近的浮点抖动

            Cos12[8] = 1.0;

            Sin12[8] = 0.0;

            Cos12[2] = -1.0;

            Sin12[2] = 0.0;

            Cos12[5] = 0.0;

            Sin12[5] = -1.0;

            Cos12[11] = 0.0;

            Sin12[11] = 1.0;

        }



        /// <summary>

        /// 点数必须为 12；否则返回 false，不写假 0。

        /// X = (1/3) Σ P_k cos θ_k，Y = (1/3) Σ P_k sin θ_k（D = P，不取反）。

        /// 与 E_i = P_i − P_{i+6} 再 (1/3)Σ E_i cos θ_i 代数等价。

        /// </summary>

        public static bool TryCompute(decimal[] points12, out double x, out double y)

        {

            x = 0;

            y = 0;

            if (points12 == null || points12.Length != 12)

            {

                return false;

            }



            double sumX = 0;

            double corrX = 0;

            double sumY = 0;

            double corrY = 0;

            for (var k = 0; k < 12; k++)

            {

                var pk = (double)points12[k];

                KahanAdd(ref sumX, ref corrX, pk * Cos12[k]);

                KahanAdd(ref sumY, ref corrY, pk * Sin12[k]);

            }



            x = (sumX + corrX) / 3.0;

            y = (sumY + corrY) / 3.0;

            return true;

        }



        /// <summary>成功时返回可空 decimal（8 位、远离零舍入），供入库；失败返回 null。</summary>

        public static bool TryComputeDecimal(decimal[] points12, out decimal? eccentricX, out decimal? eccentricY)

        {

            return TryComputeDecimal(points12, out eccentricX, out eccentricY, out _);

        }

        /// <summary>成功时返回 X/Y 及偏移直径 D=2√(X²+Y²)。</summary>

        public static bool TryComputeDecimal(
            decimal[] points12,
            out decimal? eccentricX,
            out decimal? eccentricY,
            out decimal? eccentricD)

        {

            eccentricD = null;

            if (!TryCompute(points12, out var x, out var y))

            {

                eccentricX = null;

                eccentricY = null;

                return false;

            }



            eccentricX = RoundStored(x);

            eccentricY = RoundStored(y);

            eccentricD = ComputeOffsetDiameter(eccentricX, eccentricY);

            return true;

        }

        /// <summary>偏移直径 D = 2√(X²+Y²)；X 或 Y 缺失时返回 null。</summary>

        public static decimal? ComputeOffsetDiameter(decimal? x, decimal? y)

        {

            if (!x.HasValue || !y.HasValue)

            {

                return null;

            }



            return ComputeOffsetDiameter((double)x.Value, (double)y.Value);

        }

        /// <summary>偏移直径 D = 2√(X²+Y²)；X 或 Y 缺失时返回 null。</summary>

        public static decimal? ComputeOffsetDiameter(double? x, double? y)

        {

            if (!x.HasValue || !y.HasValue)

            {

                return null;

            }



            var d = 2.0 * Math.Sqrt(x.Value * x.Value + y.Value * y.Value);

            return RoundStored(d);

        }



        public static decimal RoundStored(double value)

        {

            return Math.Round((decimal)value, StoredDecimalPlaces, MidpointRounding.AwayFromZero);

        }

        /// <summary>12 槽位全非 null 时计算；否则返回 false。</summary>
        public static bool TryComputeFromSlots(decimal?[] slots, out decimal? eccentricX, out decimal? eccentricY)
        {
            return TryComputeFromSlots(slots, out eccentricX, out eccentricY, out _);
        }

        /// <summary>12 槽位全非 null 时计算 X/Y/D；否则返回 false。</summary>
        public static bool TryComputeFromSlots(
            decimal?[] slots,
            out decimal? eccentricX,
            out decimal? eccentricY,
            out decimal? eccentricD)
        {
            eccentricX = null;
            eccentricY = null;
            eccentricD = null;
            if (slots == null || slots.Length != 12)
            {
                return false;
            }

            var points = new decimal[12];
            for (var i = 0; i < 12; i++)
            {
                if (!slots[i].HasValue)
                {
                    return false;
                }

                points[i] = slots[i].Value;
            }

            return TryComputeDecimal(points, out eccentricX, out eccentricY, out eccentricD);
        }

        /// <summary>MES 原始 difference1～12：ToRadarSlots 后逐项 Abs，再拟合 X/Y/D。</summary>
        public static bool TryComputeMesFromRaw(decimal?[] mesDifferences, out decimal? eccentricX, out decimal? eccentricY)
        {
            return TryComputeMesFromRaw(mesDifferences, out eccentricX, out eccentricY, out _);
        }

        /// <summary>MES 原始 difference1～12：ToRadarSlots 后逐项 Abs，再拟合 X/Y/D。</summary>
        public static bool TryComputeMesFromRaw(
            decimal?[] mesDifferences,
            out decimal? eccentricX,
            out decimal? eccentricY,
            out decimal? eccentricD)
        {
            var slots = MesPlcPointMapper.ToRadarSlots(mesDifferences);
            var absSlots = new decimal?[12];
            for (var i = 0; i < 12; i++)
            {
                absSlots[i] = slots[i].HasValue ? Math.Abs(slots[i].Value) : (decimal?)null;
            }

            return TryComputeFromSlots(absSlots, out eccentricX, out eccentricY, out eccentricD);
        }

        public static string FormatLegend(double? value)
        {
            return FormatRoundedTrimmed(value, LegendDecimalPlaces);
        }

        public static string FormatLegend(decimal? value)
        {
            return value.HasValue ? FormatLegend((double)value.Value) : "—";
        }

        public static string FormatTooltip(double? value)
        {
            if (!value.HasValue)
            {
                return "—";
            }

            return value.Value.ToString(
                "0." + new string('#', TooltipDecimalPlaces),
                CultureInfo.InvariantCulture);
        }

        public static string FormatTooltip(decimal? value)
        {
            return value.HasValue ? FormatTooltip((double)value.Value) : "—";
        }

        /// <summary>Excel 导出：库字段 8 位原值。</summary>
        public static string FormatExport(decimal? value)
        {
            if (!value.HasValue)
            {
                return string.Empty;
            }

            return value.Value.ToString("0.########", CultureInfo.InvariantCulture);
        }

        private static string FormatRoundedTrimmed(double? value, int decimalPlaces)
        {
            if (!value.HasValue)
            {
                return "—";
            }

            var rounded = Math.Round(value.Value, decimalPlaces, MidpointRounding.AwayFromZero);
            var text = rounded.ToString(
                "0." + new string('#', decimalPlaces),
                CultureInfo.InvariantCulture);
            if (text.IndexOf('.') >= 0)
            {
                text = text.TrimEnd('0').TrimEnd('.');
            }

            return text;
        }

        private static void KahanAdd(ref double sum, ref double compensation, double value)

        {

            var y = value - compensation;

            var t = sum + y;

            compensation = (t - sum) - y;

            sum = t;

        }

    }

}


