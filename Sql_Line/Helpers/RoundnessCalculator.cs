using System;
using System.Linq;

namespace Sql_Line.Helpers
{
    /// <summary>
    /// 12 点圆度：按机台角序（12 在正上、逆时针）布点，最小二乘圆拟合后映射到 0～1。
    /// </summary>
    public static class RoundnessCalculator
    {
        /// <summary>
        /// 角序索引 0..11 → 测量点号：0→12，1→1，…，11→11。
        /// </summary>
        public static int PointNumberFromAngularIndex(int angularIndex)
        {
            if (angularIndex < 0 || angularIndex > 11)
            {
                throw new ArgumentOutOfRangeException(nameof(angularIndex));
            }

            return angularIndex == 0 ? 12 : angularIndex;
        }

        /// <summary>
        /// score = clamp(1 - ΔR / (radarMax - radarMin), 0, 1)，ΔR = Rmax - Rmin。
        /// </summary>
        public static double ComputeScore(decimal[] points, double radarMin, double radarMax)
        {
            if (points == null || points.Length < 12)
            {
                return 0;
            }

            var span = radarMax - radarMin;
            if (span <= 0)
            {
                return 0;
            }

            var xs = new double[12];
            var ys = new double[12];
            for (var i = 0; i < 12; i++)
            {
                var pointNo = PointNumberFromAngularIndex(i);
                var r = (double)points[pointNo - 1];
                var angleDeg = 90.0 + i * 30.0;
                var rad = angleDeg * Math.PI / 180.0;
                xs[i] = r * Math.Cos(rad);
                ys[i] = r * Math.Sin(rad);
            }

            if (!TryFitCircle(xs, ys, out var cx, out var cy, out _))
            {
                return 0;
            }

            var distances = new double[12];
            for (var i = 0; i < 12; i++)
            {
                var dx = xs[i] - cx;
                var dy = ys[i] - cy;
                distances[i] = Math.Sqrt(dx * dx + dy * dy);
            }

            var deltaR = distances.Max() - distances.Min();
            var score = 1.0 - (deltaR / span);
            if (score < 0) return 0;
            if (score > 1) return 1;
            return score;
        }

        /// <summary>代数圆拟合（Kåsa）：x²+y²+Dx+Ey+F=0。</summary>
        public static bool TryFitCircle(double[] xs, double[] ys, out double cx, out double cy, out double radius)
        {
            cx = cy = radius = 0;
            if (xs == null || ys == null || xs.Length != ys.Length || xs.Length < 3)
            {
                return false;
            }

            var n = xs.Length;
            double sumX = 0, sumY = 0, sumX2 = 0, sumY2 = 0, sumXY = 0;
            double sumX3 = 0, sumY3 = 0, sumX2Y = 0, sumXY2 = 0;
            for (var i = 0; i < n; i++)
            {
                var x = xs[i];
                var y = ys[i];
                var x2 = x * x;
                var y2 = y * y;
                sumX += x;
                sumY += y;
                sumX2 += x2;
                sumY2 += y2;
                sumXY += x * y;
                sumX3 += x2 * x;
                sumY3 += y2 * y;
                sumX2Y += x2 * y;
                sumXY2 += x * y2;
            }

            // 正规方程 for D,E,F in x²+y² + D x + E y + F = 0
            var a11 = sumX2;
            var a12 = sumXY;
            var a13 = sumX;
            var a21 = sumXY;
            var a22 = sumY2;
            var a23 = sumY;
            var a31 = sumX;
            var a32 = sumY;
            var a33 = n;
            var b1 = -(sumX3 + sumXY2);
            var b2 = -(sumX2Y + sumY3);
            var b3 = -(sumX2 + sumY2);

            if (!Solve3x3(a11, a12, a13, a21, a22, a23, a31, a32, a33, b1, b2, b3, out var d, out var e, out var f))
            {
                return false;
            }

            cx = -d / 2.0;
            cy = -e / 2.0;
            var r2 = (d * d + e * e) / 4.0 - f;
            if (r2 <= 0)
            {
                return false;
            }

            radius = Math.Sqrt(r2);
            return true;
        }

        private static bool Solve3x3(
            double a11, double a12, double a13,
            double a21, double a22, double a23,
            double a31, double a32, double a33,
            double b1, double b2, double b3,
            out double x1, out double x2, out double x3)
        {
            x1 = x2 = x3 = 0;
            var det =
                a11 * (a22 * a33 - a23 * a32)
                - a12 * (a21 * a33 - a23 * a31)
                + a13 * (a21 * a32 - a22 * a31);
            if (Math.Abs(det) < 1e-12)
            {
                return false;
            }

            x1 = (
                b1 * (a22 * a33 - a23 * a32)
                - a12 * (b2 * a33 - a23 * b3)
                + a13 * (b2 * a32 - a22 * b3)) / det;
            x2 = (
                a11 * (b2 * a33 - a23 * b3)
                - b1 * (a21 * a33 - a23 * a31)
                + a13 * (a21 * b3 - b2 * a31)) / det;
            x3 = (
                a11 * (a22 * b3 - b2 * a32)
                - a12 * (a21 * b3 - b2 * a31)
                + b1 * (a21 * a32 - a22 * a31)) / det;
            return true;
        }
    }
}
