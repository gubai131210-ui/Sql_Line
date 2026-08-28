using System;
using System.Collections.Generic;
using System.Linq;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    /// <summary>
    /// 按相邻 CollectTime 间隔分批，每个 SN 只保留时间最晚的一批。
    /// </summary>
    public static class LatestBatchFilter
    {
        public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(20);

        public static IReadOnlyList<ShapingRecord> KeepLatestBatchPerSn(
            IReadOnlyList<ShapingRecord> records,
            TimeSpan? gap = null)
        {
            if (records == null || records.Count == 0)
            {
                return Array.Empty<ShapingRecord>();
            }

            var threshold = gap ?? DefaultGap;
            var result = new List<ShapingRecord>();

            foreach (var group in records.GroupBy(r => r.SN ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                var ordered = group
                    .OrderBy(r => r.CollectTime)
                    .ThenBy(r => r.Id)
                    .ToList();

                if (ordered.Count == 0)
                {
                    continue;
                }

                var batchStart = 0;
                for (var i = 1; i < ordered.Count; i++)
                {
                    if (ordered[i].CollectTime - ordered[i - 1].CollectTime > threshold)
                    {
                        batchStart = i;
                    }
                }

                for (var i = batchStart; i < ordered.Count; i++)
                {
                    result.Add(ordered[i]);
                }
            }

            return result
                .OrderBy(r => r.CollectTime)
                .ThenBy(r => r.Id)
                .ToList();
        }
    }

    /// <summary>雷达笔序勾选辅助（批量改选，便于单测）。</summary>
    public static class RadarStrokeSelectionHelper
    {
        public static void DeselectAll(IList<bool> selectedFlags)
        {
            if (selectedFlags == null)
            {
                return;
            }

            for (var i = 0; i < selectedFlags.Count; i++)
            {
                selectedFlags[i] = false;
            }
        }

        /// <summary>仅勾选首、末（单笔时只勾该笔）。</summary>
        public static void SelectFirstAndLast(IList<bool> selectedFlags)
        {
            if (selectedFlags == null || selectedFlags.Count == 0)
            {
                return;
            }

            for (var i = 0; i < selectedFlags.Count; i++)
            {
                selectedFlags[i] = false;
            }

            selectedFlags[0] = true;
            if (selectedFlags.Count > 1)
            {
                selectedFlags[selectedFlags.Count - 1] = true;
            }
        }
    }
}
