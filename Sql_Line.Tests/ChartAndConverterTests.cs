using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class ModbusDataConverterTests
    {
        [Test]
        public void ToInt32LittleWordFirst_CombinesLowThenHigh()
        {
            var value = ModbusDataConverter.ToInt32LittleWordFirst(0x0001, 0x0002);
            Assert.That(value, Is.EqualTo(0x00020001));
        }

        [Test]
        public void ToUtf8String_TrimsNulls()
        {
            var registers = new ushort[] { (ushort)('A' | ('B' << 8)), 0 };
            var text = ModbusDataConverter.ToUtf8String(registers);
            Assert.That(text, Is.EqualTo("AB"));
        }
    }

    [TestFixture]
    public class ChartAxisHelperTests
    {
        [Test]
        public void GetNumericValue_ReadsEachField()
        {
            var record = Sample("SN-1", 3);
            Assert.That(ChartAxisHelper.GetNumericValue(record, ChartAxisField.CorrectionCount), Is.EqualTo(3));
            Assert.That(ChartAxisHelper.GetNumericValue(record, ChartAxisField.MeasureIndex), Is.EqualTo(4));
            Assert.That(ChartAxisHelper.GetNumericValue(record, ChartAxisField.MaxEccentricPos), Is.EqualTo(9));
            Assert.That(ChartAxisHelper.GetDisplayName(ChartAxisField.Torque), Is.EqualTo("扭矩"));
        }

        [Test]
        public void GetNumericValue_ReadsTwelvePointFields()
        {
            var record = Sample("SN-1", 1);
            record.Points = Enumerable.Range(1, 12).Select(i => (decimal)(i * 0.01)).ToArray();

            for (var i = 0; i < 12; i++)
            {
                var field = ChartAxisField.Point1 + i;
                Assert.That(ChartAxisHelper.GetDisplayName(field), Is.EqualTo("第" + (i + 1) + "个点量测值"));
                Assert.That(ChartAxisHelper.GetNumericValue(record, field), Is.EqualTo((double)record.Points[i]).Within(1e-9));
            }

            Assert.That(ChartAxisHelper.YAxisFields, Does.Contain(ChartAxisField.Point12));
            Assert.That(ChartAxisHelper.XAxisFields, Does.Not.Contain(ChartAxisField.Point1));
        }

        internal static ShapingRecord Sample(string sn, int correctionCount)
        {
            return new ShapingRecord
            {
                Id = correctionCount,
                SN = sn,
                MeasureIndex = correctionCount + 1,
                CorrectionCount = correctionCount,
                CorrectionValue = 10,
                CorrectionRatio = 0.25m,
                Torque = 77,
                MaxEccentricPos = 9,
                MaxEccentricVal = 0.12m,
                CollectTime = new DateTime(2026, 8, 24, 10, 0, 0).AddMinutes(correctionCount),
                Points = Enumerable.Repeat(0.01m, 12).ToArray()
            };
        }
    }

    [TestFixture]
    public class ChartSeriesBuilderTests
    {
        [Test]
        public void BuildSingleSn_TrackerLabelsFollowSelectedAxes()
        {
            var builder = new ChartSeriesBuilder();
            var records = new List<ShapingRecord>
            {
                ChartAxisHelperTests.Sample("A", 1),
                ChartAxisHelperTests.Sample("A", 2)
            };

            var model = builder.BuildSingleSn(records, ChartAxisField.Torque, ChartAxisField.MaxEccentricVal, "A");
            var series = (OxyPlot.Series.LineSeries)model.Series[0];
            var items = ((List<ChartDataItem>)series.ItemsSource);
            Assert.That(items, Has.Count.EqualTo(2));
            Assert.That(items[0].XLabel, Is.EqualTo("扭矩"));
            Assert.That(items[0].YLabel, Is.EqualTo("最大偏心值"));
            Assert.That(series.CanTrackerInterpolatePoints, Is.False);
            Assert.That(series.MarkerType, Is.EqualTo(OxyPlot.MarkerType.Circle));
        }

        [Test]
        public void BuildHistory_OneLineSequentialIndex_YFieldSelectable()
        {
            var builder = new ChartSeriesBuilder();
            // A 两点更早成组，B 一点 → A(1,2) + 空白(3) + B(4)
            var records = new List<ShapingRecord>
            {
                ChartAxisHelperTests.Sample("A", 1),
                ChartAxisHelperTests.Sample("B", 5),
                ChartAxisHelperTests.Sample("A", 2)
            };

            var model = builder.BuildHistory(records, ChartAxisField.MaxEccentricPos);
            Assert.That(model.Series, Has.Count.EqualTo(1));
            Assert.That(model.Axes[0].Title, Is.EqualTo("序号"));
            Assert.That(model.Axes[1].Title, Is.EqualTo("最大偏心位置"));

            var series = (OxyPlot.Series.LineSeries)model.Series[0];
            var items = (List<ChartDataItem>)series.ItemsSource;
            Assert.That(items, Has.Count.EqualTo(4));
            Assert.That(items.Select(i => i.X).ToArray(), Is.EqualTo(new double[] { 1, 2, 3, 4 }));
            Assert.That(items[0].SN, Is.EqualTo("A"));
            Assert.That(items[1].SN, Is.EqualTo("A"));
            Assert.That(items[2].IsGap, Is.True);
            Assert.That(double.IsNaN(items[2].Y), Is.True);
            Assert.That(items[3].SN, Is.EqualTo("B"));
            Assert.That(items[0].YLabel, Is.EqualTo("最大偏心位置"));
        }

        [Test]
        public void BuildHistory_InsertsGapBetweenSnGroups()
        {
            var builder = new ChartSeriesBuilder();
            // A 5 笔 → 1..5；空白 6；B 6 笔 → 7..12
            var records = new List<ShapingRecord>();
            for (var i = 1; i <= 5; i++)
            {
                records.Add(ChartAxisHelperTests.Sample("A", i));
            }

            for (var i = 1; i <= 6; i++)
            {
                var r = ChartAxisHelperTests.Sample("B", i);
                r.CollectTime = new DateTime(2026, 8, 24, 12, 0, 0).AddMinutes(i);
                records.Add(r);
            }

            var model = builder.BuildHistory(records, ChartAxisField.CorrectionCount);
            var items = (List<ChartDataItem>)((OxyPlot.Series.LineSeries)model.Series[0]).ItemsSource;
            Assert.That(items, Has.Count.EqualTo(12));
            Assert.That(items[5].IsGap, Is.True);
            Assert.That(items[5].X, Is.EqualTo(6));
            Assert.That(items[6].SN, Is.EqualTo("B"));
            Assert.That(items[6].X, Is.EqualTo(7));
            Assert.That(items[11].X, Is.EqualTo(12));
        }

        [Test]
        public void BuildHistory_ChangingYField_UpdatesAxisTitleAndLabels()
        {
            var builder = new ChartSeriesBuilder();
            var records = new List<ShapingRecord> { ChartAxisHelperTests.Sample("A", 1) };
            var model = builder.BuildHistory(records, ChartAxisField.Torque);
            Assert.That(model.Axes[1].Title, Is.EqualTo("扭矩"));
            var items = (List<ChartDataItem>)((OxyPlot.Series.LineSeries)model.Series[0]).ItemsSource;
            Assert.That(items[0].YLabel, Is.EqualTo("扭矩"));
            Assert.That(items[0].Y, Is.EqualTo(77));
        }

        [Test]
        public void BuildHistory_YAxisCanUsePointField()
        {
            var builder = new ChartSeriesBuilder();
            var record = ChartAxisHelperTests.Sample("A", 1);
            record.Points[2] = 0.33m;
            var model = builder.BuildHistory(new List<ShapingRecord> { record }, ChartAxisField.Point3);
            Assert.That(model.Axes[1].Title, Is.EqualTo("第3个点量测值"));
            var items = (List<ChartDataItem>)((OxyPlot.Series.LineSeries)model.Series[0]).ItemsSource;
            Assert.That(items[0].Y, Is.EqualTo(0.33).Within(1e-9));
            Assert.That(items[0].YLabel, Is.EqualTo("第3个点量测值"));
        }

        [Test]
        public void BuildSingleSn_EmptyRecords_DoesNotThrow()
        {
            var builder = new ChartSeriesBuilder();
            var model = builder.BuildSingleSn(Array.Empty<ShapingRecord>(), ChartAxisField.CorrectionCount, ChartAxisField.MaxEccentricPos, "");
            Assert.That(model.Series, Has.Count.EqualTo(1));
        }
    }

    [TestFixture]
    public class KpiCalculatorTests
    {
        [Test]
        public void AverageMaxCorrectionCount_GroupsBySnThenAverages()
        {
            // SN-A max=5, SN-B max=3 → (5+3)/2 = 4
            var records = new List<ShapingRecord>
            {
                ChartAxisHelperTests.Sample("A", 2),
                ChartAxisHelperTests.Sample("A", 5),
                ChartAxisHelperTests.Sample("B", 3),
                ChartAxisHelperTests.Sample("B", 1)
            };
            Assert.That(KpiCalculator.AverageMaxCorrectionCount(records), Is.EqualTo(4).Within(1e-9));
        }

        [Test]
        public void AverageMaxCorrectionCount_Empty_ReturnsZero()
        {
            Assert.That(KpiCalculator.AverageMaxCorrectionCount(Array.Empty<ShapingRecord>()), Is.EqualTo(0));
        }
    }

    [TestFixture]
    public class RadarChartBuilderTests
    {
        [Test]
        public void ToCartesianMachine_Angular0_IsStraightUp()
        {
            var p = RadarChartBuilder.ToCartesianMachine(0, 12, 1.0);
            Assert.That(p.X, Is.EqualTo(0).Within(1e-9));
            Assert.That(p.Y, Is.EqualTo(1).Within(1e-9));
            Assert.That(RoundnessCalculator.PointNumberFromAngularIndex(0), Is.EqualTo(12));
        }

        [Test]
        public void ToCartesianMachine_Angular3_IsStraightLeft()
        {
            // 正上起逆时针 3 步 = 90° → 正左
            var p = RadarChartBuilder.ToCartesianMachine(3, 12, 1.0);
            Assert.That(p.X, Is.EqualTo(-1).Within(1e-9));
            Assert.That(p.Y, Is.EqualTo(0).Within(1e-9));
            Assert.That(RoundnessCalculator.PointNumberFromAngularIndex(3), Is.EqualTo(3));
        }

        [Test]
        public void Build12_CreatesOneSeriesPerVisibleStroke_NoTruncate()
        {
            var builder = new RadarChartBuilder();
            var strokes = Enumerable.Range(1, 12).Select(i => new RadarStrokeSeries
            {
                StrokeIndex = i,
                CollectTime = DateTime.Now.AddMinutes(i),
                IsVisible = true,
                Points = Enumerable.Repeat(0.2m, 12).ToArray()
            }).ToList();
            strokes[2].IsVisible = false;

            var model = builder.Build12("SN-X", strokes, null, null);
            Assert.That(model.Title, Does.Contain("SN-X"));
            Assert.That(model.Series.Count, Is.EqualTo(11));
        }

        [Test]
        public void Build12_TrackerItems_UseMachinePointOrder()
        {
            var builder = new RadarChartBuilder(0, 1);
            var pts = Enumerable.Range(1, 12).Select(i => (decimal)(i * 0.01)).ToArray();
            var stroke = new RadarStrokeSeries
            {
                StrokeIndex = 2,
                CollectTime = new DateTime(2026, 8, 25, 12, 0, 0),
                IsVisible = true,
                Points = pts
            };
            var model = builder.Build12("SN-99", new[] { stroke }, null, null);
            var series = (OxyPlot.Series.LineSeries)model.Series[0];
            var items = ((System.Collections.IEnumerable)series.ItemsSource).Cast<RadarPointItem>().ToList();
            Assert.That(items, Has.Count.EqualTo(13));
            // 角序0 = 测量点12
            Assert.That(items[0].PointIndex, Is.EqualTo(12));
            Assert.That(items[0].Value, Is.EqualTo(0.12).Within(1e-9));
            Assert.That(items[1].PointIndex, Is.EqualTo(1));
            Assert.That(series.Title, Does.Contain("("));
            Assert.That(series.CanTrackerInterpolatePoints, Is.False);
        }

        [Test]
        public void ComputePairDiffs_MatchesOppositePoints()
        {
            var pts = new decimal[12];
            for (var i = 0; i < 12; i++)
            {
                pts[i] = i + 1; // 1..12
            }

            var diffs = RadarChartBuilder.ComputePairDiffs(pts);
            Assert.That(diffs[0], Is.EqualTo(6).Within(1e-9)); // |7-1|
            Assert.That(diffs[5], Is.EqualTo(6).Within(1e-9)); // |12-6|
        }

        [Test]
        public void Build6_HasSixAxesAndHoverLabels()
        {
            var builder = new RadarChartBuilder(0, 1);
            var stroke = new RadarStrokeSeries
            {
                StrokeIndex = 1,
                CollectTime = DateTime.Now,
                IsVisible = true,
                Points = Enumerable.Range(1, 12).Select(i => (decimal)i).ToArray()
            };
            var model = builder.Build6("SN-A", new[] { stroke }, null, null);
            var series = (OxyPlot.Series.LineSeries)model.Series[0];
            var items = ((System.Collections.IEnumerable)series.ItemsSource).Cast<RadarPointItem>().ToList();
            Assert.That(items, Has.Count.EqualTo(7));
            Assert.That(items[0].AxisLabel, Is.EqualTo("【1,7】"));
            Assert.That(items[0].Value, Is.EqualTo(6).Within(1e-9));
            Assert.That(items[0].PointAIndex, Is.EqualTo(1));
            Assert.That(items[0].PointBIndex, Is.EqualTo(7));
            Assert.That(items[0].PointAValue, Is.EqualTo(1).Within(1e-9));
            Assert.That(items[0].PointBValue, Is.EqualTo(7).Within(1e-9));
            Assert.That(items[5].PointAIndex, Is.EqualTo(6));
            Assert.That(items[5].PointBIndex, Is.EqualTo(12));
            Assert.That(items[5].PointAValue, Is.EqualTo(6).Within(1e-9));
            Assert.That(items[5].PointBValue, Is.EqualTo(12).Within(1e-9));
            Assert.That(series.TrackerFormatString, Does.Contain("差值"));
            Assert.That(series.TrackerFormatString, Does.Contain("PointAValue"));
            Assert.That(series.TrackerFormatString, Does.Contain("PointBValue"));
        }

        [Test]
        public void Build6_UsesIndependentRadialScale_NotSharedWith12()
        {
            // 差值=6；若用 0~1 会夹到外圈，用 0~10 应为 0.6
            var builder = new RadarChartBuilder(0, 1, min6: 0, max6: 10);
            var pts = new decimal[12];
            for (var i = 0; i < 12; i++)
            {
                pts[i] = i + 1;
            }

            var stroke = new RadarStrokeSeries
            {
                StrokeIndex = 1,
                CollectTime = DateTime.Now,
                IsVisible = true,
                Points = pts
            };
            var model = builder.Build6("SN", new[] { stroke }, null, null);
            var items = ((System.Collections.IEnumerable)((OxyPlot.Series.LineSeries)model.Series[0]).ItemsSource)
                .Cast<RadarPointItem>().ToList();
            Assert.That(items[0].Value, Is.EqualTo(6).Within(1e-9));
            Assert.That(Math.Sqrt(items[0].X * items[0].X + items[0].Y * items[0].Y), Is.EqualTo(0.6).Within(1e-9));
        }

        [Test]
        public void Build6_WithRef_MapsAgainstSixPointScale()
        {
            var builder = new RadarChartBuilder(0, 1, min6: 0, max6: 10);
            var model = builder.Build6("S", Array.Empty<RadarStrokeSeries>(), 5, null);
            Assert.That(model.Series.Count, Is.EqualTo(1));
            var refSeries = (OxyPlot.Series.LineSeries)model.Series[0];
            var p0 = refSeries.Points[0];
            Assert.That(Math.Sqrt(p0.X * p0.X + p0.Y * p0.Y), Is.EqualTo(0.5).Within(1e-9));
        }

        [Test]
        public void Build12_EmptyRef_DoesNotAddReferenceSeries()
        {
            var builder = new RadarChartBuilder();
            var model = builder.Build12("S", Array.Empty<RadarStrokeSeries>(), null, null);
            Assert.That(model.Series, Is.Empty);
        }

        [Test]
        public void Build12_WithRef_AddsDashedReferenceSeries()
        {
            var builder = new RadarChartBuilder(0, 1);
            var model = builder.Build12("S", Array.Empty<RadarStrokeSeries>(), 0.2, 0.8);
            Assert.That(model.Series.Count, Is.EqualTo(2));
            var minRef = (OxyPlot.Series.LineSeries)model.Series[0];
            var maxRef = (OxyPlot.Series.LineSeries)model.Series[1];
            Assert.That(minRef.LineStyle, Is.EqualTo(OxyPlot.LineStyle.Dash));
            Assert.That(maxRef.LineStyle, Is.EqualTo(OxyPlot.LineStyle.Dash));
        }

        [Test]
        public void NormalizeToUnitRadius_ClampsOutOfRange()
        {
            Assert.That(RadarChartBuilder.NormalizeToUnitRadius(-0.2, 0, 1), Is.EqualTo(0));
            Assert.That(RadarChartBuilder.NormalizeToUnitRadius(1.5, 0, 1), Is.EqualTo(1));
            Assert.That(RadarChartBuilder.NormalizeToUnitRadius(0.4, 0, 1), Is.EqualTo(0.4));
            Assert.That(RadarChartBuilder.NormalizeToUnitRadius(0, -1, 1), Is.EqualTo(0.5).Within(1e-9));
        }
    }

    [TestFixture]
    public class RoundnessCalculatorTests
    {
        [Test]
        public void ComputeScore_PerfectCircle_NearOne()
        {
            var pts = Enumerable.Repeat(0.5m, 12).ToArray();
            var score = RoundnessCalculator.ComputeScore(pts, 0, 1);
            Assert.That(score, Is.GreaterThan(0.99));
        }

        [Test]
        public void ComputeScore_LargerVariation_LowerScore()
        {
            var flat = Enumerable.Repeat(0.5m, 12).ToArray();
            var wavy = new decimal[12];
            for (var i = 0; i < 12; i++)
            {
                wavy[i] = i % 2 == 0 ? 0.2m : 0.8m;
            }

            var s1 = RoundnessCalculator.ComputeScore(flat, 0, 1);
            var s2 = RoundnessCalculator.ComputeScore(wavy, 0, 1);
            Assert.That(s1, Is.GreaterThan(s2));
        }
    }

    [TestFixture]
    public class PlcMeasurePointCodecTests
    {
        [Test]
        public void FromRawDint_UsesAbsAfterScale()
        {
            Assert.That(PlcMeasurePointCodec.FromRawDint(-1234), Is.EqualTo(12.34m));
            Assert.That(PlcMeasurePointCodec.FromRawDint(50), Is.EqualTo(0.50m));
        }
    }
}
