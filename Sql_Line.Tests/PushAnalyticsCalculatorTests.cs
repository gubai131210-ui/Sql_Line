using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class PushAnalyticsCalculatorTests
    {
        private static ShapingRecord MakeRecord(
            long id, string sn, int cc, int maxPos, decimal[] points,
            decimal? x = null, decimal? y = null)
        {
            return new ShapingRecord
            {
                Id = id,
                SN = sn,
                CorrectionCount = cc,
                MeasureIndex = cc + 1,
                MaxEccentricPos = maxPos,
                Points = points,
                EccentricX = x,
                EccentricY = y,
                CollectTime = DateTime.Now.AddMinutes(id)
            };
        }

        [Test]
        public void PairIndex_MapsEndpoints()
        {
            Assert.That(PushAnalyticsCalculator.TryGetPairIndex(1, out var p1), Is.True);
            Assert.That(p1, Is.EqualTo(1));
            Assert.That(PushAnalyticsCalculator.TryGetPairIndex(7, out var p7), Is.True);
            Assert.That(p7, Is.EqualTo(1));
            Assert.That(PushAnalyticsCalculator.TryGetPairIndex(8, out var p8), Is.True);
            Assert.That(p8, Is.EqualTo(2));
        }

        [Test]
        public void PushRatePct_RoundsToTwoDecimals()
        {
            var pct = PushAnalyticsCalculator.ComputePushRatePct(0.80m, 0.76m);
            Assert.That(pct, Is.EqualTo(5.00m));
        }

        [Test]
        public void PushPoint_ComesFromBeforeMaxEccentricPos()
        {
            var pts = new decimal[12];
            pts[0] = 0.2m;
            pts[6] = 0.8m;
            var before = MakeRecord(1, "SN1", 0, 1, pts, 0.1m, 0.2m);
            var afterPts = (decimal[])pts.Clone();
            afterPts[0] = 0.3m;
            afterPts[6] = 0.7m;
            var after = MakeRecord(2, "SN1", 1, 1, afterPts, 0.05m, 0.1m);

            Assert.That(PushAnalyticsCalculator.TryBuildEvent(before, after, null, null, out var ev), Is.True);
            Assert.That(ev.PushPoint, Is.EqualTo(1));
            Assert.That(ev.PushPairIndex, Is.EqualTo(1));
            Assert.That(ev.SamePointPushCount, Is.EqualTo(1));
            Assert.That(ev.IsRepeatPush, Is.False);
            Assert.That(ev.OvershootFlag, Is.False);
        }

        [Test]
        public void Overshoot_SamePairSwitchEndpoints()
        {
            var pts = new decimal[12];
            pts[0] = 0.2m;
            pts[6] = 0.8m;
            var before = MakeRecord(1, "SN1", 0, 1, pts);
            var mid = MakeRecord(2, "SN1", 1, 7, pts);
            var after = MakeRecord(3, "SN1", 2, 7, pts);

            Assert.That(PushAnalyticsCalculator.TryBuildEvent(before, mid, null, null, out var e1), Is.True);
            Assert.That(e1.PushPoint, Is.EqualTo(1));
            Assert.That(PushAnalyticsCalculator.TryBuildEvent(mid, after, e1, null, out var e2), Is.True);
            Assert.That(e2.PushPoint, Is.EqualTo(7));
            Assert.That(e2.OvershootFlag, Is.True);
            Assert.That(e2.LowResponseFlag, Is.False);
        }

        [Test]
        public void SamePointPushCount_Increments()
        {
            var pts = new decimal[12];
            pts[0] = 0.1m;
            pts[6] = 0.9m;
            var r0 = MakeRecord(1, "A", 0, 1, pts);
            var r1 = MakeRecord(2, "A", 1, 1, pts);
            var r2 = MakeRecord(3, "A", 2, 1, pts);

            PushAnalyticsCalculator.TryBuildEvent(r0, r1, null, null, out var e1);
            PushAnalyticsCalculator.TryBuildEvent(r1, r2, e1, null, out var e2);
            Assert.That(e1.SamePointPushCount, Is.EqualTo(1));
            Assert.That(e2.SamePointPushCount, Is.EqualTo(2));
            Assert.That(e2.IsRepeatPush, Is.True);
        }

        [Test]
        public void LowResponse_WhenRepeatAndLowRate()
        {
            var ptsBefore = new decimal[12];
            ptsBefore[0] = 0.2m;
            ptsBefore[6] = 1.0m; // DF=0.8
            var ptsAfter = new decimal[12];
            ptsAfter[0] = 0.232m;
            ptsAfter[6] = 1.0m; // DF=0.768, rate=4%

            var r0 = MakeRecord(1, "A", 0, 1, ptsBefore);
            var r1 = MakeRecord(2, "A", 1, 1, ptsBefore);
            var r2 = MakeRecord(3, "A", 2, 1, ptsAfter);

            PushAnalyticsCalculator.TryBuildEvent(r0, r1, null, null, out var e1);
            PushAnalyticsCalculator.TryBuildEvent(r1, r2, e1, null, out var e2);
            Assert.That(e2.SamePointPushCount, Is.EqualTo(2));
            Assert.That(e2.PushRatePct.HasValue, Is.True);
            Assert.That(e2.PushRatePct.Value, Is.LessThan(10m));
            Assert.That(e2.LowResponseFlag, Is.True);
        }

        [Test]
        public void DuplicateCc_TimelineStillBuildsTwoEvents()
        {
            var pts = new decimal[12];
            pts[1] = 0.3m;
            pts[7] = 0.9m;
            var records = new List<ShapingRecord>
            {
                MakeRecord(1, "S", 0, 2, pts),
                MakeRecord(2, "S", 11, 2, pts),
                MakeRecord(3, "S", 11, 2, pts)
            };
            var events = PushAnalyticsCalculator.BuildEventsForSnTimeline(records, null);
            Assert.That(events.Count, Is.EqualTo(2));
            Assert.That(events[0].AfterRecordId, Is.EqualTo(2));
            Assert.That(events[1].AfterRecordId, Is.EqualTo(3));
        }

        [Test]
        public void ApplyAfterSnapshot_NullWhenCcZero()
        {
            var pts = new decimal[12];
            var before = MakeRecord(1, "S", 0, 3, pts);
            var after = MakeRecord(2, "S", 0, 3, pts);
            PushAnalyticsCalculator.ApplyAfterSnapshot(before, after);
            Assert.That(after.PushPoint, Is.Null);
        }

        [Test]
        public void Histogram_BucketsInclude6To10AndOver10()
        {
            var sns = new[]
            {
                new SnFinalSummary { SN = "a", TotalPushCount = 0 },
                new SnFinalSummary { SN = "b", TotalPushCount = 6 },
                new SnFinalSummary { SN = "c", TotalPushCount = 10 },
                new SnFinalSummary { SN = "d", TotalPushCount = 11 }
            };
            var h = DataAnalysisAggregator.BuildFinalPushCountHistogram(sns);
            Assert.That(h[0], Is.EqualTo(1));
            Assert.That(h[6], Is.EqualTo(2));
            Assert.That(h[7], Is.EqualTo(1));
        }

        [Test]
        public void Spc_IncludesZeroPushSn()
        {
            var t0 = new DateTime(2026, 1, 1, 10, 0, 0);
            var sns = new[]
            {
                new SnFinalSummary { SN = "A", TotalPushCount = 0, BucketTime = t0.AddMinutes(5) },
                new SnFinalSummary { SN = "B", TotalPushCount = 0, BucketTime = t0.AddMinutes(10) },
                new SnFinalSummary { SN = "C", TotalPushCount = 3, BucketTime = t0.AddMinutes(15) }
            };
            var buckets = DataAnalysisAggregator.BuildSpcBuckets(sns, 60, t0, t0.AddHours(1));
            Assert.That(buckets.Count, Is.EqualTo(1));
            Assert.That(buckets[0].SnCount, Is.EqualTo(3));
            Assert.That(buckets[0].AvgPushCount, Is.EqualTo(1.0).Within(1e-9));
        }
    }
}
