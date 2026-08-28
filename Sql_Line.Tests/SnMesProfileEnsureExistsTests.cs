using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class SnMesProfileEnsureExistsTests
    {
        [Test]
        public async Task EnsureExists_OnlyFirstInsert_ReturnsTrue()
        {
            var repo = new InMemorySnMesProfileRepository();
            var t = new DateTime(2026, 8, 27, 10, 0, 0);

            Assert.That(await repo.EnsureExistsAsync("SN-A", t, CancellationToken.None), Is.True);
            Assert.That(await repo.EnsureExistsAsync("SN-A", t.AddMinutes(1), CancellationToken.None), Is.False);
            Assert.That(await repo.EnsureExistsAsync("SN-B", t, CancellationToken.None), Is.True);

            var profile = await repo.GetBySnAsync("SN-A", CancellationToken.None);
            Assert.That(profile.ShapingRecordCount, Is.EqualTo(2));
            Assert.That(profile.MesSyncStatus, Is.EqualTo(MesSyncStatus.Pending));
        }

        private sealed class InMemorySnMesProfileRepository : ISnMesProfileRepository
        {
            private readonly System.Collections.Generic.Dictionary<string, SnMesProfile> _store =
                new System.Collections.Generic.Dictionary<string, SnMesProfile>(StringComparer.OrdinalIgnoreCase);

            public Task<bool> EnsureExistsAsync(string sn, DateTime collectTime, CancellationToken cancellationToken)
            {
                var key = sn.Trim();
                if (!_store.TryGetValue(key, out var existing))
                {
                    _store[key] = new SnMesProfile
                    {
                        SN = key,
                        FirstCollectTime = collectTime,
                        LastCollectTime = collectTime,
                        ShapingRecordCount = 1,
                        MesSyncStatus = MesSyncStatus.Pending,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    return Task.FromResult(true);
                }

                existing.LastCollectTime = collectTime;
                existing.ShapingRecordCount++;
                existing.UpdatedAt = DateTime.UtcNow;
                return Task.FromResult(false);
            }

            public Task<SnMesProfile> GetBySnAsync(string sn, CancellationToken cancellationToken)
            {
                _store.TryGetValue(sn.Trim(), out var profile);
                return Task.FromResult(profile);
            }

            public Task<IReadOnlyList<SnMesProfileQueryRow>> QueryAsync(
                string snOrNull,
                DateTime? start,
                DateTime? end,
                CancellationToken cancellationToken)
            {
                return Task.FromResult((IReadOnlyList<SnMesProfileQueryRow>)Array.Empty<SnMesProfileQueryRow>());
            }

            public Task UpdateMesResultAsync(
                string sn,
                string caseSn,
                SnMesProfile values,
                MesSyncStatus status,
                string lastError,
                CancellationToken cancellationToken)
            {
                if (!_store.TryGetValue(sn.Trim(), out var existing))
                {
                    return Task.CompletedTask;
                }

                existing.CaseSN = caseSn;
                existing.MesSyncStatus = status;
                existing.MesLastError = lastError;
                existing.MesSyncTime = DateTime.Now;
                if (values != null)
                {
                    for (var i = 1; i <= 12; i++)
                    {
                        existing.SetTongxinDifference(i, values.TongxinDifferences[i - 1]);
                    }
                }

                return Task.CompletedTask;
            }
        }
    }
}
