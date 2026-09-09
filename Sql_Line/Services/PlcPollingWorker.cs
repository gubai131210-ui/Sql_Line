using System;
using System.Threading;
using System.Threading.Tasks;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Infrastructure.Plc;
using Sql_Line.Models;

namespace Sql_Line.Services
{
    public sealed class CollectedEventArgs : EventArgs
    {
        public CollectedEventArgs(ShapingRecord record)
        {
            Record = record;
        }

        public ShapingRecord Record { get; }
    }

    public sealed class ConnectionStateChangedEventArgs : EventArgs
    {
        public ConnectionStateChangedEventArgs(bool isConnected)
        {
            IsConnected = isConnected;
        }

        public bool IsConnected { get; }
    }

    /// <summary>
    /// 独立采集线程：与 UI/图表线程隔离。写回触发位失败则不入库，防止重复。
    /// </summary>
    public sealed class PlcPollingWorker : IDisposable
    {
        private readonly AppOptions _options;
        private readonly IPlcClient _plc;
        private readonly IShapingRecordRepository _repository;
        private readonly IMesSyncCoordinator _mesSyncCoordinator;
        private readonly IAppLogger _logger;
        private CancellationTokenSource _cts;
        private Task _loopTask;
        private int _started;

        public PlcPollingWorker(
            AppOptions options,
            IPlcClient plc,
            IShapingRecordRepository repository,
            IMesSyncCoordinator mesSyncCoordinator,
            IAppLogger logger)
        {
            _options = options;
            _plc = plc;
            _repository = repository;
            _mesSyncCoordinator = mesSyncCoordinator;
            _logger = logger;
        }

        public event EventHandler<CollectedEventArgs> RecordCollected;
        public event EventHandler<ConnectionStateChangedEventArgs> ConnectionStateChanged;

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunAsync(_cts.Token));
        }

        public async Task StopAsync()
        {
            if (_cts == null)
            {
                return;
            }

            try { _cts.Cancel(); } catch { /* ignore */ }
            if (_loopTask != null)
            {
                try { await _loopTask.ConfigureAwait(false); } catch { /* ignore */ }
            }

            try { await _plc.DisconnectAsync().ConfigureAwait(false); } catch { /* ignore */ }
            RaiseConnection(false);
        }

        private async Task RunAsync(CancellationToken token)
        {
            _logger.Info("PLC 采集线程已启动");
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!_plc.IsConnected)
                    {
                        RaiseConnection(false);
                        await _plc.ConnectAsync(token).ConfigureAwait(false);
                        RaiseConnection(true);
                        _logger.Info("PLC 已连接 " + _options.Ip + ":" + _options.Port);
                    }

                    await Task.Delay(_options.PollDelayMs, token).ConfigureAwait(false);

                    var triggerRegs = await _plc.ReadHoldingRegistersAsync(
                        _options.SlaveAddress, _options.RegTriggerFlag, 1, token).ConfigureAwait(false);
                    if (triggerRegs == null || triggerRegs.Length < 1 || triggerRegs[0] != 1)
                    {
                        continue;
                    }

                    var record = await ReadOneShotAsync(token).ConfigureAwait(false);

                    try
                    {
                        await _plc.WriteSingleRegisterAsync(
                            _options.SlaveAddress, _options.RegTriggerFlag, 0, token).ConfigureAwait(false);
                    }
                    catch (Exception writeEx)
                    {
                        _logger.Error(writeEx, "触发位写回 0 失败，跳过入库以防重复");
                        RaiseConnection(_plc.IsConnected);
                        continue;
                    }

                    try
                    {
                        record.Id = await _repository.InsertAsync(record, token).ConfigureAwait(false);
                        _logger.Info("入库成功 SN=" + record.SN + " 修正次数=" + record.CorrectionCount);
                        _mesSyncCoordinator.OnShapingRecordInserted(record);
                        RecordCollected?.Invoke(this, new CollectedEventArgs(record));
                    }
                    catch (Exception dbEx)
                    {
                        _logger.Error(dbEx, "数据库写入失败 SN=" + record.SN);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "采集循环异常，准备重连");
                    RaiseConnection(false);
                    try { await _plc.DisconnectAsync(CancellationToken.None).ConfigureAwait(false); } catch { /* ignore */ }
                    try { await Task.Delay(_options.ReconnectDelayMs, token).ConfigureAwait(false); } catch { /* ignore */ }
                }
            }

            _logger.Info("PLC 采集线程已停止");
        }

        private async Task<ShapingRecord> ReadOneShotAsync(CancellationToken token)
        {
            var slave = _options.SlaveAddress;
            var snRegs = await _plc.ReadHoldingRegistersAsync(slave, _options.RegSn, _options.SnRegisterLength, token)
                .ConfigureAwait(false);
            var sn = ModbusDataConverter.ToUtf8String(snRegs);

            var correctionCountRegs = await _plc.ReadHoldingRegistersAsync(slave, _options.RegCorrectionCount, 1, token)
                .ConfigureAwait(false);
            var correctionCount = correctionCountRegs[0];

            var correctionValue = await ReadDintAsync(slave, _options.RegCorrectionValue, token).ConfigureAwait(false);
            var correctionRatioRaw = await ReadDintAsync(slave, _options.RegCorrectionRatio, token).ConfigureAwait(false);
            var torque = await ReadDintAsync(slave, _options.RegTorque, token).ConfigureAwait(false);
            var maxEccentricValRaw = await ReadDintAsync(slave, _options.RegMaxEccentricVal, token).ConfigureAwait(false);
            var maxPosRegs = await _plc.ReadHoldingRegistersAsync(slave, _options.RegMaxEccentricPos, 1, token)
                .ConfigureAwait(false);

            var points = new decimal[12];
            for (ushort i = 0; i < 12; i++)
            {
                var address = (ushort)(_options.RegFirstPoint + (2 * i));
                var raw = await ReadDintAsync(slave, address, token).ConfigureAwait(false);
                points[i] = PlcMeasurePointCodec.FromRawDint(raw);
            }

            var maxEccentricPos = maxPosRegs[0];
            LogRawValues(
                sn,
                correctionCount,
                correctionValue,
                correctionRatioRaw,
                torque,
                maxEccentricValRaw,
                maxEccentricPos,
                points);

            decimal? eccentricX = null;
            decimal? eccentricY = null;
            decimal? eccentricD = null;
            EccentricityXyCalculator.TryComputeDecimal(points, out eccentricX, out eccentricY, out eccentricD);

            return new ShapingRecord
            {
                SN = sn,
                MeasureIndex = correctionCount + 1,
                CorrectionCount = correctionCount,
                CorrectionValue = correctionValue,
                CorrectionRatio = Math.Round(correctionRatioRaw * 0.01m, 4),
                Torque = torque,
                MaxEccentricPos = maxEccentricPos,
                MaxEccentricVal = Math.Round(maxEccentricValRaw * 0.01m, 4),
                EccentricX = eccentricX,
                EccentricY = eccentricY,
                EccentricD = eccentricD,
                CollectTime = DateTime.Now,
                Points = points
            };
        }

        // 记录原始寄存器，便于与旧程序 Excel 对照；最大偏心位置为 WORD 不÷100（与旧程序一致）
        private void LogRawValues(
            string sn,
            ushort correctionCount,
            int correctionValue,
            int correctionRatioRaw,
            int torque,
            int maxEccentricValRaw,
            ushort maxEccentricPos,
            decimal[] points)
        {
            _logger.Info(
                "采集原始值 SN=" + sn
                + " 修正次数=" + correctionCount
                + " 修正值(raw)=" + correctionValue
                + " 修正比例(raw)=" + correctionRatioRaw + "→" + Math.Round(correctionRatioRaw * 0.01m, 4)
                + " 扭矩(raw)=" + torque
                + " 最大偏心值(raw)=" + maxEccentricValRaw + "→" + Math.Round(maxEccentricValRaw * 0.01m, 4)
                + " 最大偏心位置(WORD raw,不除100)=" + maxEccentricPos
                + " 点1(|raw|÷100)=" + points[0]);
        }

        private async Task<int> ReadDintAsync(byte slave, ushort address, CancellationToken token)
        {
            var regs = await _plc.ReadHoldingRegistersAsync(slave, address, 2, token).ConfigureAwait(false);
            return ModbusDataConverter.ToInt32LittleWordFirst(regs[0], regs[1]);
        }

        private void RaiseConnection(bool connected)
        {
            ConnectionStateChanged?.Invoke(this, new ConnectionStateChangedEventArgs(connected));
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            _cts?.Dispose();
            _plc.Dispose();
        }
    }
}
