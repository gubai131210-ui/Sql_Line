using System;

namespace Sql_Line.Helpers
{
    /// <summary>
    /// MES tongxin difference1～12 → 雷达/PLC 点位映射。
    /// </summary>
    public static class MesPlcPointMapper
    {
        /// <summary>
        /// 雷达点号（1～12）对应的 MES 项号（1～12）。
        /// 例：雷达点1 ← difference2；雷达点2 ← difference1；雷达点3 ← difference12 …
        /// </summary>
        public static int MesItemIndexForPlcPoint(int plcPoint1Based)
        {
            if (plcPoint1Based < 1 || plcPoint1Based > 12)
            {
                throw new ArgumentOutOfRangeException(nameof(plcPoint1Based));
            }

            if (plcPoint1Based == 1)
            {
                return 2;
            }

            if (plcPoint1Based == 2)
            {
                return 1;
            }

            return 15 - plcPoint1Based;
        }

        /// <summary>
        /// MES 项号（1～12）应画在哪个 PLC/雷达点号。
        /// </summary>
        public static int PlcPointForMesItem(int mesItem1Based)
        {
            if (mesItem1Based < 1 || mesItem1Based > 12)
            {
                throw new ArgumentOutOfRangeException(nameof(mesItem1Based));
            }

            for (var p = 1; p <= 12; p++)
            {
                if (MesItemIndexForPlcPoint(p) == mesItem1Based)
                {
                    return p;
                }
            }

            throw new InvalidOperationException("映射表不完整。");
        }

        /// <summary>
        /// 将 MES difference1～12（下标 0 = 项1）排列到雷达槽位（下标 0 = 点1）。
        /// </summary>
        public static decimal?[] ToRadarSlots(decimal?[] mesDifferences)
        {
            var slots = new decimal?[12];
            if (mesDifferences == null)
            {
                return slots;
            }

            for (var plcPoint = 1; plcPoint <= 12; plcPoint++)
            {
                var mesItem = MesItemIndexForPlcPoint(plcPoint);
                var idx = mesItem - 1;
                if (idx >= 0 && idx < mesDifferences.Length)
                {
                    slots[plcPoint - 1] = mesDifferences[idx];
                }
            }

            return slots;
        }

        public static string MesItemDisplayName(int mesItem1Based)
        {
            return "tongxin difference" + mesItem1Based;
        }
    }
}
