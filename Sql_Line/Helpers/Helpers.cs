using System;
using System.Configuration;
using Sql_Line.Models;

namespace Sql_Line.Helpers
{
    public static class AppOptionsLoader
    {
        public static AppOptions Load()
        {
            return new AppOptions
            {
                Ip = Get("IP", "127.0.0.1"),
                Port = int.Parse(Get("Port", "502")),
                SlaveAddress = byte.Parse(Get("SlaveAddress", "0")),
                ConnectionTimeoutMs = int.Parse(Get("ConnectionTimeoutMs", "1000")),
                PollDelayMs = int.Parse(Get("PollDelayMs", "200")),
                ReconnectDelayMs = int.Parse(Get("ReconnectDelayMs", "1000")),
                ConnectionString = ConfigurationManager.ConnectionStrings["MeasureDB"]?.ConnectionString
                    ?? throw new ConfigurationErrorsException("缺少 connectionStrings/MeasureDB"),
                RegTriggerFlag = ushort.Parse(GetRequired("触发标志位")),
                RegSn = ushort.Parse(GetRequired("产品码")),
                RegCorrectionCount = ushort.Parse(GetRequired("修正次数")),
                RegCorrectionValue = ushort.Parse(GetRequired("修正值")),
                RegCorrectionRatio = ushort.Parse(GetRequired("每次整形的修正比例")),
                RegTorque = ushort.Parse(GetRequired("扭矩")),
                RegMaxEccentricVal = ushort.Parse(GetRequired("最大偏心值")),
                RegMaxEccentricPos = ushort.Parse(GetRequired("最大偏心位置")),
                RegFirstPoint = ushort.Parse(GetRequired("第一个量测值")),
                SnRegisterLength = ushort.Parse(Get("产品码长度", "40")),
                RadarMinValue = double.Parse(Get("雷达图最小值", "0")),
                RadarMaxValue = double.Parse(Get("雷达图最大值", "1")),
                Radar6MinValue = double.Parse(Get("六点雷达最小值", "0")),
                Radar6MaxValue = double.Parse(Get("六点雷达最大值", "1")),
                DefaultLookbackHours = Math.Max(1, int.Parse(Get("默认回溯小时", "24"))),
                RecentSnCount = Math.Max(1, int.Parse(Get("最新SN条数", "5"))),
                Radar12RefMin = GetOptionalDouble("十二点雷达参考最小值"),
                Radar12RefMax = GetOptionalDouble("十二点雷达参考最大值"),
                Radar6RefMin = GetOptionalDouble("六点雷达参考最小值"),
                Radar6RefMax = GetOptionalDouble("六点雷达参考最大值"),
                MesFactory = Get("MES工厂代码", "WJ7"),
                MesEmpNo = Get("MES工号", "884793"),
                MesTongxinWipGroup = Get("MES同心差WipGroup", "S2_STA_LORDING"),
                MesTongxinItemPrefix = Get("MES同心差项前缀", "tongxin difference"),
                ConcentricShapingPlcRadarMin = double.Parse(Get("同心度整形PLC雷达图最小值", "0")),
                ConcentricShapingPlcRadarMax = double.Parse(Get("同心度整形PLC雷达图最大值", "1")),
                IncomingMesRadarMin = double.Parse(Get("入料MES雷达最小值", "0")),
                IncomingMesRadarMax = double.Parse(Get("入料MES雷达最大值", "1")),
                SpcIntervalMinutes = Math.Max(1, int.Parse(Get("SPC间隔分钟", "60"))),
                HighCorrectionCountThreshold = Math.Max(0, int.Parse(Get("高修正次数阈值", "4")))
            };
        }

        private static double? GetOptionalDouble(string key)
        {
            var value = ConfigurationManager.AppSettings[key];
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (double.TryParse(value.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            if (double.TryParse(value.Trim(), out parsed))
            {
                return parsed;
            }

            return null;
        }

        private static string Get(string key, string fallback)
        {
            var value = ConfigurationManager.AppSettings[key];
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private static string GetRequired(string key)
        {
            var value = ConfigurationManager.AppSettings[key];
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ConfigurationErrorsException("缺少 appSettings 键: " + key);
            }

            return value.Trim();
        }
    }

    public static class ChartAxisHelper
    {
        /// <summary>X 轴可用字段（不含 12 点量测值）。</summary>
        public static readonly ChartAxisField[] XAxisFields =
        {
            ChartAxisField.CorrectionCount,
            ChartAxisField.MeasureIndex,
            ChartAxisField.CorrectionValue,
            ChartAxisField.CorrectionRatio,
            ChartAxisField.Torque,
            ChartAxisField.MaxEccentricPos,
            ChartAxisField.MaxEccentricVal,
            ChartAxisField.CollectTime
        };

        /// <summary>Y 轴可用字段（标量 + 第1～12个点量测值）。</summary>
        public static readonly ChartAxisField[] YAxisFields =
        {
            ChartAxisField.CorrectionCount,
            ChartAxisField.MeasureIndex,
            ChartAxisField.CorrectionValue,
            ChartAxisField.CorrectionRatio,
            ChartAxisField.Torque,
            ChartAxisField.MaxEccentricPos,
            ChartAxisField.MaxEccentricVal,
            ChartAxisField.CollectTime,
            ChartAxisField.Point1,
            ChartAxisField.Point2,
            ChartAxisField.Point3,
            ChartAxisField.Point4,
            ChartAxisField.Point5,
            ChartAxisField.Point6,
            ChartAxisField.Point7,
            ChartAxisField.Point8,
            ChartAxisField.Point9,
            ChartAxisField.Point10,
            ChartAxisField.Point11,
            ChartAxisField.Point12
        };

        public static bool TryGetPointIndex(ChartAxisField field, out int zeroBasedIndex)
        {
            if (field >= ChartAxisField.Point1 && field <= ChartAxisField.Point12)
            {
                zeroBasedIndex = (int)field - (int)ChartAxisField.Point1;
                return true;
            }

            zeroBasedIndex = -1;
            return false;
        }

        public static string GetDisplayName(ChartAxisField field)
        {
            if (TryGetPointIndex(field, out var index))
            {
                return "第" + (index + 1) + "个点量测值";
            }

            switch (field)
            {
                case ChartAxisField.CorrectionCount: return "修正次数";
                case ChartAxisField.MeasureIndex: return "量测次数";
                case ChartAxisField.CorrectionValue: return "修正值";
                case ChartAxisField.CorrectionRatio: return "修正比例";
                case ChartAxisField.Torque: return "扭矩";
                case ChartAxisField.MaxEccentricPos: return "最大偏心位置";
                case ChartAxisField.MaxEccentricVal: return "最大偏心值";
                case ChartAxisField.CollectTime: return "采集时间";
                default: return field.ToString();
            }
        }

        public static double GetNumericValue(ShapingRecord record, ChartAxisField field)
        {
            if (TryGetPointIndex(field, out var index))
            {
                if (record?.Points == null || index < 0 || index >= record.Points.Length)
                {
                    return 0;
                }

                return (double)record.Points[index];
            }

            switch (field)
            {
                case ChartAxisField.CorrectionCount: return record.CorrectionCount;
                case ChartAxisField.MeasureIndex: return record.MeasureIndex;
                case ChartAxisField.CorrectionValue: return record.CorrectionValue;
                case ChartAxisField.CorrectionRatio: return (double)record.CorrectionRatio;
                case ChartAxisField.Torque: return record.Torque;
                case ChartAxisField.MaxEccentricPos: return record.MaxEccentricPos;
                case ChartAxisField.MaxEccentricVal: return (double)record.MaxEccentricVal;
                case ChartAxisField.CollectTime: return record.CollectTime.ToOADate();
                default: return 0;
            }
        }
    }

    public static class ModbusDataConverter
    {
        public static int ToInt32LittleWordFirst(ushort low, ushort high)
        {
            return (high << 16) | low;
        }

        public static string ToUtf8String(ushort[] registers)
        {
            if (registers == null || registers.Length == 0)
            {
                return string.Empty;
            }

            var bytes = new byte[registers.Length * 2];
            for (var i = 0; i < registers.Length; i++)
            {
                bytes[i * 2] = (byte)(registers[i] & 0xFF);
                bytes[i * 2 + 1] = (byte)(registers[i] >> 8);
            }

            return System.Text.Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n');
        }
    }
}
