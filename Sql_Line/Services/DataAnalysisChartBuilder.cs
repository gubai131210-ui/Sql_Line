using System;
using System.Collections.Generic;
using System.Linq;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Services
{
    public sealed class DataAnalysisChartBuilder
    {
        public PlotModel BuildEmpty(string title)
        {
            var model = new PlotModel { Title = title, TitleFontSize = 12 };
            model.Axes.Add(new LinearAxis { Position = AxisPosition.Bottom });
            model.Axes.Add(new LinearAxis { Position = AxisPosition.Left });
            return model;
        }

        public PlotModel BuildPushCountHistogram(int[] bucketCounts)
        {
            var model = new PlotModel
            {
                Title = "图1：产品最终推动次数分布",
                TitleFontSize = 12,
                Subtitle = "窗内出现过的SN；次数=全历史MAX(修正次数)；含0次",
                SubtitleFontSize = 9
            };

            // OxyPlot 2.x：BarSeries 要求 CategoryAxis 在 Y（Left），数值轴在 Bottom（横条）
            var cat = new CategoryAxis { Position = AxisPosition.Left };
            foreach (var label in DataAnalysisAggregator.PushCountBucketLabels)
            {
                cat.Labels.Add(label);
            }

            model.Axes.Add(cat);
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "SN数",
                MinimumPadding = 0.05,
                AbsoluteMinimum = 0
            });

            var series = new BarSeries { Title = "SN数", FillColor = OxyColor.FromRgb(61, 156, 245) };
            var counts = bucketCounts ?? new int[8];
            for (var i = 0; i < DataAnalysisAggregator.PushCountBucketLabels.Length; i++)
            {
                var v = i < counts.Length ? counts[i] : 0;
                series.Items.Add(new BarItem(v));
            }

            model.Series.Add(series);
            return model;
        }

        public PlotModel BuildPushPointCounts(int[] pointCounts)
        {
            var model = new PlotModel
            {
                Title = "图2：P1～P12 实际推动点位次数",
                TitleFontSize = 12
            };
            var cat = new CategoryAxis { Position = AxisPosition.Left };
            for (var i = 1; i <= 12; i++)
            {
                cat.Labels.Add("P" + i);
            }

            model.Axes.Add(cat);
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "次数",
                AbsoluteMinimum = 0
            });

            var series = new BarSeries { Title = "次数", FillColor = OxyColor.FromRgb(61, 156, 245) };
            var counts = pointCounts ?? new int[12];
            for (var i = 0; i < 12; i++)
            {
                series.Items.Add(new BarItem(i < counts.Length ? counts[i] : 0));
            }

            model.Series.Add(series);
            return model;
        }

        public PlotModel BuildPointRates(double[] lowRates, double[] overRates)
        {
            var model = new PlotModel
            {
                Title = "图3：各点位推不动率 / 推过头率",
                TitleFontSize = 12
            };
            model.Legends.Add(new OxyPlot.Legends.Legend
            {
                LegendPosition = OxyPlot.Legends.LegendPosition.RightTop,
                LegendPlacement = OxyPlot.Legends.LegendPlacement.Inside
            });
            var cat = new CategoryAxis { Position = AxisPosition.Left };
            for (var i = 1; i <= 12; i++)
            {
                cat.Labels.Add("P" + i);
            }

            model.Axes.Add(cat);
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "%",
                AbsoluteMinimum = 0
            });

            var low = new BarSeries { Title = "推不动率", FillColor = OxyColor.FromRgb(61, 156, 245) };
            var over = new BarSeries { Title = "推过头率", FillColor = OxyColor.FromRgb(52, 211, 153) };
            for (var i = 0; i < 12; i++)
            {
                low.Items.Add(new BarItem(lowRates != null && i < lowRates.Length ? lowRates[i] : 0));
                over.Items.Add(new BarItem(overRates != null && i < overRates.Length ? overRates[i] : 0));
            }

            model.Series.Add(low);
            model.Series.Add(over);
            return model;
        }

        public PlotModel BuildDfVsRateScatter(
            IEnumerable<PushEventAnalysisRow> events,
            int? filterPushPoint)
        {
            var model = new PlotModel
            {
                Title = "图4：DFBefore 与实际推动率",
                TitleFontSize = 12
            };
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "DFBefore",
                AbsoluteMinimum = 0
            });
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Left,
                Title = "PushRatePct %",
                AbsoluteMinimum = 0
            });

            var series = new ScatterSeries
            {
                Title = "事件",
                MarkerType = MarkerType.Circle,
                MarkerSize = 3,
                MarkerFill = OxyColor.FromRgb(61, 156, 245)
            };

            if (events != null)
            {
                foreach (var e in events)
                {
                    if (!e.PushRatePct.HasValue) continue;
                    if (filterPushPoint.HasValue && e.PushPoint != filterPushPoint.Value) continue;
                    series.Points.Add(new ScatterPoint((double)e.DfBefore, (double)e.PushRatePct.Value));
                }
            }

            model.Series.Add(series);
            return model;
        }

        public PlotModel BuildSpc(IReadOnlyList<SpcBucket> buckets, int intervalMinutes)
        {
            var model = new PlotModel
            {
                Title = "图5：平均推动次数 SPC（间隔 " + intervalMinutes + " 分钟）",
                TitleFontSize = 12,
                Subtitle = "含0次SN；纵轴=窗内件全历史MAX(CC)均值",
                SubtitleFontSize = 9
            };
            model.Legends.Add(new OxyPlot.Legends.Legend
            {
                LegendPosition = OxyPlot.Legends.LegendPosition.RightTop,
                LegendPlacement = OxyPlot.Legends.LegendPlacement.Inside
            });
            model.Axes.Add(new DateTimeAxis
            {
                Position = AxisPosition.Bottom,
                Title = "时间",
                StringFormat = "MM-dd HH:mm"
            });
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Left,
                Title = "AvgPushCount",
                AbsoluteMinimum = 0
            });

            var line = new LineSeries
            {
                Title = "Avg",
                Color = OxyColor.FromRgb(61, 156, 245),
                MarkerType = MarkerType.Circle,
                MarkerSize = 3
            };

            if (buckets != null && buckets.Count > 0)
            {
                foreach (var b in buckets)
                {
                    line.Points.Add(new DataPoint(DateTimeAxis.ToDouble(b.BucketStart), b.AvgPushCount));
                }

                var cl = buckets[0].Cl;
                var ucl = buckets[0].Ucl;
                var lcl = buckets[0].Lcl;
                var x0 = DateTimeAxis.ToDouble(buckets[0].BucketStart);
                var x1 = DateTimeAxis.ToDouble(buckets[buckets.Count - 1].BucketStart);
                model.Series.Add(new LineSeries
                {
                    Title = "CL",
                    Color = OxyColors.Gray,
                    StrokeThickness = 1,
                    Points = { new DataPoint(x0, cl), new DataPoint(x1, cl) }
                });
                model.Series.Add(new LineSeries
                {
                    Title = "UCL",
                    Color = OxyColors.OrangeRed,
                    StrokeThickness = 1,
                    LineStyle = LineStyle.Dash,
                    Points = { new DataPoint(x0, ucl), new DataPoint(x1, ucl) }
                });
                model.Series.Add(new LineSeries
                {
                    Title = "LCL",
                    Color = OxyColors.OrangeRed,
                    StrokeThickness = 1,
                    LineStyle = LineStyle.Dash,
                    Points = { new DataPoint(x0, lcl), new DataPoint(x1, lcl) }
                });
            }

            model.Series.Add(line);
            return model;
        }

        public PlotModel BuildPushRateBoxPlot(IReadOnlyList<double>[] seriesByPoint)
        {
            var model = new PlotModel
            {
                Title = "图6：各 PushPoint 的 PushRatePct 箱线",
                TitleFontSize = 12
            };
            var cat = new CategoryAxis { Position = AxisPosition.Bottom };
            for (var i = 1; i <= 12; i++)
            {
                cat.Labels.Add("P" + i);
            }

            model.Axes.Add(cat);
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Left,
                Title = "PushRatePct %"
            });

            var box = new BoxPlotSeries
            {
                Title = "PushRatePct",
                Fill = OxyColor.FromRgb(61, 156, 245),
                Stroke = OxyColors.DimGray,
                StrokeThickness = 1,
                OutlierSize = 2
            };

            for (var i = 0; i < 12; i++)
            {
                var values = seriesByPoint != null && i < seriesByPoint.Length
                    ? seriesByPoint[i]
                    : null;
                if (values == null || values.Count == 0)
                {
                    continue;
                }

                var sorted = values.OrderBy(v => v).ToList();
                var q1 = Percentile(sorted, 0.25);
                var q2 = Percentile(sorted, 0.50);
                var q3 = Percentile(sorted, 0.75);
                var iqr = q3 - q1;
                var lowerFence = q1 - 1.5 * iqr;
                var upperFence = q3 + 1.5 * iqr;
                var whiskerLow = sorted.Where(v => v >= lowerFence).DefaultIfEmpty(sorted[0]).First();
                var whiskerHigh = sorted.Where(v => v <= upperFence).DefaultIfEmpty(sorted[sorted.Count - 1]).Last();
                var outliers = sorted.Where(v => v < lowerFence || v > upperFence).ToList();
                box.Items.Add(new BoxPlotItem(i, whiskerLow, q1, q2, q3, whiskerHigh)
                {
                    Outliers = outliers
                });
            }

            model.Series.Add(box);
            return model;
        }

        private static double Percentile(IReadOnlyList<double> sorted, double p)
        {
            if (sorted == null || sorted.Count == 0) return 0;
            if (sorted.Count == 1) return sorted[0];
            var idx = (sorted.Count - 1) * p;
            var lo = (int)Math.Floor(idx);
            var hi = (int)Math.Ceiling(idx);
            if (lo == hi) return sorted[lo];
            var w = idx - lo;
            return sorted[lo] * (1 - w) + sorted[hi] * w;
        }
    }
}
