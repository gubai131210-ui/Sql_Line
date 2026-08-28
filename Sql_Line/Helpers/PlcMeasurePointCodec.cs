using System;

namespace Sql_Line.Helpers
{
    /// <summary>
    /// PLC 量测点 DINT → 工程值：|raw|×0.01，保留 4 位小数（与现场约定一致，入库无符号）。
    /// </summary>
    public static class PlcMeasurePointCodec
    {
        public static decimal FromRawDint(int raw)
        {
            return Math.Round(Math.Abs(raw * 0.01m), 4, MidpointRounding.AwayFromZero);
        }
    }
}
