using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Infrastructure.Persistence
{
    public interface IShapingRecordRepository
    {
        Task<long> InsertAsync(ShapingRecord record, CancellationToken cancellationToken);
        Task<IReadOnlyList<ShapingRecord>> QueryBySnAsync(string sn, CancellationToken cancellationToken);
        Task<IReadOnlyList<ShapingRecord>> QueryByTimeRangeAsync(DateTime start, DateTime end, CancellationToken cancellationToken);
        Task<IReadOnlyList<ShapingRecord>> QueryForExportAsync(
            string snOrNull,
            DateTime? start,
            DateTime? end,
            CancellationToken cancellationToken);
        Task<IReadOnlyList<RecentSnItem>> QueryLatestDistinctSnAsync(int take, CancellationToken cancellationToken);
        Task<double> QueryAverageMaxCorrectionCountAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null);
        Task<IReadOnlyList<SnFinalSummary>> QuerySnFinalSummariesAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null);
        Task<IReadOnlyList<PushEventAnalysisRow>> QueryPushEventsForAnalysisAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null);
        Task<int> BackfillPushAnalyticsAsync(
            string snOrNull,
            IProgress<(int Done, int Total, string CurrentSn)> progress,
            CancellationToken cancellationToken);
    }

    public sealed class ShapingRecordRepository : IShapingRecordRepository
    {
        private readonly string _connectionString;

        public ShapingRecordRepository(AppOptions options)
        {
            _connectionString = options?.ConnectionString
                ?? throw new ArgumentNullException(nameof(options));
        }

        public async Task<long> InsertAsync(ShapingRecord record, CancellationToken cancellationToken)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.Points == null || record.Points.Length != 12)
            {
                throw new ArgumentException("Points 必须为 12 个。", nameof(record));
            }

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                using (var transaction = connection.BeginTransaction())
                {
                    var collectTime = record.CollectTime == default ? DateTime.Now : record.CollectTime;
                    ShapingRecord previous = null;
                    try
                    {
                        previous = await LoadPreviousRecordAsync(
                            connection, transaction, record.SN, collectTime, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (SqlException)
                    {
                        // 列未升级时仍允许旧路径入库
                    }

                    if (previous != null)
                    {
                        PushAnalyticsCalculator.ApplyAfterSnapshot(previous, record);
                    }
                    else if (record.CorrectionCount <= 0)
                    {
                        record.PushPoint = null;
                        record.PushPairIndex = null;
                        record.PushDf = null;
                    }

                    long id;
                    try
                    {
                        id = await InsertRecordCoreAsync(connection, transaction, record, collectTime, withPushColumns: true, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (SqlException)
                    {
                        id = await InsertRecordCoreAsync(connection, transaction, record, collectTime, withPushColumns: false, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    record.Id = id;

                    const string insertPointSql = @"
INSERT INTO dbo.ShapingPoint (RecordId, PointIndex, PointValue)
VALUES (@RecordId, @PointIndex, @PointValue);";

                    var points = new List<object>(12);
                    for (byte i = 0; i < 12; i++)
                    {
                        points.Add(new
                        {
                            RecordId = id,
                            PointIndex = (byte)(i + 1),
                            PointValue = record.Points[i]
                        });
                    }

                    await connection.ExecuteAsync(
                        new CommandDefinition(insertPointSql, points, transaction, cancellationToken: cancellationToken))
                        .ConfigureAwait(false);

                    if (previous != null)
                    {
                        try
                        {
                            var thresholds = await LoadThresholdsAsync(connection, transaction, cancellationToken)
                                .ConfigureAwait(false);
                            var prevEvent = await LoadLastPushEventAsync(
                                connection, transaction, record.SN, cancellationToken).ConfigureAwait(false);
                            var isDupCc = await CountCorrectionAsync(
                                connection, transaction, record.SN, record.CorrectionCount, cancellationToken)
                                .ConfigureAwait(false) > 1;
                            if (PushAnalyticsCalculator.TryBuildEvent(
                                previous, record, prevEvent, thresholds, out var pushEvent))
                            {
                                pushEvent.IsDuplicateCorrectionCount = isDupCc;
                                await UpsertPushEventAsync(connection, transaction, pushEvent, cancellationToken)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (SqlException)
                        {
                            // 事件表未建时跳过
                        }
                    }

                    transaction.Commit();
                    return id;
                }
            }
        }

        public Task<IReadOnlyList<ShapingRecord>> QueryBySnAsync(string sn, CancellationToken cancellationToken)
        {
            return QueryInternalAsync(
                "WHERE r.SN = @SN",
                new { SN = sn },
                cancellationToken);
        }

        public Task<IReadOnlyList<ShapingRecord>> QueryByTimeRangeAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
        {
            return QueryInternalAsync(
                "WHERE r.CollectTime >= @StartTime AND r.CollectTime <= @EndTime",
                new { StartTime = start, EndTime = end },
                cancellationToken);
        }

        public Task<IReadOnlyList<ShapingRecord>> QueryForExportAsync(
            string snOrNull,
            DateTime? start,
            DateTime? end,
            CancellationToken cancellationToken)
        {
            var hasSn = !string.IsNullOrWhiteSpace(snOrNull);
            var hasTime = start.HasValue && end.HasValue;
            if (!hasSn && !hasTime)
            {
                throw new ArgumentException("至少需要 SN 或时间范围之一。");
            }

            var parts = new List<string>();
            var param = new DynamicParameters();
            if (hasSn)
            {
                parts.Add("r.SN = @SN");
                param.Add("SN", snOrNull.Trim());
            }

            if (hasTime)
            {
                parts.Add("r.CollectTime >= @StartTime AND r.CollectTime <= @EndTime");
                param.Add("StartTime", start.Value);
                param.Add("EndTime", end.Value);
            }

            return QueryInternalAsync("WHERE " + string.Join(" AND ", parts), param, cancellationToken);
        }

        public async Task<IReadOnlyList<RecentSnItem>> QueryLatestDistinctSnAsync(int take, CancellationToken cancellationToken)
        {
            if (take <= 0)
            {
                return Array.Empty<RecentSnItem>();
            }

            const string sql = @"
SELECT TOP (@Take) SN, LastCollectTime
FROM
(
    SELECT SN, MAX(CollectTime) AS LastCollectTime
    FROM dbo.ShapingRecord
    GROUP BY SN
) t
ORDER BY LastCollectTime DESC;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var rows = await connection.QueryAsync<RecentSnItem>(
                    new CommandDefinition(sql, new { Take = take }, cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
                return rows.ToList();
            }
        }

        public async Task<double> QueryAverageMaxCorrectionCountAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null)
        {
            var snPred = factoryFilter.HasValue
                ? " AND " + SnFactoryHelper.BuildSqlPredicate("SN", factoryFilter.Value)
                : string.Empty;
            var sql = @"
SELECT
    CASE WHEN COUNT(*) = 0 THEN CAST(0 AS FLOAT)
         ELSE CAST(SUM(MaxCorr) AS FLOAT) / COUNT(*)
    END AS AvgMaxCorr
FROM
(
    SELECT SN, MAX(CorrectionCount) AS MaxCorr
    FROM dbo.ShapingRecord
    WHERE CollectTime >= @StartTime AND CollectTime <= @EndTime" + snPred + @"
    GROUP BY SN
) t;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var value = await connection.ExecuteScalarAsync<double?>(
                    new CommandDefinition(
                        sql,
                        new { StartTime = start, EndTime = end },
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
                return value ?? 0;
            }
        }

        public async Task<IReadOnlyList<SnFinalSummary>> QuerySnFinalSummariesAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null)
        {
            // 1B：窗内出现过的 SN；TotalPushCount=全历史 MAX(CC)；BucketTime=窗内最后 CollectTime
            var snPred = factoryFilter.HasValue
                ? " AND " + SnFactoryHelper.BuildSqlPredicate("SN", factoryFilter.Value)
                : string.Empty;
            var sql = @"
SELECT
    w.SN,
    (SELECT MAX(r2.CorrectionCount) FROM dbo.ShapingRecord r2 WHERE r2.SN = w.SN) AS TotalPushCount,
    w.BucketTime
FROM
(
    SELECT SN, MAX(CollectTime) AS BucketTime
    FROM dbo.ShapingRecord
    WHERE CollectTime >= @StartTime AND CollectTime <= @EndTime" + snPred + @"
    GROUP BY SN
) w
ORDER BY w.BucketTime ASC, w.SN ASC;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var rows = await connection.QueryAsync<SnFinalSummary>(
                    new CommandDefinition(sql, new { StartTime = start, EndTime = end }, cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
                return rows.ToList();
            }
        }

        public async Task<IReadOnlyList<PushEventAnalysisRow>> QueryPushEventsForAnalysisAsync(
            DateTime start,
            DateTime end,
            CancellationToken cancellationToken,
            SnFactoryFilter? factoryFilter = null)
        {
            var snPred = factoryFilter.HasValue
                ? " AND " + SnFactoryHelper.BuildSqlPredicate("e.SN", factoryFilter.Value)
                : string.Empty;
            var sql = @"
SELECT
    e.Id, e.SN, e.PushPoint, e.DfBefore, e.DfAfter, e.PushRatePct,
    e.LowResponseFlag, e.OvershootFlag,
    a.CollectTime AS AfterCollectTime
FROM dbo.ShapingPushEvent e
INNER JOIN dbo.ShapingRecord a ON a.Id = e.AfterRecordId
WHERE a.CollectTime >= @StartTime AND a.CollectTime <= @EndTime" + snPred + @"
ORDER BY a.CollectTime ASC, e.Id ASC;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var rows = await connection.QueryAsync<PushEventAnalysisRow>(
                        new CommandDefinition(sql, new { StartTime = start, EndTime = end }, cancellationToken: cancellationToken))
                        .ConfigureAwait(false);
                    return rows.ToList();
                }
                catch (SqlException)
                {
                    return Array.Empty<PushEventAnalysisRow>();
                }
            }
        }

        public async Task<int> BackfillPushAnalyticsAsync(
            string snOrNull,
            IProgress<(int Done, int Total, string CurrentSn)> progress,
            CancellationToken cancellationToken)
        {
            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var thresholds = await LoadThresholdsAsync(connection, null, cancellationToken).ConfigureAwait(false);

                IReadOnlyList<string> sns;
                if (!string.IsNullOrWhiteSpace(snOrNull))
                {
                    sns = new[] { snOrNull.Trim() };
                }
                else
                {
                    sns = (await connection.QueryAsync<string>(
                        new CommandDefinition(
                            "SELECT DISTINCT SN FROM dbo.ShapingRecord ORDER BY SN",
                            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
                }

                var total = sns.Count;
                progress?.Report((0, total, string.Empty));

                var eventCount = 0;
                var done = 0;
                foreach (var sn in sns)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report((done, total, sn));
                    var records = await QueryBySnAsync(sn, cancellationToken).ConfigureAwait(false);
                    if (records.Count == 0)
                    {
                        done++;
                        progress?.Report((done, total, sn));
                        continue;
                    }

                    using (var transaction = connection.BeginTransaction())
                    {
                        await connection.ExecuteAsync(
                            new CommandDefinition(
                                "DELETE FROM dbo.ShapingPushEvent WHERE SN = @SN",
                                new { SN = sn },
                                transaction,
                                cancellationToken: cancellationToken)).ConfigureAwait(false);

                        // reset snapshots
                        await connection.ExecuteAsync(
                            new CommandDefinition(
                                @"UPDATE dbo.ShapingRecord
SET PushPoint = NULL, PushPairIndex = NULL, PushDf = NULL
WHERE SN = @SN",
                                new { SN = sn },
                                transaction,
                                cancellationToken: cancellationToken)).ConfigureAwait(false);

                        ShapingPushEvent prevEvent = null;
                        for (var i = 0; i < records.Count; i++)
                        {
                            var after = records[i];
                            if (i == 0)
                            {
                                continue;
                            }

                            var before = records[i - 1];
                            PushAnalyticsCalculator.ApplyAfterSnapshot(before, after);
                            await connection.ExecuteAsync(
                                new CommandDefinition(
                                    @"UPDATE dbo.ShapingRecord
SET PushPoint = @PushPoint, PushPairIndex = @PushPairIndex, PushDf = @PushDf
WHERE Id = @Id",
                                    new
                                    {
                                        after.Id,
                                        after.PushPoint,
                                        after.PushPairIndex,
                                        after.PushDf
                                    },
                                    transaction,
                                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                            if (!PushAnalyticsCalculator.TryBuildEvent(
                                before, after, prevEvent, thresholds, out var ev))
                            {
                                continue;
                            }

                            var dup = records.Count(r => r.Id != after.Id && r.CorrectionCount == after.CorrectionCount) > 0;
                            ev.IsDuplicateCorrectionCount = dup;
                            await UpsertPushEventAsync(connection, transaction, ev, cancellationToken)
                                .ConfigureAwait(false);
                            prevEvent = ev;
                            eventCount++;
                        }

                        transaction.Commit();
                    }

                    done++;
                    progress?.Report((done, total, sn));
                }

                return eventCount;
            }
        }

        private static async Task<long> InsertRecordCoreAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            ShapingRecord record,
            DateTime collectTime,
            bool withPushColumns,
            CancellationToken cancellationToken)
        {
            string sql;
            object args;
            if (withPushColumns)
            {
                sql = @"
INSERT INTO dbo.ShapingRecord
(
    SN, MeasureIndex, CorrectionCount, CorrectionValue, CorrectionRatio,
    Torque, MaxEccentricPos, MaxEccentricVal, EccentricX, EccentricY, EccentricD,
    PushPoint, PushPairIndex, PushDf, CollectTime, CreatedAt
)
VALUES
(
    @SN, @MeasureIndex, @CorrectionCount, @CorrectionValue, @CorrectionRatio,
    @Torque, @MaxEccentricPos, @MaxEccentricVal, @EccentricX, @EccentricY, @EccentricD,
    @PushPoint, @PushPairIndex, @PushDf, @CollectTime, SYSUTCDATETIME()
);
SELECT CAST(SCOPE_IDENTITY() AS BIGINT);";
                args = new
                {
                    record.SN,
                    record.MeasureIndex,
                    record.CorrectionCount,
                    record.CorrectionValue,
                    record.CorrectionRatio,
                    record.Torque,
                    record.MaxEccentricPos,
                    record.MaxEccentricVal,
                    record.EccentricX,
                    record.EccentricY,
                    record.EccentricD,
                    record.PushPoint,
                    record.PushPairIndex,
                    record.PushDf,
                    CollectTime = collectTime
                };
            }
            else
            {
                sql = @"
INSERT INTO dbo.ShapingRecord
(
    SN, MeasureIndex, CorrectionCount, CorrectionValue, CorrectionRatio,
    Torque, MaxEccentricPos, MaxEccentricVal, EccentricX, EccentricY, EccentricD, CollectTime, CreatedAt
)
VALUES
(
    @SN, @MeasureIndex, @CorrectionCount, @CorrectionValue, @CorrectionRatio,
    @Torque, @MaxEccentricPos, @MaxEccentricVal, @EccentricX, @EccentricY, @EccentricD, @CollectTime, SYSUTCDATETIME()
);
SELECT CAST(SCOPE_IDENTITY() AS BIGINT);";
                args = new
                {
                    record.SN,
                    record.MeasureIndex,
                    record.CorrectionCount,
                    record.CorrectionValue,
                    record.CorrectionRatio,
                    record.Torque,
                    record.MaxEccentricPos,
                    record.MaxEccentricVal,
                    record.EccentricX,
                    record.EccentricY,
                    record.EccentricD,
                    CollectTime = collectTime
                };
            }

            return await connection.ExecuteScalarAsync<long>(
                new CommandDefinition(sql, args, transaction, cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }

        private static async Task<ShapingRecord> LoadPreviousRecordAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string sn,
            DateTime collectTime,
            CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT TOP 1
    r.Id, r.SN, r.MeasureIndex, r.CorrectionCount, r.CorrectionValue, r.CorrectionRatio,
    r.Torque, r.MaxEccentricPos, r.MaxEccentricVal, r.EccentricX, r.EccentricY, r.EccentricD,
    r.CollectTime, r.CreatedAt
FROM dbo.ShapingRecord r
WHERE r.SN = @SN
ORDER BY r.CollectTime DESC, r.Id DESC;";

            var row = await connection.QuerySingleOrDefaultAsync<ShapingRecord>(
                new CommandDefinition(
                    sql,
                    new { SN = sn },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (row == null)
            {
                return null;
            }

            row.Points = await LoadPointsAsync(connection, transaction, row.Id, cancellationToken)
                .ConfigureAwait(false);
            return row;
        }

        private static async Task<decimal[]> LoadPointsAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            long recordId,
            CancellationToken cancellationToken)
        {
            var points = new decimal[12];
            var rows = await connection.QueryAsync<(byte PointIndex, decimal PointValue)>(
                new CommandDefinition(
                    "SELECT PointIndex, PointValue FROM dbo.ShapingPoint WHERE RecordId = @Id",
                    new { Id = recordId },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            foreach (var p in rows)
            {
                if (p.PointIndex >= 1 && p.PointIndex <= 12)
                {
                    points[p.PointIndex - 1] = p.PointValue;
                }
            }

            return points;
        }

        private static async Task<ShapingPushEvent> LoadLastPushEventAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string sn,
            CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT TOP 1 *
FROM dbo.ShapingPushEvent
WHERE SN = @SN
ORDER BY AfterRecordId DESC;";
            return await connection.QuerySingleOrDefaultAsync<ShapingPushEvent>(
                new CommandDefinition(sql, new { SN = sn }, transaction, cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }

        private static async Task<int> CountCorrectionAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            string sn,
            int correctionCount,
            CancellationToken cancellationToken)
        {
            return await connection.ExecuteScalarAsync<int>(
                new CommandDefinition(
                    @"SELECT COUNT(1) FROM dbo.ShapingRecord
WHERE SN = @SN AND CorrectionCount = @CorrectionCount",
                    new { SN = sn, CorrectionCount = correctionCount },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        private static async Task UpsertPushEventAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            ShapingPushEvent e,
            CancellationToken cancellationToken)
        {
            const string sql = @"
MERGE dbo.ShapingPushEvent AS t
USING (SELECT @AfterRecordId AS AfterRecordId) AS s
ON t.AfterRecordId = s.AfterRecordId
WHEN MATCHED THEN UPDATE SET
    SN = @SN, BeforeRecordId = @BeforeRecordId, PushPoint = @PushPoint, PushPairIndex = @PushPairIndex,
    DfBefore = @DfBefore, DfAfter = @DfAfter, DfImprovement = @DfImprovement, PushRatePct = @PushRatePct,
    DeltaX = @DeltaX, DeltaY = @DeltaY, MoveResponse = @MoveResponse,
    SamePointPushCount = @SamePointPushCount, IsRepeatPush = @IsRepeatPush, RepeatPushLevel = @RepeatPushLevel,
    LowResponseFlag = @LowResponseFlag, OvershootFlag = @OvershootFlag,
    IsDuplicateCorrectionCount = @IsDuplicateCorrectionCount, RuleVersion = @RuleVersion, ComputedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT
(
    SN, BeforeRecordId, AfterRecordId, PushPoint, PushPairIndex,
    DfBefore, DfAfter, DfImprovement, PushRatePct, DeltaX, DeltaY, MoveResponse,
    SamePointPushCount, IsRepeatPush, RepeatPushLevel, LowResponseFlag, OvershootFlag,
    IsDuplicateCorrectionCount, RuleVersion, ComputedAt
)
VALUES
(
    @SN, @BeforeRecordId, @AfterRecordId, @PushPoint, @PushPairIndex,
    @DfBefore, @DfAfter, @DfImprovement, @PushRatePct, @DeltaX, @DeltaY, @MoveResponse,
    @SamePointPushCount, @IsRepeatPush, @RepeatPushLevel, @LowResponseFlag, @OvershootFlag,
    @IsDuplicateCorrectionCount, @RuleVersion, SYSUTCDATETIME()
);";

            await connection.ExecuteAsync(
                new CommandDefinition(sql, e, transaction, cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }

        private static async Task<PushAnalyticsThresholds> LoadThresholdsAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            CancellationToken cancellationToken)
        {
            var t = PushAnalyticsThresholds.Defaults;
            try
            {
                var rows = (await connection.QueryAsync<(string ConfigKey, string ConfigValue)>(
                    new CommandDefinition(
                        "SELECT ConfigKey, ConfigValue FROM dbo.AnalysisThresholdConfig",
                        transaction: transaction,
                        cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
                foreach (var row in rows)
                {
                    switch (row.ConfigKey)
                    {
                        case "N_stuck":
                            if (int.TryParse(row.ConfigValue, out var n)) t.NStuck = n;
                            break;
                        case "R_min_pct":
                            if (decimal.TryParse(row.ConfigValue, out var r)) t.RMinPct = r;
                            break;
                        case "DF_gate":
                            if (decimal.TryParse(row.ConfigValue, out var g)) t.DfGate = g;
                            break;
                        case "Rate_eps":
                            if (double.TryParse(row.ConfigValue, out var eps)) t.RateEps = eps;
                            break;
                        case "RuleVersion":
                            if (int.TryParse(row.ConfigValue, out var v)) t.RuleVersion = v;
                            break;
                    }
                }
            }
            catch (SqlException)
            {
                // use defaults
            }

            return t;
        }

        private async Task<IReadOnlyList<ShapingRecord>> QueryInternalAsync(string whereClause, object param, CancellationToken cancellationToken)
        {
            var sql = @"
SELECT
    r.Id, r.SN, r.MeasureIndex, r.CorrectionCount, r.CorrectionValue, r.CorrectionRatio,
    r.Torque, r.MaxEccentricPos, r.MaxEccentricVal, r.EccentricX, r.EccentricY, r.EccentricD,
    r.CollectTime, r.CreatedAt,
    p.PointIndex, p.PointValue
FROM dbo.ShapingRecord r
LEFT JOIN dbo.ShapingPoint p ON p.RecordId = r.Id
" + whereClause + @"
ORDER BY r.CollectTime ASC, r.Id ASC, p.PointIndex ASC;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var lookup = new Dictionary<long, ShapingRecord>();

                await connection.QueryAsync<ShapingRecord, ShapingPoint, ShapingRecord>(
                    new CommandDefinition(sql, param, cancellationToken: cancellationToken),
                    (record, point) =>
                    {
                        if (!lookup.TryGetValue(record.Id, out var existing))
                        {
                            existing = record;
                            existing.Points = new decimal[12];
                            lookup.Add(existing.Id, existing);
                        }

                        if (point != null && point.PointIndex >= 1 && point.PointIndex <= 12)
                        {
                            existing.Points[point.PointIndex - 1] = point.PointValue;
                        }

                        return existing;
                    },
                    splitOn: "PointIndex").ConfigureAwait(false);

                return lookup.Values.OrderBy(x => x.CollectTime).ThenBy(x => x.Id).ToList();
            }
        }
    }
}
