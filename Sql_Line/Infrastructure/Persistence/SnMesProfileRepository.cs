using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using System.Data.SqlClient;
using Sql_Line.Models;

namespace Sql_Line.Infrastructure.Persistence
{
    public interface ISnMesProfileRepository
    {
        /// <summary>
        /// 新 SN 插入 Pending 并返回 true（需 MES 同步）；已存在则更新计数并返回 false。
        /// </summary>
        Task<bool> EnsureExistsAsync(string sn, DateTime collectTime, CancellationToken cancellationToken);

        Task<SnMesProfile> GetBySnAsync(string sn, CancellationToken cancellationToken);

        /// <summary>按 SN 与/或 FirstCollectTime 范围查询。</summary>
        Task<IReadOnlyList<SnMesProfileQueryRow>> QueryAsync(
            string snOrNull,
            DateTime? start,
            DateTime? end,
            CancellationToken cancellationToken);

        Task UpdateMesResultAsync(
            string sn,
            string caseSn,
            SnMesProfile values,
            MesSyncStatus status,
            string lastError,
            CancellationToken cancellationToken);
    }

    public sealed class SnMesProfileRepository : ISnMesProfileRepository
    {
        private readonly string _connectionString;

        public SnMesProfileRepository(AppOptions options)
        {
            _connectionString = options?.ConnectionString
                ?? throw new ArgumentNullException(nameof(options));
        }

        public async Task<bool> EnsureExistsAsync(string sn, DateTime collectTime, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                throw new ArgumentException("SN 不能为空。", nameof(sn));
            }

            const string insertSql = @"
INSERT INTO dbo.SnMesProfile
(
    SN, FirstCollectTime, LastCollectTime, ShapingRecordCount, MesSyncStatus
)
SELECT @SN, @CollectTime, @CollectTime, 1, 0
WHERE NOT EXISTS (SELECT 1 FROM dbo.SnMesProfile WHERE SN = @SN);";

            const string updateSql = @"
UPDATE dbo.SnMesProfile
SET LastCollectTime = @CollectTime,
    ShapingRecordCount = ShapingRecordCount + 1,
    UpdatedAt = SYSUTCDATETIME()
WHERE SN = @SN;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var param = new { SN = sn.Trim(), CollectTime = collectTime };
                var inserted = await connection.ExecuteAsync(
                    new CommandDefinition(insertSql, param, cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
                if (inserted > 0)
                {
                    return true;
                }

                await connection.ExecuteAsync(
                    new CommandDefinition(updateSql, param, cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
                return false;
            }
        }

        public async Task<SnMesProfile> GetBySnAsync(string sn, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                return null;
            }

            const string sql = @"
SELECT SN, CaseSN,
    TongxinDifference1, TongxinDifference2, TongxinDifference3, TongxinDifference4,
    TongxinDifference5, TongxinDifference6, TongxinDifference7, TongxinDifference8,
    TongxinDifference9, TongxinDifference10, TongxinDifference11, TongxinDifference12,
    MesEccentricX, MesEccentricY, MesEccentricD,
    MesSyncStatus, MesSyncTime, MesLastError,
    FirstCollectTime, LastCollectTime, ShapingRecordCount, CreatedAt, UpdatedAt
FROM dbo.SnMesProfile
WHERE SN = @SN;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                return await connection.QueryFirstOrDefaultAsync<SnMesProfile>(
                    new CommandDefinition(sql, new { SN = sn.Trim() }, cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
            }
        }

        public async Task<IReadOnlyList<SnMesProfileQueryRow>> QueryAsync(
            string snOrNull,
            DateTime? start,
            DateTime? end,
            CancellationToken cancellationToken)
        {
            const string sql = @"
SELECT SN, CaseSN,
    TongxinDifference1, TongxinDifference2, TongxinDifference3, TongxinDifference4,
    TongxinDifference5, TongxinDifference6, TongxinDifference7, TongxinDifference8,
    TongxinDifference9, TongxinDifference10, TongxinDifference11, TongxinDifference12,
    MesEccentricX, MesEccentricY, MesEccentricD,
    MesSyncStatus, MesSyncTime, MesLastError,
    FirstCollectTime, LastCollectTime, ShapingRecordCount, CreatedAt, UpdatedAt
FROM dbo.SnMesProfile
WHERE (@SN IS NULL OR SN = @SN)
  AND (@Start IS NULL OR FirstCollectTime >= @Start)
  AND (@End IS NULL OR FirstCollectTime <= @End)
ORDER BY FirstCollectTime DESC;";

            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var rows = await connection.QueryAsync<SnMesProfile>(
                    new CommandDefinition(
                        sql,
                        new
                        {
                            SN = string.IsNullOrWhiteSpace(snOrNull) ? null : snOrNull.Trim(),
                            Start = start,
                            End = end
                        },
                        cancellationToken: cancellationToken))
                    .ConfigureAwait(false);

                return rows.Select(SnMesProfileQueryRow.FromProfile).ToList();
            }
        }

        public async Task UpdateMesResultAsync(
            string sn,
            string caseSn,
            SnMesProfile values,
            MesSyncStatus status,
            string lastError,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                throw new ArgumentException("SN 不能为空。", nameof(sn));
            }

            const string sql = @"
UPDATE dbo.SnMesProfile
SET CaseSN = @CaseSN,
    TongxinDifference1 = @TongxinDifference1,
    TongxinDifference2 = @TongxinDifference2,
    TongxinDifference3 = @TongxinDifference3,
    TongxinDifference4 = @TongxinDifference4,
    TongxinDifference5 = @TongxinDifference5,
    TongxinDifference6 = @TongxinDifference6,
    TongxinDifference7 = @TongxinDifference7,
    TongxinDifference8 = @TongxinDifference8,
    TongxinDifference9 = @TongxinDifference9,
    TongxinDifference10 = @TongxinDifference10,
    TongxinDifference11 = @TongxinDifference11,
    TongxinDifference12 = @TongxinDifference12,
    MesEccentricX = @MesEccentricX,
    MesEccentricY = @MesEccentricY,
    MesEccentricD = @MesEccentricD,
    MesSyncStatus = @MesSyncStatus,
    MesSyncTime = SYSDATETIME(),
    MesLastError = @MesLastError,
    UpdatedAt = SYSUTCDATETIME()
WHERE SN = @SN;";

            var p = values ?? new SnMesProfile();
            using (var connection = new SqlConnection(_connectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await connection.ExecuteAsync(
                    new CommandDefinition(
                        sql,
                        new
                        {
                            SN = sn.Trim(),
                            CaseSN = caseSn,
                            p.TongxinDifference1,
                            p.TongxinDifference2,
                            p.TongxinDifference3,
                            p.TongxinDifference4,
                            p.TongxinDifference5,
                            p.TongxinDifference6,
                            p.TongxinDifference7,
                            p.TongxinDifference8,
                            p.TongxinDifference9,
                            p.TongxinDifference10,
                            p.TongxinDifference11,
                            p.TongxinDifference12,
                            p.MesEccentricX,
                            p.MesEccentricY,
                            p.MesEccentricD,
                            MesSyncStatus = (byte)status,
                            MesLastError = TruncateError(lastError)
                        },
                        cancellationToken: cancellationToken))
                    .ConfigureAwait(false);
            }
        }

        private static string TruncateError(string error)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                return null;
            }

            return error.Length <= 500 ? error : error.Substring(0, 500);
        }
    }
}
