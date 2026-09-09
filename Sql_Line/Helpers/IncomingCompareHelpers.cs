using System;
using System.Collections.Generic;
using System.Linq;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.Helpers
{
    /// <summary>入料对比：取同 SN 下 CollectTime 最早的一笔。</summary>
    public static class EarliestShapingRecordSelector
    {
        public static ShapingRecord SelectEarliest(IEnumerable<ShapingRecord> records)
        {
            if (records == null)
            {
                return null;
            }

            return records
                .Where(r => r != null)
                .OrderBy(r => r.CollectTime)
                .ThenBy(r => r.Id)
                .FirstOrDefault();
        }
    }

    public sealed class RadarBiasSummary
    {
        public int? PlcMaxPoint { get; set; }
        public int? MesMaxPoint { get; set; }
        public bool? SameDirection { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>用各自量程归一化后找最大偏点，判断同向/异向。</summary>
    public static class RadarBiasAnalyzer
    {
        public static RadarBiasSummary Analyze(
            decimal?[] plcSlots,
            decimal?[] mesSlots,
            double plcMin,
            double plcMax,
            double mesMin,
            double mesMax)
        {
            var plcPoint = FindMaxNormalizedPoint(plcSlots, plcMin, plcMax);
            var mesPoint = FindMaxNormalizedPoint(mesSlots, mesMin, mesMax);

            var summary = new RadarBiasSummary
            {
                PlcMaxPoint = plcPoint,
                MesMaxPoint = mesPoint
            };

            if (!plcPoint.HasValue && !mesPoint.HasValue)
            {
                summary.Text = "偏心摘要：暂无足够数据。";
                return summary;
            }

            if (plcPoint.HasValue && mesPoint.HasValue)
            {
                summary.SameDirection = plcPoint.Value == mesPoint.Value;
                summary.Text = "偏心摘要：PLC 最大偏点=#" + plcPoint.Value
                    + "；MES 最大偏点=#" + mesPoint.Value
                    + "；" + (summary.SameDirection.Value ? "同向" : "异向");
                return summary;
            }

            if (plcPoint.HasValue)
            {
                summary.Text = "偏心摘要：PLC 最大偏点=#" + plcPoint.Value + "；MES 无有效点。";
            }
            else
            {
                summary.Text = "偏心摘要：MES 最大偏点=#" + mesPoint.Value + "；PLC 无有效点。";
            }

            return summary;
        }

        private static int? FindMaxNormalizedPoint(decimal?[] slots, double minValue, double maxValue)
        {
            if (slots == null || slots.Length == 0)
            {
                return null;
            }

            var bestPoint = (int?)null;
            var bestMag = double.MinValue;
            var count = Math.Min(12, slots.Length);
            for (var i = 0; i < count; i++)
            {
                if (!slots[i].HasValue)
                {
                    continue;
                }

                var mag = RadarChartBuilder.NormalizeToUnitRadius((double)slots[i].Value, minValue, maxValue);
                if (mag > bestMag)
                {
                    bestMag = mag;
                    bestPoint = i + 1;
                }
            }

            return bestPoint;
        }
    }

    /// <summary>入料对比偏心 X/Y 摘要（图例短格式）。</summary>
    public static class IncomingEccentricSummary
    {
        public static string BuildCombinedSummary(
            RadarBiasSummary bias,
            decimal? plcX,
            decimal? plcY,
            decimal? plcD,
            decimal? mesX,
            decimal? mesY,
            decimal? mesD)
        {
            var biasText = bias?.Text ?? "偏心摘要：—";
            return biasText + Environment.NewLine + FormatXyLine(plcX, plcY, plcD, mesX, mesY, mesD);
        }

        public static string FormatXyLine(
            decimal? plcX,
            decimal? plcY,
            decimal? plcD,
            decimal? mesX,
            decimal? mesY,
            decimal? mesD)
        {
            var plcPart = plcX.HasValue && plcY.HasValue
                ? "PLC X=" + EccentricityXyCalculator.FormatLegend(plcX)
                    + " Y=" + EccentricityXyCalculator.FormatLegend(plcY)
                    + " D=" + FormatDiameterLegend(plcD, plcX, plcY)
                : "PLC —";

            var mesPart = mesX.HasValue && mesY.HasValue
                ? "MES X=" + EccentricityXyCalculator.FormatLegend(mesX)
                    + " Y=" + EccentricityXyCalculator.FormatLegend(mesY)
                    + " D=" + FormatDiameterLegend(mesD, mesX, mesY)
                : "MES —";

            var deltaPart = string.Empty;
            if (plcX.HasValue && plcY.HasValue && mesX.HasValue && mesY.HasValue)
            {
                var deltaX = mesX.Value - plcX.Value;
                var deltaY = mesY.Value - plcY.Value;
                deltaPart = " | ΔX=" + EccentricityXyCalculator.FormatLegend(deltaX)
                    + " ΔY=" + EccentricityXyCalculator.FormatLegend(deltaY);

                var resolvedPlcD = ResolveDiameter(plcD, plcX, plcY);
                var resolvedMesD = ResolveDiameter(mesD, mesX, mesY);
                if (resolvedPlcD.HasValue && resolvedMesD.HasValue)
                {
                    deltaPart += " ΔD=" + EccentricityXyCalculator.FormatLegend(resolvedMesD.Value - resolvedPlcD.Value);
                }
            }

            return "偏心XY：" + plcPart + " | " + mesPart + deltaPart;
        }

        private static decimal? ResolveDiameter(decimal? storedD, decimal? x, decimal? y)
        {
            return storedD ?? EccentricityXyCalculator.ComputeOffsetDiameter(x, y);
        }

        private static string FormatDiameterLegend(decimal? storedD, decimal? x, decimal? y)
        {
            return EccentricityXyCalculator.FormatLegend(ResolveDiameter(storedD, x, y));
        }
    }
}
