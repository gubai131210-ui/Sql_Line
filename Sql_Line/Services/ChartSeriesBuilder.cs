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
    public sealed class ChartSeriesBuilder
    {
        public PlotModel BuildSingleSn(
            IReadOnlyList<ShapingRecord> records,
            ChartAxisField xField,
            ChartAxisField yField,
            string sn)
        {
            var model = CreateBaseModel("单SN折线图 · " + (sn ?? string.Empty));
            model.Axes.Add(CreateAxis(xField, AxisPosition.Bottom));
            model.Axes.Add(CreateAxis(yField, AxisPosition.Left));

            var series = CreateLineSeries(string.IsNullOrWhiteSpace(sn) ? "SN" : sn);
            series.ItemsSource = BuildItems(
                (records ?? Array.Empty<ShapingRecord>())
                    .OrderBy(r => r.CollectTime)
                    .ThenBy(r => r.Id),
                xField,
                yField);
            series.DataFieldX = nameof(ChartDataItem.X);
            series.DataFieldY = nameof(ChartDataItem.Y);
            model.Series.Add(series);
            AutoPadAxes(model);
            return model;
        }

        /// <summary>
        /// 历史图：按 SN 分组（组序=该 SN 最早采集时间），组内按时间排；
        /// X=全局序号；同属一条折线；每个 SN 段之后插入 1 个空白断点（Y=NaN），再接下一个 SN。
        /// 例：A 有 5 笔 → 序号 1..5；空白占 6；B 有 6 笔 → 从 7 起。
        /// </summary>
        public PlotModel BuildHistory(IReadOnlyList<ShapingRecord> records, ChartAxisField yField)
        {
            var yName = ChartAxisHelper.GetDisplayName(yField);
            var model = CreateBaseModel("历史折线图 · X=序号 · Y=" + yName + " · SN间断点");
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "序号",
                MajorGridlineStyle = LineStyle.Dot,
                MinorGridlineStyle = LineStyle.None,
                MinimumPadding = 0.08,
                MaximumPadding = 0.08,
                MinimumMajorStep = 1
            });
            model.Axes.Add(CreateAxis(yField, AxisPosition.Left));

            var groups = (records ?? Array.Empty<ShapingRecord>())
                .GroupBy(r => r.SN ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    SN = g.Key,
                    FirstTime = g.Min(r => r.CollectTime),
                    FirstId = g.Min(r => r.Id),
                    Items = g.OrderBy(r => r.CollectTime).ThenBy(r => r.Id).ToList()
                })
                .OrderBy(g => g.FirstTime)
                .ThenBy(g => g.FirstId)
                .ToList();

            var series = CreateLineSeries("全部SN");
            var items = new List<ChartDataItem>();
            var seq = 0;
            for (var g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                foreach (var record in group.Items)
                {
                    seq++;
                    items.Add(new ChartDataItem
                    {
                        X = seq,
                        Y = ChartAxisHelper.GetNumericValue(record, yField),
                        SN = record.SN,
                        CollectTime = record.CollectTime,
                        XLabel = "序号",
                        YLabel = yName,
                        XDisplay = seq.ToString(),
                        YDisplay = FormatAxisValue(record, yField),
                        IsGap = false
                    });
                }

                // 每个 SN 段之后插空白断点（最后一段后面不再插）
                if (g < groups.Count - 1)
                {
                    seq++;
                    items.Add(new ChartDataItem
                    {
                        X = seq,
                        Y = double.NaN,
                        SN = string.Empty,
                        CollectTime = default,
                        XLabel = "序号",
                        YLabel = yName,
                        XDisplay = seq.ToString(),
                        YDisplay = "（间断）",
                        IsGap = true
                    });
                }
            }

            series.ItemsSource = items;
            series.DataFieldX = nameof(ChartDataItem.X);
            series.DataFieldY = nameof(ChartDataItem.Y);
            series.BrokenLineStyle = LineStyle.None;
            series.TrackerFormatString =
                "序号: {XDisplay}\nSN: {SN}\n时间: {CollectTime:yyyy-MM-dd HH:mm:ss.fff}\n{YLabel}: {YDisplay}";
            model.Series.Add(series);
            AutoPadAxes(model);
            return model;
        }

        private static PlotModel CreateBaseModel(string title)
        {
            return new PlotModel
            {
                Title = title,
                TitleFontSize = 14,
                IsLegendVisible = true,
                PlotAreaBorderThickness = new OxyThickness(1)
            };
        }

        private static LineSeries CreateLineSeries(string title)
        {
            return new LineSeries
            {
                Title = title,
                MarkerType = MarkerType.Circle,
                MarkerSize = 4,
                MarkerStrokeThickness = 1,
                StrokeThickness = 2,
                CanTrackerInterpolatePoints = false,
                TrackerFormatString =
                    "SN: {SN}\n时间: {CollectTime:yyyy-MM-dd HH:mm:ss.fff}\n{XLabel}: {XDisplay}\n{YLabel}: {YDisplay}"
            };
        }

        private static List<ChartDataItem> BuildItems(
            IEnumerable<ShapingRecord> records,
            ChartAxisField xField,
            ChartAxisField yField)
        {
            var list = new List<ChartDataItem>();
            foreach (var record in records)
            {
                list.Add(new ChartDataItem
                {
                    X = ChartAxisHelper.GetNumericValue(record, xField),
                    Y = ChartAxisHelper.GetNumericValue(record, yField),
                    SN = record.SN,
                    CollectTime = record.CollectTime,
                    XLabel = ChartAxisHelper.GetDisplayName(xField),
                    YLabel = ChartAxisHelper.GetDisplayName(yField),
                    XDisplay = FormatAxisValue(record, xField),
                    YDisplay = FormatAxisValue(record, yField)
                });
            }

            return list;
        }

        private static string FormatAxisValue(ShapingRecord record, ChartAxisField field)
        {
            if (field == ChartAxisField.CollectTime)
            {
                return record.CollectTime.ToString("yyyy-MM-dd HH:mm:ss.fff");
            }

            return ChartAxisHelper.GetNumericValue(record, field).ToString("0.####");
        }

        private static Axis CreateAxis(ChartAxisField field, AxisPosition position)
        {
            if (field == ChartAxisField.CollectTime)
            {
                return new DateTimeAxis
                {
                    Position = position,
                    Title = ChartAxisHelper.GetDisplayName(field),
                    StringFormat = "MM-dd HH:mm:ss",
                    MajorGridlineStyle = LineStyle.Dot,
                    MinorGridlineStyle = LineStyle.None,
                    MinimumPadding = 0.08,
                    MaximumPadding = 0.08
                };
            }

            return new LinearAxis
            {
                Position = position,
                Title = ChartAxisHelper.GetDisplayName(field),
                MajorGridlineStyle = LineStyle.Dot,
                MinorGridlineStyle = LineStyle.None,
                MinimumPadding = 0.08,
                MaximumPadding = 0.08
            };
        }

        private static void AutoPadAxes(PlotModel model)
        {
            foreach (var axis in model.Axes)
            {
                axis.MinimumPadding = 0.08;
                axis.MaximumPadding = 0.08;
            }
        }
    }

    public sealed class ChartDataItem
    {
        public double X { get; set; }
        public double Y { get; set; }
        public string SN { get; set; }
        public DateTime CollectTime { get; set; }
        public string XLabel { get; set; }
        public string YLabel { get; set; }
        public string XDisplay { get; set; }
        public string YDisplay { get; set; }
        /// <summary>SN 段之间的空白断点（Y 为 NaN）。</summary>
        public bool IsGap { get; set; }
    }
}
