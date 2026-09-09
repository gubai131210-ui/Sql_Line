using System;
using System.Collections.Generic;
using System.Linq;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    /// <summary>数据分析页六图聚合（纯内存，一次查询后切片）。</summary>
    public static class DataAnalysisAggregator
    {
        public static readonly string[] PushCountBucketLabels =
        {
            "0", "1", "2", "3", "4", "5", "6-10", ">10"
        };

        public static int[] BuildFinalPushCountHistogram(IEnumerable<SnFinalSummary> snSummaries)
        {
            var counts = new int[8];
            if (snSummaries == null)
            {
                return counts;
            }

            foreach (var sn in snSummaries)
            {
                var n = sn.TotalPushCount;
                if (n <= 0) counts[0]++;
                else if (n == 1) counts[1]++;
                else if (n == 2) counts[2]++;
                else if (n == 3) counts[3]++;
                else if (n == 4) counts[4]++;
                else if (n == 5) counts[5]++;
                else if (n <= 10) counts[6]++;
                else counts[7]++;
            }

            return counts;
        }

        public static int[] BuildPushPointCounts(IEnumerable<PushEventAnalysisRow> events)
        {
            var counts = new int[12];
            if (events == null)
            {
                return counts;
            }

            foreach (var e in events)
            {
                if (e.PushPoint >= 1 && e.PushPoint <= 12)
                {
                    counts[e.PushPoint - 1]++;
                }
            }

            return counts;
        }

        public static void BuildPointRates(
            IEnumerable<PushEventAnalysisRow> events,
            out double[] lowResponseRatePct,
            out double[] overshootRatePct)
        {
            lowResponseRatePct = new double[12];
            overshootRatePct = new double[12];
            var total = new int[12];
            var low = new int[12];
            var over = new int[12];
            if (events != null)
            {
                foreach (var e in events)
                {
                    if (e.PushPoint < 1 || e.PushPoint > 12) continue;
                    var i = e.PushPoint - 1;
                    total[i]++;
                    if (e.LowResponseFlag) low[i]++;
                    if (e.OvershootFlag) over[i]++;
                }
            }

            for (var i = 0; i < 12; i++)
            {
                if (total[i] == 0)
                {
                    lowResponseRatePct[i] = 0;
                    overshootRatePct[i] = 0;
                }
                else
                {
                    lowResponseRatePct[i] = 100.0 * low[i] / total[i];
                    overshootRatePct[i] = 100.0 * over[i] / total[i];
                }
            }
        }

        public static IReadOnlyList<SpcBucket> BuildSpcBuckets(
            IEnumerable<SnFinalSummary> snSummaries,
            int intervalMinutes,
            DateTime rangeStart,
            DateTime rangeEnd)
        {
            var result = new List<SpcBucket>();
            if (snSummaries == null || intervalMinutes <= 0)
            {
                return result;
            }

            var list = snSummaries.ToList();
            if (list.Count == 0)
            {
                return result;
            }

            var span = TimeSpan.FromMinutes(intervalMinutes);
            // Align buckets to interval from rangeStart
            var t0 = AlignDown(rangeStart, span);
            for (var t = t0; t <= rangeEnd; t = t.Add(span))
            {
                var t1 = t.Add(span);
                var inBucket = list
                    .Where(s => s.BucketTime >= t && s.BucketTime < t1)
                    .ToList();
                if (inBucket.Count == 0)
                {
                    continue;
                }

                var avg = inBucket.Average(s => (double)s.TotalPushCount);
                result.Add(new SpcBucket
                {
                    BucketStart = t,
                    BucketEnd = t1,
                    SnCount = inBucket.Count,
                    AvgPushCount = avg
                });
            }

            if (result.Count > 0)
            {
                var values = result.Select(b => b.AvgPushCount).ToArray();
                var cl = values.Average();
                var s = values.Length <= 1
                    ? 0
                    : Math.Sqrt(values.Sum(v => (v - cl) * (v - cl)) / (values.Length - 1));
                foreach (var b in result)
                {
                    b.Cl = cl;
                    b.Ucl = cl + 3 * s;
                    b.Lcl = Math.Max(0, cl - 3 * s);
                }
            }

            return result;
        }

        public static IReadOnlyList<double>[] BuildPushRateSeriesByPoint(IEnumerable<PushEventAnalysisRow> events)
        {
            var series = new List<double>[12];
            for (var i = 0; i < 12; i++)
            {
                series[i] = new List<double>();
            }

            if (events == null)
            {
                return series;
            }

            foreach (var e in events)
            {
                if (!e.PushRatePct.HasValue) continue;
                if (e.PushPoint < 1 || e.PushPoint > 12) continue;
                series[e.PushPoint - 1].Add((double)e.PushRatePct.Value);
            }

            return series;
        }

        private static DateTime AlignDown(DateTime value, TimeSpan span)
        {
            var ticks = span.Ticks;
            if (ticks <= 0)
            {
                return value;
            }

            return new DateTime(value.Ticks - (value.Ticks % ticks), value.Kind);
        }

        /// <summary>
        /// 零次%/高次%：分母=窗内 SN；分子用全历史 MAX(CC)=TotalPushCount；高次为 &gt; threshold。
        /// </summary>
        public static void ComputeFinalPushSharePercents(
            IReadOnlyList<SnFinalSummary> snSummaries,
            int highCorrectionThreshold,
            out double? zeroPercent,
            out double? highPercent)
        {
            zeroPercent = null;
            highPercent = null;
            if (snSummaries == null || snSummaries.Count == 0)
            {
                return;
            }

            var total = snSummaries.Count;
            var zero = 0;
            var high = 0;
            for (var i = 0; i < total; i++)
            {
                var n = snSummaries[i].TotalPushCount;
                if (n == 0) zero++;
                if (n > highCorrectionThreshold) high++;
            }

            zeroPercent = 100.0 * zero / total;
            highPercent = 100.0 * high / total;
        }
    }

    public sealed class SpcBucket
    {
        public DateTime BucketStart { get; set; }
        public DateTime BucketEnd { get; set; }
        public int SnCount { get; set; }
        public double AvgPushCount { get; set; }
        public double Cl { get; set; }
        public double Ucl { get; set; }
        public double Lcl { get; set; }
    }
}
