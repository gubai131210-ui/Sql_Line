using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Infrastructure.Plc;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class PlcHandshakeSkipInsertTests
    {
        [Test]
        public async Task WriteTriggerZeroFails_DoesNotInsert()
        {
            var options = new AppOptions
            {
                Ip = "127.0.0.1",
                Port = 502,
                PollDelayMs = 20,
                ReconnectDelayMs = 20,
                RegTriggerFlag = 1,
                RegSn = 10,
                SnRegisterLength = 2,
                RegCorrectionCount = 20,
                RegCorrectionValue = 30,
                RegCorrectionRatio = 40,
                RegTorque = 50,
                RegMaxEccentricVal = 60,
                RegMaxEccentricPos = 70,
                RegFirstPoint = 100,
                ConnectionString = "Server=(local);Database=Dummy;"
            };

            var plc = new FakePlcClient();
            var repo = new FakeRepository();
            var logger = new FakeLogger();
            var mesSync = new NoOpMesSyncCoordinator();
            var worker = new PlcPollingWorker(options, plc, repo, mesSync, logger);

            worker.Start();
            await Task.Delay(400).ConfigureAwait(false);
            await worker.StopAsync().ConfigureAwait(false);
            worker.Dispose();

            Assert.That(plc.WriteAttempts, Is.GreaterThan(0));
            Assert.That(repo.InsertCount, Is.EqualTo(0));
        }

        private sealed class FakePlcClient : IPlcClient
        {
            public bool IsConnected => true;
            public int WriteAttempts { get; private set; }

            public Task ConnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task<ushort[]> ReadHoldingRegistersAsync(byte slaveAddress, ushort startAddress, ushort count, CancellationToken cancellationToken)
            {
                if (startAddress == 1 && count == 1)
                {
                    return Task.FromResult(new ushort[] { 1 });
                }

                var data = new ushort[count];
                if (count >= 2)
                {
                    data[0] = 1;
                    data[1] = 0;
                }
                else if (count == 1)
                {
                    data[0] = 1;
                }

                return Task.FromResult(data);
            }

            public Task WriteSingleRegisterAsync(byte slaveAddress, ushort address, ushort value, CancellationToken cancellationToken)
            {
                WriteAttempts++;
                throw new InvalidOperationException("simulated write failure");
            }

            public void Dispose()
            {
            }
        }

        private sealed class FakeRepository : IShapingRecordRepository
        {
            public int InsertCount { get; private set; }

            public Task<long> InsertAsync(ShapingRecord record, CancellationToken cancellationToken)
            {
                InsertCount++;
                return Task.FromResult(1L);
            }

            public Task<IReadOnlyList<ShapingRecord>> QueryBySnAsync(string sn, CancellationToken cancellationToken)
            {
                return Task.FromResult((IReadOnlyList<ShapingRecord>)Array.Empty<ShapingRecord>());
            }

            public Task<IReadOnlyList<ShapingRecord>> QueryByTimeRangeAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
            {
                return Task.FromResult((IReadOnlyList<ShapingRecord>)Array.Empty<ShapingRecord>());
            }

            public Task<IReadOnlyList<ShapingRecord>> QueryForExportAsync(
                string snOrNull,
                DateTime? start,
                DateTime? end,
                CancellationToken cancellationToken)
            {
                return Task.FromResult((IReadOnlyList<ShapingRecord>)Array.Empty<ShapingRecord>());
            }

            public Task<IReadOnlyList<RecentSnItem>> QueryLatestDistinctSnAsync(int take, CancellationToken cancellationToken)
            {
                return Task.FromResult((IReadOnlyList<RecentSnItem>)Array.Empty<RecentSnItem>());
            }

            public Task<double> QueryAverageMaxCorrectionCountAsync(
                DateTime start,
                DateTime end,
                CancellationToken cancellationToken,
                SnFactoryFilter? factoryFilter = null)
            {
                return Task.FromResult(0d);
            }

            public Task<IReadOnlyList<SnFinalSummary>> QuerySnFinalSummariesAsync(
                DateTime start,
                DateTime end,
                CancellationToken cancellationToken,
                SnFactoryFilter? factoryFilter = null)
            {
                return Task.FromResult((IReadOnlyList<SnFinalSummary>)Array.Empty<SnFinalSummary>());
            }

            public Task<IReadOnlyList<PushEventAnalysisRow>> QueryPushEventsForAnalysisAsync(
                DateTime start,
                DateTime end,
                CancellationToken cancellationToken,
                SnFactoryFilter? factoryFilter = null)
            {
                return Task.FromResult((IReadOnlyList<PushEventAnalysisRow>)Array.Empty<PushEventAnalysisRow>());
            }

            public Task<int> BackfillPushAnalyticsAsync(
                string snOrNull,
                IProgress<(int Done, int Total, string CurrentSn)> progress,
                CancellationToken cancellationToken)
            {
                progress?.Report((0, 0, string.Empty));
                return Task.FromResult(0);
            }
        }

        private sealed class FakeLogger : IAppLogger
        {
            public event Action<LogEntry> EntryReceived;
            public void Info(string message) { }
            public void Warn(string message) { }
            public void Error(string message) { }
            public void Error(Exception ex, string message) { }
        }

        private sealed class NoOpMesSyncCoordinator : IMesSyncCoordinator
        {
            public void OnShapingRecordInserted(ShapingRecord record)
            {
            }
        }
    }
}
