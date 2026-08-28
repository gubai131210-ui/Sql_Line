using System;
using System.Globalization;
using MESApiSource;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    public static class MesTestValueParser
    {
        /// <summary>
        /// 从 TEST_VALUE_QUERY 响应取 description 第一段实测值；result 非 OK 返回 null。
        /// 例：3.31}3.60}3.00} → 3.31
        /// </summary>
        public static decimal? ParseFirstValue(API_Result apiResult)
        {
            if (apiResult == null || !apiResult.Result)
            {
                return null;
            }

            var description = apiResult.JreturnInfo?["description"]?.ToString();
            return ParseFirstValueFromDescription(description);
        }

        public static decimal? ParseFirstValueFromDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description))
            {
                return null;
            }

            var parts = description.Split(new[] { '}' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return null;
            }

            var first = parts[0].Trim();
            if (decimal.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            if (decimal.TryParse(first, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            {
                return value;
            }

            return null;
        }
    }

    public static class MesSyncStatusHelper
    {
        public static MesSyncStatus Resolve(int okCount, int failCount)
        {
            if (okCount == 12)
            {
                return MesSyncStatus.Success;
            }

            if (okCount == 0)
            {
                return MesSyncStatus.Failed;
            }

            return MesSyncStatus.Partial;
        }
    }
}
