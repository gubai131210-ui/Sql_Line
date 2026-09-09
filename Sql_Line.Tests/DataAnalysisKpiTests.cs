using System.Collections.Generic;
using NUnit.Framework;
using OxyPlot;
using Sql_Line.Helpers;
using Sql_Line.Models;
using Sql_Line.Services;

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

        [Test]
        public void BarCharts_Update_DoesNotThrow_CategoryAxisOnLeft()
        {
            // OxyPlot 2.x：BarSeries 要求 CategoryAxis 在 Y(Left)；Update 会触发校验
            var charts = new DataAnalysisChartBuilder();
            Assert.DoesNotThrow(() => ((IPlotModel)charts.BuildPushCountHistogram(new int[8])).Update(true));
            Assert.DoesNotThrow(() => ((IPlotModel)charts.BuildPushPointCounts(new int[12])).Update(true));
            Assert.DoesNotThrow(() => ((IPlotModel)charts.BuildPointRates(new double[12], new double[12])).Update(true));
        }
    }
}
