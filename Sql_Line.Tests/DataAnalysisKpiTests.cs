using System.Collections.Generic;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public sealed class DataAnalysisKpiTests
    {
        [Test]
        public void ComputeFinalPushSharePercents_UsesFullHistoryMax_AndStrictGreaterThan()
        {
            var sns = new List<SnFinalSummary>
            {
                new SnFinalSummary { SN = "A", TotalPushCount = 0 },
                new SnFinalSummary { SN = "B", TotalPushCount = 0 },
                new SnFinalSummary { SN = "C", TotalPushCount = 4 }, // =N 不算高次
                new SnFinalSummary { SN = "D", TotalPushCount = 5 },
                new SnFinalSummary { SN = "E", TotalPushCount = 10 }
            };

            DataAnalysisAggregator.ComputeFinalPushSharePercents(
                sns, highCorrectionThreshold: 4, out var zeroPct, out var highPct);

            Assert.That(zeroPct, Is.EqualTo(40.0).Within(1e-9)); // 2/5
            Assert.That(highPct, Is.EqualTo(40.0).Within(1e-9));  // 2/5 (5 and 10)
        }

        [Test]
        public void ComputeFinalPushSharePercents_Empty_ReturnsNull()
        {
            DataAnalysisAggregator.ComputeFinalPushSharePercents(
                new List<SnFinalSummary>(), 4, out var zeroPct, out var highPct);

            Assert.That(zeroPct, Is.Null);
            Assert.That(highPct, Is.Null);
        }
    }
}
