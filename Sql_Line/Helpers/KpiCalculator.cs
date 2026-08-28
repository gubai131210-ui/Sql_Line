using System;
using System.Collections.Generic;
using System.Linq;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    public static class KpiCalculator
    {
        /// <summary>
        /// Σ(每 SN 的 Max(CorrectionCount)) / SN 个数。无 SN 时返回 0。
        /// </summary>
        public static double AverageMaxCorrectionCount(IEnumerable<ShapingRecord> records)
        {
            if (records == null)
            {
                return 0;
            }

            var groups = records
                .GroupBy(r => r.SN ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .ToList();

            if (groups.Count == 0)
            {
                return 0;
            }

            var sum = groups.Sum(g => g.Max(r => r.CorrectionCount));
            return (double)sum / groups.Count;
        }
    }
}
