using System;
using System.Collections.Generic;
using System.Linq;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    /// <summary>
    /// 推动分析纯函数：PushPoint=上一笔 MaxEccentricPos；过推=同对径换端。
    /// </summary>
    public static class PushAnalyticsCalculator
    {
        public const double DefaultRateEps = 1e-9;
        public const int DefaultNStuck = 2;
        public const decimal DefaultRMinPct = 10.00m;
        public const decimal DefaultDfGate = 0.20m;
        public const int DefaultRuleVersion = 1;

        public static bool TryGetPairIndex(int pushPoint, out byte pairIndex)
        {
            pairIndex = 0;
            if (pushPoint < 1 || pushPoint > 12)
            {
                return false;
            }

            pairIndex = (byte)(pushPoint <= 6 ? pushPoint : pushPoint - 6);
            return true;
        }

        public static int OppositePoint(int pushPoint)
        {
            if (pushPoint < 1 || pushPoint > 12)
            {
                return 0;
            }

            return pushPoint <= 6 ? pushPoint + 6 : pushPoint - 6;
        }

        /// <summary>DF_i = |P_i - P_{i+6}|，pairIndex 1..6。</summary>
        public static decimal ComputePairDf(decimal[] points12, byte pairIndex)
        {
            if (points12 == null || points12.Length < 12 || pairIndex < 1 || pairIndex > 6)
            {
                return 0m;
            }

            var a = points12[pairIndex - 1];
            var b = points12[pairIndex - 1 + 6];
            return Math.Abs(a - b);
        }

        public static decimal? ComputePushRatePct(decimal dfBefore, decimal dfAfter, double rateEps = DefaultRateEps)
        {
            if (dfBefore <= (decimal)rateEps)
            {
                return null;
            }

            var rate = (dfBefore - dfAfter) / dfBefore * 100m;
            return Math.Round(rate, 2, MidpointRounding.AwayFromZero);
        }

        public static byte ToRepeatPushLevel(int samePointPushCount)
        {
            if (samePointPushCount <= 1) return 1;
            if (samePointPushCount == 2) return 2;
            if (samePointPushCount == 3) return 3;
            return 4;
        }

        public static bool IsOvershoot(int previousPushPoint, int currentPushPoint)
        {
            if (!TryGetPairIndex(previousPushPoint, out var prevPair)
                || !TryGetPairIndex(currentPushPoint, out var currPair))
            {
                return false;
            }

            return prevPair == currPair && previousPushPoint != currentPushPoint;
        }

        public static bool IsLowResponse(
            int samePointPushCount,
            decimal? pushRatePct,
            decimal dfBefore,
            int nStuck = DefaultNStuck,
            decimal rMinPct = DefaultRMinPct,
            decimal dfGate = DefaultDfGate)
        {
            if (samePointPushCount < nStuck || !pushRatePct.HasValue)
            {
                return false;
            }

            if (dfBefore < dfGate)
            {
                return false;
            }

            return pushRatePct.Value < rMinPct;
        }

        /// <summary>
        /// 由 Before/After 与上一事件上下文生成一条推动事件。
        /// PushPoint = before.MaxEccentricPos。
        /// </summary>
        public static bool TryBuildEvent(
            ShapingRecord before,
            ShapingRecord after,
            ShapingPushEvent previousEventOrNull,
            PushAnalyticsThresholds thresholds,
            out ShapingPushEvent pushEvent)
        {
            pushEvent = null;
            if (before == null || after == null || before.Points == null || after.Points == null)
            {
                return false;
            }

            if (before.Points.Length < 12 || after.Points.Length < 12)
            {
                return false;
            }

            // 入料基线不作推动效果事件
            if (after.CorrectionCount <= 0)
            {
                return false;
            }

            var pushPoint = before.MaxEccentricPos;
            if (!TryGetPairIndex(pushPoint, out var pairIndex))
            {
                return false;
            }

            var t = thresholds ?? PushAnalyticsThresholds.Defaults;
            var dfBefore = ComputePairDf(before.Points, pairIndex);
            var dfAfter = ComputePairDf(after.Points, pairIndex);
            var improvement = dfBefore - dfAfter;
            var ratePct = ComputePushRatePct(dfBefore, dfAfter, t.RateEps);

            var sameCount = 1;
            var isRepeat = false;
            if (previousEventOrNull != null && previousEventOrNull.PushPoint == pushPoint)
            {
                sameCount = previousEventOrNull.SamePointPushCount + 1;
                isRepeat = true;
            }

            var overshoot = previousEventOrNull != null
                && IsOvershoot(previousEventOrNull.PushPoint, pushPoint);

            var lowResponse = IsLowResponse(
                sameCount, ratePct, dfBefore, t.NStuck, t.RMinPct, t.DfGate);
            if (overshoot)
            {
                lowResponse = false;
            }

            decimal? deltaX = null;
            decimal? deltaY = null;
            decimal? moveResponse = null;
            if (before.EccentricX.HasValue && before.EccentricY.HasValue
                && after.EccentricX.HasValue && after.EccentricY.HasValue)
            {
                deltaX = after.EccentricX.Value - before.EccentricX.Value;
                deltaY = after.EccentricY.Value - before.EccentricY.Value;
                var dx = (double)deltaX.Value;
                var dy = (double)deltaY.Value;
                moveResponse = (decimal)Math.Sqrt(dx * dx + dy * dy);
            }

            pushEvent = new ShapingPushEvent
            {
                SN = after.SN,
                BeforeRecordId = before.Id,
                AfterRecordId = after.Id,
                PushPoint = (byte)pushPoint,
                PushPairIndex = pairIndex,
                DfBefore = dfBefore,
                DfAfter = dfAfter,
                DfImprovement = improvement,
                PushRatePct = ratePct,
                DeltaX = deltaX,
                DeltaY = deltaY,
                MoveResponse = moveResponse,
                SamePointPushCount = sameCount,
                IsRepeatPush = isRepeat,
                RepeatPushLevel = ToRepeatPushLevel(sameCount),
                LowResponseFlag = lowResponse,
                OvershootFlag = overshoot,
                RuleVersion = t.RuleVersion,
                ComputedAt = DateTime.UtcNow
            };
            return true;
        }

        /// <summary>主表快照：After.PushPoint = Before.MaxEccentricPos；PushDf 用 Before 上该对径 DF。</summary>
        public static void ApplyAfterSnapshot(ShapingRecord before, ShapingRecord after)
        {
            if (before == null || after == null)
            {
                return;
            }

            if (after.CorrectionCount <= 0)
            {
                after.PushPoint = null;
                after.PushPairIndex = null;
                after.PushDf = null;
                return;
            }

            var pos = before.MaxEccentricPos;
            if (!TryGetPairIndex(pos, out var pair))
            {
                after.PushPoint = null;
                after.PushPairIndex = null;
                after.PushDf = null;
                return;
            }

            after.PushPoint = (byte)pos;
            after.PushPairIndex = pair;
            after.PushDf = before.Points != null && before.Points.Length >= 12
                ? ComputePairDf(before.Points, pair)
                : (decimal?)null;
        }

        public static IReadOnlyList<ShapingPushEvent> BuildEventsForSnTimeline(
            IReadOnlyList<ShapingRecord> orderedByTime,
            PushAnalyticsThresholds thresholds)
        {
            var list = new List<ShapingPushEvent>();
            if (orderedByTime == null || orderedByTime.Count < 2)
            {
                return list;
            }

            var ordered = orderedByTime
                .OrderBy(r => r.CollectTime)
                .ThenBy(r => r.Id)
                .ToList();

            ShapingPushEvent prevEvent = null;
            for (var i = 1; i < ordered.Count; i++)
            {
                var before = ordered[i - 1];
                var after = ordered[i];
                if (!TryBuildEvent(before, after, prevEvent, thresholds, out var ev))
                {
                    continue;
                }

                list.Add(ev);
                prevEvent = ev;
            }

            return list;
        }
    }

    public sealed class PushAnalyticsThresholds
    {
        public int NStuck { get; set; } = PushAnalyticsCalculator.DefaultNStuck;
        public decimal RMinPct { get; set; } = PushAnalyticsCalculator.DefaultRMinPct;
        public decimal DfGate { get; set; } = PushAnalyticsCalculator.DefaultDfGate;
        public double RateEps { get; set; } = PushAnalyticsCalculator.DefaultRateEps;
        public int RuleVersion { get; set; } = PushAnalyticsCalculator.DefaultRuleVersion;

        public static PushAnalyticsThresholds Defaults { get; } = new PushAnalyticsThresholds();
    }
}
