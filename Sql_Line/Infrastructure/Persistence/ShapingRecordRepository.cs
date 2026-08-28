using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Sql_Line.Models;

namespace Sql_Line.Infrastructure.Persistence
{
    public interface IShapingRecordRepository
    {
        Task<long> InsertAsync(ShapingRecord record, CancellationToken cancellationToken);
        Task<IReadOnlyList<ShapingRecord>> QueryBySnAsync(string sn, CancellationToken cancellationToken);
        Task<IReadOnlyList<ShapingRecord>> QueryByTimeRangeAsync(DateTime start, DateTime end, CancellationToken cancellationToken);
        /// <summary>导出查询：SN 与时间可组合（AND）；至少一侧有条件。</summary>
        Task<IReadOnlyList<ShapingRecord>> QueryForExportAsync(
            string snOrNull,
            DateTime? start,
            DateTime? end,
            CancellationToken cancellationToken);
        Task<IReadOnlyList<RecentSnItem>> QueryLatestDistinctSnAsync(int take, CancellationToken cancellationToken);
        Task<double> QueryAverageMaxCorrectionCountAsync(DateTime start, DateTime end, CancellationToken cancellationToken);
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
                    const string insertRecordSql = @"
INSERT INTO dbo.ShapingRecord
(
    SN, MeasureIndex, CorrectionCount, CorrectionValue, CorrectionRatio,
    Torque, MaxEccentricPos, MaxEccentricVal, EccentricX, EccentricY, CollectTime, CreatedAt
)
VALUES
(
    @SN, @MeasureIndex, @CorrectionCount, @CorrectionValue, @CorrectionRatio,
    @Torque, @MaxEccentricPos, @MaxEccentricVal, @EccentricX, @EccentricY, @CollectTime, SYSUTCDATETIME()
);
SELECT CAST(SCOPE_IDENTITY() AS BIGINT);";

                    var id = await connection.ExecuteScalarAsync<long>(
                        new CommandDefinition(
                            insertRecordSql,
                            new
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
                                CollectTime = record.CollectTime == default ? DateTime.Now : record.CollectTime
                            },
                            transaction,
                            cancellationToken: cancellationToken)).ConfigureAwait(false);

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

        public async Task<double> QueryAverageMaxCorrectionCountAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT
    CASE WHEN COUNT(*) = 0 THEN CAST(0 AS FLOAT)
         ELSE CAST(SUM(MaxCorr) AS FLOAT) / COUNT(*)
    END AS AvgMaxCorr
FROM
(
    SELECT SN, MAX(CorrectionCount) AS MaxCorr
    FROM dbo.ShapingRecord
    WHERE CollectTime >= @StartTime AND CollectTime <= @EndTime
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

        private async Task<IReadOnlyList<ShapingRecord>> QueryInternalAsync(string whereClause, object param, CancellationToken cancellationToken)
        {
            var sql = @"
SELECT
    r.Id, r.SN, r.MeasureIndex, r.CorrectionCount, r.CorrectionValue, r.CorrectionRatio,
    r.Torque, r.MaxEccentricPos, r.MaxEccentricVal, r.EccentricX, r.EccentricY,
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
