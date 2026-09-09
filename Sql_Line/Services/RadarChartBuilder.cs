using System;
using System.Collections.Generic;
using System.Linq;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using Sql_Line.Helpers;

namespace Sql_Line.Services
{
    /// <summary>
    /// 12 点雷达（机台角序：12 正上、逆时针）与 6 点对径差雷达。
    /// </summary>
    public sealed class RadarChartBuilder
    {
        private static readonly OxyColor[] Palette =
        {
            OxyColor.FromRgb(1, 114, 218),
            OxyColor.FromRgb(220, 80, 60),
            OxyColor.FromRgb(40, 160, 90),
            OxyColor.FromRgb(180, 120, 20),
            OxyColor.FromRgb(120, 80, 180),
            OxyColor.FromRgb(0, 150, 160),
            OxyColor.FromRgb(200, 60, 140),
            OxyColor.FromRgb(90, 90, 90),
            OxyColor.FromRgb(70, 130, 180),
            OxyColor.FromRgb(160, 100, 60),
            OxyColor.FromRgb(50, 180, 50),
            OxyColor.FromRgb(180, 50, 50)
        };

        private static readonly string[] PairLabels =
        {
            "【1,7】", "【2,8】", "【3,9】", "【4,10】", "【5,11】", "【6,12】"
        };

        private readonly double _min12;
        private readonly double _max12;
        private readonly double _min6;
        private readonly double _max6;

        /// <param name="minValue">12 点径向最小值（圆度分母）。</param>
        /// <param name="maxValue">12 点径向最大值（圆度分母）。</param>
        /// <param name="min6">6 点径向最小值；省略则与 12 点相同。</param>
        /// <param name="max6">6 点径向最大值；省略则与 12 点相同。</param>
        public RadarChartBuilder(double minValue = 0, double maxValue = 1, double? min6 = null, double? max6 = null)
        {
            if (maxValue <= minValue)
            {
                throw new ArgumentException("十二点雷达最大值必须大于最小值。");
            }

            _min12 = minValue;
            _max12 = maxValue;
            _min6 = min6 ?? minValue;
            _max6 = max6 ?? maxValue;
            if (_max6 <= _min6)
            {
                throw new ArgumentException("六点雷达最大值必须大于最小值。");
            }
        }

        public PlotModel Build12(
            string sn,
            IReadOnlyList<RadarStrokeSeries> strokes,
            double? refMin,
            double? refMax)
        {
            var title = string.IsNullOrWhiteSpace(sn) ? "12点雷达" : sn.Trim() + " · 12点";
            var model = CreateBaseModel(title);
            AddGrid(model, 12);
            AddAxisLabels12(model);

            AddReferencePolygon(model, 12, refMin, OxyColors.DodgerBlue, "参考最小", _min12, _max12);
            AddReferencePolygon(model, 12, refMax, OxyColors.OrangeRed, "参考最大", _min12, _max12);

            if (strokes == null)
            {
                return model;
            }

            foreach (var stroke in strokes.Where(s => s != null && s.IsVisible))
            {
                var color = Palette[(Math.Max(1, stroke.StrokeIndex) - 1) % Palette.Length];
                var score = RoundnessCalculator.ComputeScore(stroke.Points, _min12, _max12);
                var series = CreateStrokeSeries(
                    stroke.StrokeIndex.ToString() + " (" + score.ToString("0.##") + ")",
                    color,
                    "SN: {SN}\n笔序: {StrokeIndex}\n圆度: {Roundness:0.####}\n时间: {CollectTime:yyyy-MM-dd HH:mm:ss.fff}\n测量点: {AxisLabel}\n量测值: {Value:0.####}");

                var points = stroke.Points ?? new decimal[12];
                var items = new List<RadarPointItem>(13);
                for (var i = 0; i < 12; i++)
                {
                    var pointNo = RoundnessCalculator.PointNumberFromAngularIndex(i);
                    var raw = (double)points[pointNo - 1];
                    var mag = NormalizeToUnitRadius(raw, _min12, _max12);
                    var xy = ToCartesianMachine(i, 12, mag);
                    items.Add(new RadarPointItem
                    {
                        X = xy.X,
                        Y = xy.Y,
                        PointIndex = pointNo,
                        AxisLabel = pointNo.ToString(),
                        Value = raw,
                        Roundness = score,
                        StrokeIndex = stroke.StrokeIndex,
                        CollectTime = stroke.CollectTime,
                        SN = sn ?? string.Empty
                    });
                }

                ClosePolygon(items);
                BindSeries(series, items);
                model.Series.Add(series);
            }

            return model;
        }

        /// <summary>
        /// 入料对比单图：valuesByPlcPoint 下标 0=点1；null 用 NaN 断点，禁止填 0。
        /// 悬浮同时带 PLC/MES 双侧值。
        /// </summary>
        public static PlotModel BuildIncoming12(
            string title,
            string sn,
            decimal?[] valuesByPlcPoint,
            double minValue,
            double maxValue,
            OxyColor color,
            string seriesTitle,
            decimal?[] plcHoverByPlcPoint,
            decimal?[] mesHoverByPlcPoint)
        {
            if (maxValue <= minValue)
            {
                throw new ArgumentException("雷达最大值必须大于最小值。");
            }

            var model = CreateBaseModel(title);
            AddGrid(model, 12);
            AddAxisLabels12(model);

            var series = CreateStrokeSeries(
                seriesTitle,
                color,
                "SN: {SN}\n测量点: {AxisLabel}\nPLC点{PointIndex}: {PlcValueText}\nMES {MesItemLabel}: {MesValueText}");

            var values = valuesByPlcPoint ?? new decimal?[12];
            var plcHover = plcHoverByPlcPoint ?? new decimal?[12];
            var mesHover = mesHoverByPlcPoint ?? new decimal?[12];
            var items = new List<RadarPointItem>(13);

            for (var i = 0; i < 12; i++)
            {
                var pointNo = RoundnessCalculator.PointNumberFromAngularIndex(i);
                var slot = pointNo - 1;
                var rawNullable = slot < values.Length ? values[slot] : null;
                var hasValue = rawNullable.HasValue;
                var raw = hasValue ? (double)rawNullable.Value : double.NaN;
                var mag = hasValue
                    ? NormalizeToUnitRadius(raw, minValue, maxValue)
                    : double.NaN;
                var xy = hasValue
                    ? ToCartesianMachine(i, 12, mag)
                    : (X: double.NaN, Y: double.NaN);

                var mesItem = MesPlcPointMapper.MesItemIndexForPlcPoint(pointNo);
                var plcH = slot < plcHover.Length ? plcHover[slot] : null;
                var mesH = slot < mesHover.Length ? mesHover[slot] : null;

                items.Add(new RadarPointItem
                {
                    X = xy.X,
                    Y = xy.Y,
                    PointIndex = pointNo,
                    AxisLabel = pointNo.ToString(),
                    Value = hasValue ? raw : 0,
                    PlcValueText = FormatOptional(plcH),
                    MesValueText = FormatOptional(mesH),
                    MesItemLabel = MesPlcPointMapper.MesItemDisplayName(mesItem),
                    SN = sn ?? string.Empty
                });
            }

            ClosePolygon(items);
            BindSeries(series, items);
            model.Series.Add(series);
            return model;
        }

        private static string FormatOptional(decimal? value)
        {
            return value.HasValue ? value.Value.ToString("0.####") : "(无)";
        }

        public PlotModel Build6(
            string sn,
            IReadOnlyList<RadarStrokeSeries> strokes,
            double? refMin,
            double? refMax)
        {
            var title = string.IsNullOrWhiteSpace(sn) ? "6点对径差" : sn.Trim() + " · 6点对径差";
            var model = CreateBaseModel(title);
            AddGrid(model, 6);
            AddAxisLabels6(model);

            AddReferencePolygon(model, 6, refMin, OxyColors.DodgerBlue, "参考最小", _min6, _max6);
            AddReferencePolygon(model, 6, refMax, OxyColors.OrangeRed, "参考最大", _min6, _max6);

            if (strokes == null)
            {
                return model;
            }

            foreach (var stroke in strokes.Where(s => s != null && s.IsVisible))
            {
                var color = Palette[(Math.Max(1, stroke.StrokeIndex) - 1) % Palette.Length];
                ResolveEccentricXy(stroke, out var ex, out var ey, out var ed);
                var legendTitle = stroke.StrokeIndex.ToString()
                    + " (X=" + EccentricityXyCalculator.FormatLegend(ex)
                    + ", Y=" + EccentricityXyCalculator.FormatLegend(ey)
                    + ", D=" + EccentricityXyCalculator.FormatLegend(ed) + ")";
                var series = CreateStrokeSeries(
                    legendTitle,
                    color,
                    "SN: {SN}\n笔序: {StrokeIndex}\n时间: {CollectTime:yyyy-MM-dd HH:mm:ss.fff}\n"
                    + "偏心X: {EccentricXText}\n偏心Y: {EccentricYText}\n偏心D: {EccentricDText}\n"
                    + "轴: {AxisLabel}\n点{PointAIndex}量测值: {PointAValue:0.####}\n点{PointBIndex}量测值: {PointBValue:0.####}\n差值: {Value:0.####}");

                var points = stroke.Points ?? new decimal[12];
                var diffs = ComputePairDiffs(points);
                var items = new List<RadarPointItem>(7);
                for (var i = 0; i < 6; i++)
                {
                    var raw = diffs[i];
                    var mag = NormalizeToUnitRadius(raw, _min6, _max6);
                    var xy = ToCartesianMachine(i, 6, mag);
                    var pointA = i + 1;
                    var pointB = i + 7;
                    items.Add(new RadarPointItem
                    {
                        X = xy.X,
                        Y = xy.Y,
                        PointIndex = i + 1,
                        AxisLabel = PairLabels[i],
                        Value = raw,
                        PointAIndex = pointA,
                        PointBIndex = pointB,
                        PointAValue = i < points.Length ? (double)points[i] : 0,
                        PointBValue = i + 6 < points.Length ? (double)points[i + 6] : 0,
                        StrokeIndex = stroke.StrokeIndex,
                        CollectTime = stroke.CollectTime,
                        SN = sn ?? string.Empty,
                        EccentricXText = EccentricityXyCalculator.FormatTooltip(ex),
                        EccentricYText = EccentricityXyCalculator.FormatTooltip(ey),
                        EccentricDText = EccentricityXyCalculator.FormatTooltip(ed)
                    });
                }

                ClosePolygon(items);
                BindSeries(series, items);
                model.Series.Add(series);
            }

            return model;
        }

        private static void ResolveEccentricXy(RadarStrokeSeries stroke, out double? x, out double? y, out double? d)
        {
            x = null;
            y = null;
            d = null;
            if (stroke == null)
            {
                return;
            }

            if (stroke.EccentricX.HasValue && stroke.EccentricY.HasValue)
            {
                x = (double)stroke.EccentricX.Value;
                y = (double)stroke.EccentricY.Value;
                d = stroke.EccentricD.HasValue
                    ? (double)stroke.EccentricD.Value
                    : (double?)EccentricityXyCalculator.ComputeOffsetDiameter(stroke.EccentricX, stroke.EccentricY);
                return;
            }

            if (EccentricityXyCalculator.TryCompute(stroke.Points, out var cx, out var cy))
            {
                x = cx;
                y = cy;
                d = (double?)EccentricityXyCalculator.ComputeOffsetDiameter(cx, cy);
            }
        }

        /// <summary>|P7-P1|…|P12-P6|。</summary>
        public static double[] ComputePairDiffs(decimal[] points)
        {
            var diffs = new double[6];
            if (points == null || points.Length < 12)
            {
                return diffs;
            }

            for (var i = 0; i < 6; i++)
            {
                diffs[i] = Math.Abs((double)(points[i + 6] - points[i]));
            }

            return diffs;
        }

        /// <summary>
        /// 机台角序：正上起、逆时针。angularIndex 0 在正上。
        /// </summary>
        public static (double X, double Y) ToCartesianMachine(int angularIndex, int axisCount, double magnitude)
        {
            var step = 360.0 / axisCount;
            var angleDeg = 90.0 + angularIndex * step;
            var rad = angleDeg * Math.PI / 180.0;
            return (magnitude * Math.Cos(rad), magnitude * Math.Sin(rad));
        }

        public static double NormalizeToUnitRadius(double value, double minValue, double maxValue)
        {
            if (maxValue <= minValue)
            {
                return 0;
            }

            var t = (value - minValue) / (maxValue - minValue);
            if (t < 0) return 0;
            if (t > 1) return 1;
            return t;
        }

        private static PlotModel CreateBaseModel(string title)
        {
            var model = new PlotModel
            {
                Title = title,
                TitleFontSize = 14,
                PlotType = PlotType.XY,
                PlotAreaBorderThickness = new OxyThickness(0)
            };
            model.Legends.Add(new OxyPlot.Legends.Legend
            {
                LegendPosition = OxyPlot.Legends.LegendPosition.RightTop,
                LegendPlacement = OxyPlot.Legends.LegendPlacement.Inside,
                FontSize = 11
            });
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Minimum = -1.35,
                Maximum = 1.35,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });
            model.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Left,
                Minimum = -1.35,
                Maximum = 1.35,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });
            return model;
        }

        private static LineSeries CreateStrokeSeries(string title, OxyColor color, string trackerFormat)
        {
            return new LineSeries
            {
                Title = title,
                Color = color,
                StrokeThickness = 2,
                MarkerType = MarkerType.Circle,
                MarkerSize = 5,
                MarkerFill = color,
                MarkerStroke = OxyColors.White,
                MarkerStrokeThickness = 1,
                CanTrackerInterpolatePoints = false,
                TrackerFormatString = trackerFormat
            };
        }

        private static void BindSeries(LineSeries series, List<RadarPointItem> items)
        {
            series.ItemsSource = items;
            series.DataFieldX = nameof(RadarPointItem.X);
            series.DataFieldY = nameof(RadarPointItem.Y);
        }

        private static void ClosePolygon(List<RadarPointItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            var first = items[0];
            items.Add(new RadarPointItem
            {
                X = first.X,
                Y = first.Y,
                PointIndex = first.PointIndex,
                AxisLabel = first.AxisLabel,
                Value = first.Value,
                PointAIndex = first.PointAIndex,
                PointBIndex = first.PointBIndex,
                PointAValue = first.PointAValue,
                PointBValue = first.PointBValue,
                Roundness = first.Roundness,
                StrokeIndex = first.StrokeIndex,
                CollectTime = first.CollectTime,
                SN = first.SN,
                PlcValueText = first.PlcValueText,
                MesValueText = first.MesValueText,
                MesItemLabel = first.MesItemLabel,
                EccentricXText = first.EccentricXText,
                EccentricYText = first.EccentricYText,
                EccentricDText = first.EccentricDText
            });
        }

        private static void AddReferencePolygon(
            PlotModel model,
            int axisCount,
            double? value,
            OxyColor color,
            string title,
            double minValue,
            double maxValue)
        {
            if (!value.HasValue)
            {
                return;
            }

            var mag = NormalizeToUnitRadius(value.Value, minValue, maxValue);
            var series = new LineSeries
            {
                Title = title,
                Color = color,
                StrokeThickness = 1.5,
                LineStyle = LineStyle.Dash,
                MarkerType = MarkerType.None,
                CanTrackerInterpolatePoints = false,
                TrackerFormatString = title + ": " + value.Value.ToString("0.####")
            };

            for (var i = 0; i <= axisCount; i++)
            {
                var idx = i % axisCount;
                var xy = ToCartesianMachine(idx, axisCount, mag);
                series.Points.Add(new DataPoint(xy.X, xy.Y));
            }

            model.Series.Add(series);
        }

        private static void AddGrid(PlotModel model, int axisCount)
        {
            var gridColor = OxyColor.FromRgb(210, 216, 220);
            double[] rings = { 0.25, 0.5, 0.75, 1.0 };
            foreach (var r in rings)
            {
                model.Annotations.Add(new EllipseAnnotation
                {
                    X = 0,
                    Y = 0,
                    Width = r * 2,
                    Height = r * 2,
                    Stroke = gridColor,
                    StrokeThickness = r >= 0.999 ? 1.4 : 1,
                    Fill = OxyColors.Transparent,
                    Layer = AnnotationLayer.BelowSeries
                });
            }

            for (var i = 0; i < axisCount; i++)
            {
                var tip = ToCartesianMachine(i, axisCount, 1.0);
                model.Annotations.Add(new PolylineAnnotation
                {
                    Color = gridColor,
                    StrokeThickness = 1,
                    Layer = AnnotationLayer.BelowSeries,
                    Points =
                    {
                        new DataPoint(0, 0),
                        new DataPoint(tip.X, tip.Y)
                    }
                });
            }
        }

        private static void AddAxisLabels12(PlotModel model)
        {
            for (var i = 0; i < 12; i++)
            {
                var tip = ToCartesianMachine(i, 12, 1.18);
                var label = RoundnessCalculator.PointNumberFromAngularIndex(i).ToString();
                model.Annotations.Add(new TextAnnotation
                {
                    Text = label,
                    TextPosition = new DataPoint(tip.X, tip.Y),
                    TextHorizontalAlignment = HorizontalAlignment.Center,
                    TextVerticalAlignment = VerticalAlignment.Middle,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    TextColor = OxyColor.FromRgb(60, 70, 80),
                    Layer = AnnotationLayer.AboveSeries
                });
            }
        }

        private static void AddAxisLabels6(PlotModel model)
        {
            for (var i = 0; i < 6; i++)
            {
                var tip = ToCartesianMachine(i, 6, 1.22);
                model.Annotations.Add(new TextAnnotation
                {
                    Text = PairLabels[i],
                    TextPosition = new DataPoint(tip.X, tip.Y),
                    TextHorizontalAlignment = HorizontalAlignment.Center,
                    TextVerticalAlignment = VerticalAlignment.Middle,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    TextColor = OxyColor.FromRgb(60, 70, 80),
                    Layer = AnnotationLayer.AboveSeries
                });
            }
        }
    }

    public sealed class RadarStrokeSeries
    {
        public int StrokeIndex { get; set; }
        public DateTime CollectTime { get; set; }
        public decimal[] Points { get; set; }
        public bool IsVisible { get; set; } = true;
        public decimal? EccentricX { get; set; }
        public decimal? EccentricY { get; set; }
        public decimal? EccentricD { get; set; }
    }

    public sealed class RadarPointItem
    {
        public double X { get; set; }
        public double Y { get; set; }
        public int PointIndex { get; set; }
        public string AxisLabel { get; set; }
        public double Value { get; set; }
        /// <summary>6 点对径：较小点号（1～6）。</summary>
        public int PointAIndex { get; set; }
        /// <summary>6 点对径：对径点号（7～12）。</summary>
        public int PointBIndex { get; set; }
        public double PointAValue { get; set; }
        public double PointBValue { get; set; }
        public double Roundness { get; set; }
        public int StrokeIndex { get; set; }
        public DateTime CollectTime { get; set; }
        public string SN { get; set; }
        /// <summary>入料对比悬浮：PLC 原始值文本。</summary>
        public string PlcValueText { get; set; }
        /// <summary>入料对比悬浮：MES 原始值文本。</summary>
        public string MesValueText { get; set; }
        /// <summary>入料对比悬浮：MES 项名。</summary>
        public string MesItemLabel { get; set; }
        /// <summary>6 点图例/悬浮：偏心 X 文本。</summary>
        public string EccentricXText { get; set; }
        /// <summary>6 点图例/悬浮：偏心 Y 文本。</summary>
        public string EccentricYText { get; set; }
        /// <summary>6 点图例/悬浮：偏移直径 D 文本。</summary>
        public string EccentricDText { get; set; }
    }
}
