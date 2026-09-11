namespace Sql_Line.Helpers
{
    /// <summary>
    /// 数据分析厂别：按 SN 左起第 4–5 位区分范斯特(38) / 华新(46)。
    /// 「全部」= 仅识别出的 38∪46，不含其它 SN。
    /// </summary>
    public enum SnFactoryFilter
    {
        /// <summary>仅第 4–5 位为 38 或 46。</summary>
        AllRecognized = 0,
        Fanster38 = 1,
        Huaxin46 = 2
    }

    public static class SnFactoryHelper
    {
        public const string FansterCode = "38";
        public const string HuaxinCode = "46";

        /// <summary>取 SN 第 4–5 位；非 38/46 或过短返回 null。</summary>
        public static string TryGetCode(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn) || sn.Length < 5)
            {
                return null;
            }

            var code = sn.Substring(3, 2);
            if (code == FansterCode || code == HuaxinCode)
            {
                return code;
            }

            return null;
        }

        public static bool Matches(string sn, SnFactoryFilter filter)
        {
            var code = TryGetCode(sn);
            if (code == null)
            {
                return false;
            }

            switch (filter)
            {
                case SnFactoryFilter.Fanster38:
                    return code == FansterCode;
                case SnFactoryFilter.Huaxin46:
                    return code == HuaxinCode;
                default:
                    return true; // AllRecognized：已是 38|46
            }
        }

        /// <summary>
        /// SQL 条件（无前导 AND）。columnSql 如 "SN" 或 "e.SN"。
        /// SQL Server：SUBSTRING 1-based。
        /// </summary>
        public static string BuildSqlPredicate(string columnSql, SnFactoryFilter filter)
        {
            if (string.IsNullOrWhiteSpace(columnSql))
            {
                columnSql = "SN";
            }

            var len = "LEN(" + columnSql + ") >= 5";
            var sub = "SUBSTRING(" + columnSql + ", 4, 2)";
            switch (filter)
            {
                case SnFactoryFilter.Fanster38:
                    return len + " AND " + sub + " = '" + FansterCode + "'";
                case SnFactoryFilter.Huaxin46:
                    return len + " AND " + sub + " = '" + HuaxinCode + "'";
                default:
                    return len + " AND " + sub + " IN ('" + FansterCode + "','" + HuaxinCode + "')";
            }
        }
    }
}
