using System;
using System.Collections.Generic;

namespace Sql_Line.Models
{
    public sealed class AppOptions
    {
        public string Ip { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 502;
        public byte SlaveAddress { get; set; } = 0;
        public int ConnectionTimeoutMs { get; set; } = 1000;
        public int PollDelayMs { get; set; } = 200;
        public int ReconnectDelayMs { get; set; } = 1000;
        public string ConnectionString { get; set; } = string.Empty;

        public ushort RegTriggerFlag { get; set; }
        public ushort RegSn { get; set; }
        public ushort RegCorrectionCount { get; set; }
        public ushort RegCorrectionValue { get; set; }
        public ushort RegCorrectionRatio { get; set; }
        public ushort RegTorque { get; set; }
        public ushort RegMaxEccentricVal { get; set; }
        public ushort RegMaxEccentricPos { get; set; }
        public ushort RegFirstPoint { get; set; }
        public ushort SnRegisterLength { get; set; } = 40;

        /// <summary>12 点雷达径向最小值（默认 0；兼作圆度分母）。</summary>
        public double RadarMinValue { get; set; } = 0;

        /// <summary>12 点雷达径向最大值（默认 1；兼作圆度分母）。</summary>
        public double RadarMaxValue { get; set; } = 1;

        /// <summary>6 点对径差雷达径向最小值（默认 0）。</summary>
        public double Radar6MinValue { get; set; } = 0;

        /// <summary>6 点对径差雷达径向最大值（默认 1）。</summary>
        public double Radar6MaxValue { get; set; } = 1;

        /// <summary>折线/KPI 默认回溯小时数（默认 24）。</summary>
        public int DefaultLookbackHours { get; set; } = 24;

        /// <summary>雷达页最新 SN 列表条数（默认 5）。</summary>
        public int RecentSnCount { get; set; } = 5;

        /// <summary>12 点雷达参考最小值（空=不画）。</summary>
        public double? Radar12RefMin { get; set; }

        /// <summary>12 点雷达参考最大值（空=不画）。</summary>
        public double? Radar12RefMax { get; set; }

        /// <summary>6 点雷达参考最小值（空=不画）。</summary>
        public double? Radar6RefMin { get; set; }

        /// <summary>6 点雷达参考最大值（空=不画）。</summary>
        public double? Radar6RefMax { get; set; }

        /// <summary>MES 工厂代码（默认 WJ7）。</summary>
        public string MesFactory { get; set; } = "WJ7";

        /// <summary>MES 工号。</summary>
        public string MesEmpNo { get; set; } = "884793";

        /// <summary>TestValueQuery 固定 WipGroup。</summary>
        public string MesTongxinWipGroup { get; set; } = "S2_STA_LORDING";

        /// <summary>同心差项名前缀，拼接 1～12，如 tongxin difference1。</summary>
        public string MesTongxinItemPrefix { get; set; } = "tongxin difference";

        /// <summary>同心度整形 PLC 雷达图最小值。</summary>
        public double ConcentricShapingPlcRadarMin { get; set; } = 0;

        /// <summary>同心度整形 PLC 雷达图最大值。</summary>
        public double ConcentricShapingPlcRadarMax { get; set; } = 1;

        /// <summary>入料对比 MES 雷达最小值。</summary>
        public double IncomingMesRadarMin { get; set; } = 0;

        /// <summary>入料对比 MES 雷达最大值。</summary>
        public double IncomingMesRadarMax { get; set; } = 1;

        /// <summary>数据分析页 SPC 分桶间隔（分钟），来自 App.config「SPC间隔分钟」。</summary>
        public int SpcIntervalMinutes { get; set; } = 60;

        /// <summary>数据分析页高次占比门槛：全历史 MAX(CC) &gt; 该值；来自「高修正次数阈值」。</summary>
        public int HighCorrectionCountThreshold { get; set; } = 4;
    }

    /// <summary>SnMesProfile.MesSyncStatus</summary>
    public enum MesSyncStatus : byte
    {
        Pending = 0,
        Success = 1,
        Partial = 2,
        Failed = 3
    }

    public enum ChartMode
    {
        SingleSn = 0,
        History = 1
    }

    public enum ChartAxisField
    {
        CorrectionCount = 0,
        MeasureIndex = 1,
        CorrectionValue = 2,
        CorrectionRatio = 3,
        Torque = 4,
        MaxEccentricPos = 5,
        MaxEccentricVal = 6,
        CollectTime = 7,
        /// <summary>第 1 个点量测值（对应 Points[0]）。</summary>
        Point1 = 8,
        Point2 = 9,
        Point3 = 10,
        Point4 = 11,
        Point5 = 12,
        Point6 = 13,
        Point7 = 14,
        Point8 = 15,
        Point9 = 16,
        Point10 = 17,
        Point11 = 18,
        Point12 = 19
    }

    public sealed class LogEntry
    {
        public LogEntry(DateTime time, string level, string message)
        {
            Time = time;
            Level = level;
            Message = message;
        }

        public DateTime Time { get; }
        public string Level { get; }
        public string Message { get; }
    }

    public sealed class ShapingRecord
    {
        public long Id { get; set; }
        public string SN { get; set; } = string.Empty;
        public int MeasureIndex { get; set; }
        public int CorrectionCount { get; set; }
        public int CorrectionValue { get; set; }
        public decimal CorrectionRatio { get; set; }
        public int Torque { get; set; }
        public int MaxEccentricPos { get; set; }
        public decimal MaxEccentricVal { get; set; }
        /// <summary>偏心拟合 X（机台角序）；非法点数时为 null。</summary>
        public decimal? EccentricX { get; set; }
        /// <summary>偏心拟合 Y（机台角序）；非法点数时为 null。</summary>
        public decimal? EccentricY { get; set; }
        /// <summary>偏移直径 D=2√(X²+Y²)；X/Y 缺失时为 null。</summary>
        public decimal? EccentricD { get; set; }
        /// <summary>上一刀推动点（=上一笔 MaxEccentricPos）；CC=0 为 null。</summary>
        public byte? PushPoint { get; set; }
        /// <summary>PushPoint 所属对径 1～6。</summary>
        public byte? PushPairIndex { get; set; }
        /// <summary>上一刀目标对径在 Before 上的 DF。</summary>
        public decimal? PushDf { get; set; }
        public DateTime CollectTime { get; set; }
        public DateTime CreatedAt { get; set; }
        public decimal[] Points { get; set; } = new decimal[12];
    }

    public sealed class ShapingPushEvent
    {
        public long Id { get; set; }
        public string SN { get; set; } = string.Empty;
        public long BeforeRecordId { get; set; }
        public long AfterRecordId { get; set; }
        public byte PushPoint { get; set; }
        public byte PushPairIndex { get; set; }
        public decimal DfBefore { get; set; }
        public decimal DfAfter { get; set; }
        public decimal DfImprovement { get; set; }
        public decimal? PushRatePct { get; set; }
        public decimal? DeltaX { get; set; }
        public decimal? DeltaY { get; set; }
        public decimal? MoveResponse { get; set; }
        public int SamePointPushCount { get; set; }
        public bool IsRepeatPush { get; set; }
        public byte RepeatPushLevel { get; set; }
        public bool LowResponseFlag { get; set; }
        public bool OvershootFlag { get; set; }
        public bool IsDuplicateCorrectionCount { get; set; }
        public int RuleVersion { get; set; }
        public DateTime ComputedAt { get; set; }
    }

    /// <summary>数据分析：窗内出现过的 SN 及其全历史最大修正次数。</summary>
    public sealed class SnFinalSummary
    {
        public string SN { get; set; } = string.Empty;
        public int TotalPushCount { get; set; }
        /// <summary>用于 SPC 分桶：窗内该 SN 最后一条 CollectTime。</summary>
        public DateTime BucketTime { get; set; }
    }

    public sealed class PushEventAnalysisRow
    {
        public long Id { get; set; }
        public string SN { get; set; } = string.Empty;
        public byte PushPoint { get; set; }
        public decimal DfBefore { get; set; }
        public decimal DfAfter { get; set; }
        public decimal? PushRatePct { get; set; }
        public bool LowResponseFlag { get; set; }
        public bool OvershootFlag { get; set; }
        public DateTime AfterCollectTime { get; set; }
    }

    public sealed class DataAnalysisCache
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public IReadOnlyList<SnFinalSummary> SnSummaries { get; set; }
        public IReadOnlyList<PushEventAnalysisRow> Events { get; set; }
    }

    public sealed class ShapingPoint
    {
        public long Id { get; set; }
        public long RecordId { get; set; }
        public byte PointIndex { get; set; }
        public decimal PointValue { get; set; }
    }

    public sealed class RecentSnItem
    {
        public string SN { get; set; } = string.Empty;
        public DateTime LastCollectTime { get; set; }
    }

    /// <summary>数据查询/导出扁平行（列序与 Excel 一致）。</summary>
    public sealed class ExportRecordRow
    {
        public string SN { get; set; } = string.Empty;
        public DateTime CollectTime { get; set; }
        public int MeasureIndex { get; set; }
        public int CorrectionCount { get; set; }
        public int CorrectionValue { get; set; }
        public decimal CorrectionRatio { get; set; }
        public int Torque { get; set; }
        public int MaxEccentricPos { get; set; }
        public decimal MaxEccentricVal { get; set; }
        public decimal? EccentricX { get; set; }
        public decimal? EccentricY { get; set; }
        public decimal? EccentricD { get; set; }
        public decimal Point1 { get; set; }
        public decimal Point2 { get; set; }
        public decimal Point3 { get; set; }
        public decimal Point4 { get; set; }
        public decimal Point5 { get; set; }
        public decimal Point6 { get; set; }
        public decimal Point7 { get; set; }
        public decimal Point8 { get; set; }
        public decimal Point9 { get; set; }
        public decimal Point10 { get; set; }
        public decimal Point11 { get; set; }
        public decimal Point12 { get; set; }
    }

    /// <summary>MES 同心差基准：一 SN 一行。</summary>
    public sealed class SnMesProfile
    {
        public string SN { get; set; } = string.Empty;
        public string CaseSN { get; set; }
        public decimal? TongxinDifference1 { get; set; }
        public decimal? TongxinDifference2 { get; set; }
        public decimal? TongxinDifference3 { get; set; }
        public decimal? TongxinDifference4 { get; set; }
        public decimal? TongxinDifference5 { get; set; }
        public decimal? TongxinDifference6 { get; set; }
        public decimal? TongxinDifference7 { get; set; }
        public decimal? TongxinDifference8 { get; set; }
        public decimal? TongxinDifference9 { get; set; }
        public decimal? TongxinDifference10 { get; set; }
        public decimal? TongxinDifference11 { get; set; }
        public decimal? TongxinDifference12 { get; set; }
        public decimal? MesEccentricX { get; set; }
        public decimal? MesEccentricY { get; set; }
        public decimal? MesEccentricD { get; set; }
        public MesSyncStatus MesSyncStatus { get; set; }
        public DateTime? MesSyncTime { get; set; }
        public string MesLastError { get; set; }
        public DateTime FirstCollectTime { get; set; }
        public DateTime LastCollectTime { get; set; }
        public int ShapingRecordCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        public decimal?[] TongxinDifferences =>
            new[]
            {
                TongxinDifference1, TongxinDifference2, TongxinDifference3, TongxinDifference4,
                TongxinDifference5, TongxinDifference6, TongxinDifference7, TongxinDifference8,
                TongxinDifference9, TongxinDifference10, TongxinDifference11, TongxinDifference12
            };

        public void SetTongxinDifference(int index1Based, decimal? value)
        {
            switch (index1Based)
            {
                case 1: TongxinDifference1 = value; break;
                case 2: TongxinDifference2 = value; break;
                case 3: TongxinDifference3 = value; break;
                case 4: TongxinDifference4 = value; break;
                case 5: TongxinDifference5 = value; break;
                case 6: TongxinDifference6 = value; break;
                case 7: TongxinDifference7 = value; break;
                case 8: TongxinDifference8 = value; break;
                case 9: TongxinDifference9 = value; break;
                case 10: TongxinDifference10 = value; break;
                case 11: TongxinDifference11 = value; break;
                case 12: TongxinDifference12 = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index1Based));
            }
        }
    }

    /// <summary>入料同心度查询/导出行。</summary>
    public sealed class SnMesProfileQueryRow
    {
        public string SN { get; set; } = string.Empty;
        public string CaseSN { get; set; }
        public DateTime FirstCollectTime { get; set; }
        public DateTime LastCollectTime { get; set; }
        public DateTime? MesSyncTime { get; set; }
        public MesSyncStatus MesSyncStatus { get; set; }
        public string MesSyncStatusText
        {
            get
            {
                switch (MesSyncStatus)
                {
                    case MesSyncStatus.Pending: return "Pending";
                    case MesSyncStatus.Success: return "Success";
                    case MesSyncStatus.Partial: return "Partial";
                    case MesSyncStatus.Failed: return "Failed";
                    default: return MesSyncStatus.ToString();
                }
            }
        }

        public string MesLastError { get; set; }
        public decimal? TongxinDifference1 { get; set; }
        public decimal? TongxinDifference2 { get; set; }
        public decimal? TongxinDifference3 { get; set; }
        public decimal? TongxinDifference4 { get; set; }
        public decimal? TongxinDifference5 { get; set; }
        public decimal? TongxinDifference6 { get; set; }
        public decimal? TongxinDifference7 { get; set; }
        public decimal? TongxinDifference8 { get; set; }
        public decimal? TongxinDifference9 { get; set; }
        public decimal? TongxinDifference10 { get; set; }
        public decimal? TongxinDifference11 { get; set; }
        public decimal? TongxinDifference12 { get; set; }
        public decimal? MesEccentricX { get; set; }
        public decimal? MesEccentricY { get; set; }
        public decimal? MesEccentricD { get; set; }

        public static SnMesProfileQueryRow FromProfile(SnMesProfile profile)
        {
            if (profile == null)
            {
                return null;
            }

            return new SnMesProfileQueryRow
            {
                SN = profile.SN,
                CaseSN = profile.CaseSN,
                FirstCollectTime = profile.FirstCollectTime,
                LastCollectTime = profile.LastCollectTime,
                MesSyncTime = profile.MesSyncTime,
                MesSyncStatus = profile.MesSyncStatus,
                MesLastError = profile.MesLastError,
                TongxinDifference1 = profile.TongxinDifference1,
                TongxinDifference2 = profile.TongxinDifference2,
                TongxinDifference3 = profile.TongxinDifference3,
                TongxinDifference4 = profile.TongxinDifference4,
                TongxinDifference5 = profile.TongxinDifference5,
                TongxinDifference6 = profile.TongxinDifference6,
                TongxinDifference7 = profile.TongxinDifference7,
                TongxinDifference8 = profile.TongxinDifference8,
                TongxinDifference9 = profile.TongxinDifference9,
                TongxinDifference10 = profile.TongxinDifference10,
                TongxinDifference11 = profile.TongxinDifference11,
                TongxinDifference12 = profile.TongxinDifference12,
                MesEccentricX = profile.MesEccentricX,
                MesEccentricY = profile.MesEccentricY,
                MesEccentricD = profile.MesEccentricD
            };
        }
    }
}
