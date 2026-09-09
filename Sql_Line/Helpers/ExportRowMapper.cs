using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    public static class ExportRowMapper
    {
        public static readonly string[] ColumnHeaders =
        {
            "SN",
            "采集时间",
            "量测次数",
            "修正次数",
            "整形值",
            "每次整形的修正比例",
            "扭矩",
            "最大偏心位置",
            "最大偏心值",
            "偏心X",
            "偏心Y",
            "偏心D",
            "点1", "点2", "点3", "点4", "点5", "点6",
            "点7", "点8", "点9", "点10", "点11", "点12"
        };

        public static IReadOnlyList<ExportRecordRow> FromRecords(IReadOnlyList<ShapingRecord> records)
        {
            if (records == null || records.Count == 0)
            {
                return Array.Empty<ExportRecordRow>();
            }

            return records.Select(FromRecord).ToList();
        }

        public static ExportRecordRow FromRecord(ShapingRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            var pts = record.Points ?? new decimal[12];
            return new ExportRecordRow
            {
                SN = record.SN ?? string.Empty,
                CollectTime = record.CollectTime,
                MeasureIndex = record.MeasureIndex,
                CorrectionCount = record.CorrectionCount,
                CorrectionValue = record.CorrectionValue,
                CorrectionRatio = record.CorrectionRatio,
                Torque = record.Torque,
                MaxEccentricPos = record.MaxEccentricPos,
                MaxEccentricVal = record.MaxEccentricVal,
                EccentricX = record.EccentricX,
                EccentricY = record.EccentricY,
                EccentricD = record.EccentricD,
                Point1 = GetPoint(pts, 0),
                Point2 = GetPoint(pts, 1),
                Point3 = GetPoint(pts, 2),
                Point4 = GetPoint(pts, 3),
                Point5 = GetPoint(pts, 4),
                Point6 = GetPoint(pts, 5),
                Point7 = GetPoint(pts, 6),
                Point8 = GetPoint(pts, 7),
                Point9 = GetPoint(pts, 8),
                Point10 = GetPoint(pts, 9),
                Point11 = GetPoint(pts, 10),
                Point12 = GetPoint(pts, 11)
            };
        }

        private static decimal GetPoint(decimal[] pts, int index)
        {
            return index < pts.Length ? pts[index] : 0m;
        }
    }

    /// <summary>导出查询条件解析（1A：SN 与时间可组合，都空禁止）。</summary>
    public static class ExportQueryCriteria
    {
        public static bool TryResolve(
            string snText,
            string startText,
            string endText,
            CultureInfo culture,
            string dateTimeFormat,
            out string snOrNull,
            out DateTime? start,
            out DateTime? end,
            out string error)
        {
            snOrNull = null;
            start = null;
            end = null;
            error = null;

            var sn = snText?.Trim() ?? string.Empty;
            var startRaw = startText?.Trim() ?? string.Empty;
            var endRaw = endText?.Trim() ?? string.Empty;
            var hasSn = sn.Length > 0;
            var hasStart = startRaw.Length > 0;
            var hasEnd = endRaw.Length > 0;

            if (!hasSn && !hasStart && !hasEnd)
            {
                error = "请至少填写 SN 或时间范围。";
                return false;
            }

            if (hasStart != hasEnd)
            {
                error = "起止时间需同时填写，或同时留空（仅按 SN 查询）。";
                return false;
            }

            if (hasStart)
            {
                if (!TryParseDate(startRaw, culture, dateTimeFormat, out var s) ||
                    !TryParseDate(endRaw, culture, dateTimeFormat, out var e))
                {
                    error = "时间格式无效，请使用 " + dateTimeFormat + "。";
                    return false;
                }

                if (e < s)
                {
                    error = "结束时间不能早于开始时间。";
                    return false;
                }

                start = s;
                end = e;
            }

            if (hasSn)
            {
                snOrNull = sn;
            }

            if (snOrNull == null && start == null)
            {
                error = "请至少填写 SN 或时间范围。";
                return false;
            }

            return true;
        }

        private static bool TryParseDate(string text, CultureInfo culture, string format, out DateTime value)
        {
            if (DateTime.TryParseExact(text, format, culture, DateTimeStyles.None, out value))
            {
                return true;
            }

            return DateTime.TryParse(text, culture, DateTimeStyles.None, out value);
        }
    }
}
