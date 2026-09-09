using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;

namespace Sql_Line.Services
{
    /// <summary>
    /// PLC 入库后：新 SN 异步拉 MES；已存在 SN 仅更新计数，不重复请求 MES。
    /// </summary>
    public sealed class MesSyncCoordinator : IMesSyncCoordinator
    {
        private readonly ISnMesProfileRepository _repository;
        private readonly MesTongxinDifferenceService _mesService;
        private readonly IAppLogger _logger;
        private readonly ConcurrentDictionary<string, byte> _syncInFlight =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public MesSyncCoordinator(
            ISnMesProfileRepository repository,
            MesTongxinDifferenceService mesService,
            IAppLogger logger)
        {
            _repository = repository;
            _mesService = mesService;
            _logger = logger;
        }

        public void OnShapingRecordInserted(ShapingRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.SN))
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var needsSync = await _repository
                        .EnsureExistsAsync(record.SN.Trim(), record.CollectTime, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (needsSync)
                    {
                        await SyncAsync(record.SN.Trim(), CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "MES 同步调度失败 SN=" + record.SN);
                }
            });
        }

        public async Task SyncAsync(string sn, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                return;
            }

            var key = sn.Trim();
            if (!_syncInFlight.TryAdd(key, 0))
            {
                return;
            }

            try
            {
                var existing = await _repository.GetBySnAsync(key, cancellationToken).ConfigureAwait(false);
                if (existing != null && existing.MesSyncStatus == MesSyncStatus.Success)
                {
                    return;
                }

                _logger.Info("MES 同步开始 SN=" + key);
                var fetched = await _mesService.FetchForPlcSnAsync(key, cancellationToken).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(fetched.ErrorMessage) && string.IsNullOrWhiteSpace(fetched.CaseSN))
                {
                    await _repository.UpdateMesResultAsync(
                        key,
                        null,
                        null,
                        MesSyncStatus.Failed,
                        fetched.ErrorMessage,
                        cancellationToken).ConfigureAwait(false);
                    _logger.Warn("MES 同步失败 SN=" + key + " " + fetched.ErrorMessage);
                    return;
                }

                var profile = new SnMesProfile { SN = key, CaseSN = fetched.CaseSN };
                for (var i = 1; i <= 12; i++)
                {
                    profile.SetTongxinDifference(i, fetched.Values[i - 1]);
                }

                var error = fetched.ErrorMessage;
                if (fetched.Status != MesSyncStatus.Success && string.IsNullOrWhiteSpace(error))
                {
                    error = "部分点位 MES 查询失败 (" + fetched.OkCount + "/12)";
                }

                if (fetched.Status == MesSyncStatus.Success)
                {
                    EccentricityXyCalculator.TryComputeMesFromRaw(
                        profile.TongxinDifferences,
                        out var mesX,
                        out var mesY,
                        out var mesD);
                    profile.MesEccentricX = mesX;
                    profile.MesEccentricY = mesY;
                    profile.MesEccentricD = mesD;
                }
                else
                {
                    profile.MesEccentricX = null;
                    profile.MesEccentricY = null;
                    profile.MesEccentricD = null;
                }

                await _repository.UpdateMesResultAsync(
                    key,
                    profile.CaseSN,
                    profile,
                    fetched.Status,
                    error,
                    cancellationToken).ConfigureAwait(false);

                _logger.Info("MES 同步完成 SN=" + key + " 状态=" + fetched.Status + " OK=" + fetched.OkCount + "/12");
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "MES 同步异常 SN=" + key);
                try
                {
                    await _repository.UpdateMesResultAsync(
                        key,
                        null,
                        null,
                        MesSyncStatus.Failed,
                        ex.Message,
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // ignore secondary failure
                }
            }
            finally
            {
                _syncInFlight.TryRemove(key, out _);
            }
        }

        /// <summary>供后续 UI 手动重试。</summary>
        public Task TryEnqueueRetryAsync(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                return Task.CompletedTask;
            }

            return Task.Run(() => SyncAsync(sn.Trim(), CancellationToken.None));
        }
    }
}
