using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Modbus.Device;
using Sql_Line.Models;

namespace Sql_Line.Infrastructure.Plc
{
    /// <summary>
    /// 参考 KX_LINK：SemaphoreSlim 串行化 IO，保持长连接，断线再连。
    /// </summary>
    public sealed class ModbusPlcClient : IPlcClient
    {
        private readonly AppOptions _options;
        private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);
        private TcpClient _tcpClient;
        private IModbusMaster _master;
        private int _disposed;

        public ModbusPlcClient(AppOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public bool IsConnected =>
            _tcpClient != null &&
            _tcpClient.Connected &&
            _master != null;

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsConnected)
                {
                    return;
                }

                DisposeMasterUnsafe();

                var client = new TcpClient();
                var connectTask = client.ConnectAsync(_options.Ip, _options.Port);
                var completed = await Task.WhenAny(connectTask, Task.Delay(_options.ConnectionTimeoutMs, cancellationToken))
                    .ConfigureAwait(false);
                if (completed != connectTask || !client.Connected)
                {
                    try { client.Close(); } catch { /* ignore */ }
                    throw new TimeoutException("PLC 连接超时: " + _options.Ip + ":" + _options.Port);
                }

                await connectTask.ConfigureAwait(false);
                var master = ModbusIpMaster.CreateIp(client);
                master.Transport.Retries = 0;
                master.Transport.ReadTimeout = 1500;
                master.Transport.WriteTimeout = 1500;
                _tcpClient = client;
                _master = master;
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DisposeMasterUnsafe();
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task<ushort[]> ReadHoldingRegistersAsync(byte slaveAddress, ushort startAddress, ushort count, CancellationToken cancellationToken)
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                return await Task.Run(() => _master.ReadHoldingRegisters(slaveAddress, startAddress, count), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task WriteSingleRegisterAsync(byte slaveAddress, ushort address, ushort value, CancellationToken cancellationToken)
        {
            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                await Task.Run(() => _master.WriteSingleRegister(slaveAddress, address, value), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private void EnsureConnected()
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("PLC 未连接");
            }
        }

        private void DisposeMasterUnsafe()
        {
            try { _master?.Dispose(); } catch { /* ignore */ }
            _master = null;
            try { _tcpClient?.Close(); } catch { /* ignore */ }
            try { _tcpClient?.Dispose(); } catch { /* ignore */ }
            _tcpClient = null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            try
            {
                _ioLock.Wait(2000);
                DisposeMasterUnsafe();
            }
            catch
            {
                // ignore
            }
            finally
            {
                try { _ioLock.Release(); } catch { /* ignore */ }
                _ioLock.Dispose();
            }
        }
    }
}
