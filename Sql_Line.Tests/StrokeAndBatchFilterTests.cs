using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class LatestBatchFilterTests
    {
        private static ShapingRecord Rec(string sn, DateTime t, long id = 0)
        {
            return new ShapingRecord
            {
                Id = id == 0 ? t.Ticks : id,
                SN = sn,
                CollectTime = t,
                Points = new decimal[12]
            };
        }

        [Test]
        public void TwoBatches_Gap21Min_KeepsOnlyLater()
        {
            var t0 = new DateTime(2026, 8, 26, 9, 0, 0);
            var records = new List<ShapingRecord>();
            for (var i = 0; i < 10; i++)
            {
                records.Add(Rec("A", t0.AddSeconds(i), i + 1));
            }

            var t1 = t0.AddMinutes(21);
            for (var i = 0; i < 15; i++)
            {
                records.Add(Rec("A", t1.AddSeconds(i), 100 + i));
            }

            var kept = LatestBatchFilter.KeepLatestBatchPerSn(records);
            Assert.That(kept, Has.Count.EqualTo(15));
            Assert.That(kept.All(r => r.CollectTime >= t1), Is.True);
        }

        [Test]
        public void Gap19Min_DoesNotSplit()
        {
            var t0 = new DateTime(2026, 8, 26, 9, 0, 0);
            var records = new[]
            {
                Rec("A", t0, 1),
                Rec("A", t0.AddMinutes(19), 2)
            };
            var kept = LatestBatchFilter.KeepLatestBatchPerSn(records);
            Assert.That(kept, Has.Count.EqualTo(2));
        }

        [Test]
        public void FourBatches_KeepsOnlyLast()
        {
            var t0 = new DateTime(2026, 8, 26, 9, 0, 0);
            var records = new[]
            {
                Rec("A", t0, 1),
                Rec("A", t0.AddMinutes(30), 2),
                Rec("A", t0.AddMinutes(60), 3),
                Rec("A", t0.AddMinutes(90), 4),
                Rec("A", t0.AddMinutes(91), 5)
            };
            var kept = LatestBatchFilter.KeepLatestBatchPerSn(records);
            Assert.That(kept, Has.Count.EqualTo(2));
            Assert.That(kept[0].Id, Is.EqualTo(4));
            Assert.That(kept[1].Id, Is.EqualTo(5));
        }

        [Test]
        public void MultiSn_IndependentLatestBatch()
        {
            var t0 = new DateTime(2026, 8, 26, 9, 0, 0);
            var records = new[]
            {
                Rec("A", t0, 1),
                Rec("A", t0.AddMinutes(30), 2),
                Rec("B", t0, 3),
                Rec("B", t0.AddMinutes(5), 4),
                Rec("B", t0.AddMinutes(40), 5)
            };
            var kept = LatestBatchFilter.KeepLatestBatchPerSn(records);
            Assert.That(kept.Count(r => r.SN == "A"), Is.EqualTo(1));
            Assert.That(kept.Single(r => r.SN == "A").Id, Is.EqualTo(2));
            Assert.That(kept.Count(r => r.SN == "B"), Is.EqualTo(1));
            Assert.That(kept.Single(r => r.SN == "B").Id, Is.EqualTo(5));
        }

        [Test]
        public void Empty_ReturnsEmpty()
        {
            Assert.That(LatestBatchFilter.KeepLatestBatchPerSn(Array.Empty<ShapingRecord>()), Is.Empty);
            Assert.That(LatestBatchFilter.KeepLatestBatchPerSn(null), Is.Empty);
        }
    }

    [TestFixture]
    public class RadarStrokeSelectionHelperTests
    {
        [Test]
        public void DeselectAll_AllFalse()
        {
            var flags = new List<bool> { true, true, true };
            RadarStrokeSelectionHelper.DeselectAll(flags);
            Assert.That(flags, Is.All.False);
        }

        [Test]
        public void SelectFirstAndLast_FiveItems()
        {
            var flags = new List<bool> { true, true, true, true, true };
            RadarStrokeSelectionHelper.SelectFirstAndLast(flags);
            Assert.That(flags[0], Is.True);
            Assert.That(flags[1], Is.False);
            Assert.That(flags[2], Is.False);
            Assert.That(flags[3], Is.False);
            Assert.That(flags[4], Is.True);
        }

        [Test]
        public void SelectFirstAndLast_SingleItem()
        {
            var flags = new List<bool> { false };
            RadarStrokeSelectionHelper.SelectFirstAndLast(flags);
            Assert.That(flags[0], Is.True);
        }
    }
}
