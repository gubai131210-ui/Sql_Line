using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class MesPlcPointMapperTests
    {
        [Test]
        public void MappingTable_MatchesPlan()
        {
            // MES item -> PLC point
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(1), Is.EqualTo(2));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(2), Is.EqualTo(1));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(3), Is.EqualTo(12));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(4), Is.EqualTo(11));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(5), Is.EqualTo(10));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(6), Is.EqualTo(9));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(7), Is.EqualTo(8));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(8), Is.EqualTo(7));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(9), Is.EqualTo(6));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(10), Is.EqualTo(5));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(11), Is.EqualTo(4));
            Assert.That(MesPlcPointMapper.PlcPointForMesItem(12), Is.EqualTo(3));
        }

        [Test]
        public void ToRadarSlots_PlacesValuesCorrectly()
        {
            var mes = new decimal?[12];
            for (var i = 0; i < 12; i++)
            {
                mes[i] = i + 1; // difference1=1 … difference12=12
            }

            var slots = MesPlcPointMapper.ToRadarSlots(mes);
            // 点1 ← diff2=2, 点2 ← diff1=1, 点3 ← diff12=12, …
            Assert.That(slots[0], Is.EqualTo(2m));
            Assert.That(slots[1], Is.EqualTo(1m));
            Assert.That(slots[2], Is.EqualTo(12m));
            Assert.That(slots[3], Is.EqualTo(11m));
            Assert.That(slots[11], Is.EqualTo(3m));
        }

        [Test]
        public void ToRadarSlots_PreservesNull()
        {
            var mes = new decimal?[12];
            mes[0] = 1.5m;
            var slots = MesPlcPointMapper.ToRadarSlots(mes);
            Assert.That(slots[1], Is.EqualTo(1.5m)); // point2 ← diff1
            Assert.That(slots[0], Is.Null);
        }
    }

    [TestFixture]
    public class EarliestShapingRecordSelectorTests
    {
        [Test]
        public void SelectEarliest_TakesOldestCollectTime()
        {
            var records = new List<ShapingRecord>
            {
                new ShapingRecord { Id = 2, SN = "A", CollectTime = new DateTime(2026, 8, 27, 9, 10, 0) },
                new ShapingRecord { Id = 1, SN = "A", CollectTime = new DateTime(2026, 8, 27, 9, 0, 0) },
                new ShapingRecord { Id = 3, SN = "A", CollectTime = new DateTime(2026, 8, 27, 9, 20, 0) }
            };

            var earliest = EarliestShapingRecordSelector.SelectEarliest(records);
            Assert.That(earliest.Id, Is.EqualTo(1));
            Assert.That(earliest.CollectTime.Hour, Is.EqualTo(9));
            Assert.That(earliest.CollectTime.Minute, Is.EqualTo(0));
        }
    }

    [TestFixture]
    public class RadarBiasAnalyzerTests
    {
        [Test]
        public void Analyze_SameMaxPoint_IsSameDirection()
        {
            var plc = new decimal?[12];
            var mes = new decimal?[12];
            plc[2] = 10m; // point 3
            mes[2] = 2m;
            plc[0] = 1m;
            mes[0] = 0.1m;

            var summary = RadarBiasAnalyzer.Analyze(plc, mes, 0, 10, 0, 2);
            Assert.That(summary.PlcMaxPoint, Is.EqualTo(3));
            Assert.That(summary.MesMaxPoint, Is.EqualTo(3));
            Assert.That(summary.SameDirection, Is.True);
            Assert.That(summary.Text, Does.Contain("同向"));
        }

        [Test]
        public void Analyze_DifferentMaxPoint_IsOpposite()
        {
            var plc = new decimal?[12];
            var mes = new decimal?[12];
            plc[0] = 10m;
            mes[5] = 2m;

            var summary = RadarBiasAnalyzer.Analyze(plc, mes, 0, 10, 0, 2);
            Assert.That(summary.PlcMaxPoint, Is.EqualTo(1));
            Assert.That(summary.MesMaxPoint, Is.EqualTo(6));
            Assert.That(summary.SameDirection, Is.False);
            Assert.That(summary.Text, Does.Contain("异向"));
        }
    }

    [TestFixture]
    public class IncomingEccentricSummaryTests
    {
        [Test]
        public void FormatXyLine_ShowsDeltaWhenBothSidesPresent()
        {
            var text = IncomingEccentricSummary.FormatXyLine(
                -0.5m, 0.866m, 2m,
                -0.48m, 0.85m, 1.96m);
            Assert.That(text, Does.Contain("偏心XY："));
            Assert.That(text, Does.Contain("PLC X="));
            Assert.That(text, Does.Contain("PLC D="));
            Assert.That(text, Does.Contain("MES X="));
            Assert.That(text, Does.Contain("MES D="));
            Assert.That(text, Does.Contain("ΔX="));
            Assert.That(text, Does.Contain("ΔY="));
            Assert.That(text, Does.Contain("ΔD="));
        }

        [Test]
        public void FormatXyLine_MissingMes_ShowsDash()
        {
            var text = IncomingEccentricSummary.FormatXyLine(-0.5m, 0.866m, 2m, null, null, null);
            Assert.That(text, Does.Contain("MES —"));
            Assert.That(text, Does.Not.Contain("ΔX="));
        }

        [Test]
        public void BuildCombinedSummary_IncludesBiasAndXy()
        {
            var bias = new RadarBiasSummary { Text = "偏心摘要：同向" };
            var combined = IncomingEccentricSummary.BuildCombinedSummary(
                bias, -0.5m, 0.866m, 2m, -0.5m, 0.866m, 2m);
            Assert.That(combined, Does.Contain("偏心摘要：同向"));
            Assert.That(combined, Does.Contain("偏心XY："));
            Assert.That(combined, Does.Contain("D="));
        }
    }

    [TestFixture]
    public class SnMesProfileQueryFilterTests
    {
        [Test]
        public async Task QueryAsync_FiltersBySnAndFirstCollectTime()
        {
            var repo = new FakeSnMesQueryRepository();
            await repo.SeedAsync(new SnMesProfile
            {
                SN = "SN-A",
                FirstCollectTime = new DateTime(2026, 8, 27, 8, 0, 0),
                TongxinDifference1 = 1.1m
            });
            await repo.SeedAsync(new SnMesProfile
            {
                SN = "SN-B",
                FirstCollectTime = new DateTime(2026, 8, 27, 10, 0, 0),
                TongxinDifference1 = 2.2m
            });
            await repo.SeedAsync(new SnMesProfile
            {
                SN = "SN-A",
                FirstCollectTime = new DateTime(2026, 8, 27, 12, 0, 0),
                TongxinDifference1 = 3.3m
            });

            // Fake only stores one row per SN — last seed wins for SN-A at 12:00
            var bySn = await repo.QueryAsync("SN-A", null, null, CancellationToken.None);
            Assert.That(bySn.Count, Is.EqualTo(1));
            Assert.That(bySn[0].TongxinDifference1, Is.EqualTo(3.3m));

            var byTime = await repo.QueryAsync(
                null,
                new DateTime(2026, 8, 27, 9, 0, 0),
                new DateTime(2026, 8, 27, 11, 0, 0),
                CancellationToken.None);
            Assert.That(byTime.Count, Is.EqualTo(1));
            Assert.That(byTime[0].SN, Is.EqualTo("SN-B"));
        }

        private sealed class FakeSnMesQueryRepository : Infrastructure.Persistence.ISnMesProfileRepository
        {
            private readonly Dictionary<string, SnMesProfile> _store =
                new Dictionary<string, SnMesProfile>(StringComparer.OrdinalIgnoreCase);

            public Task SeedAsync(SnMesProfile profile)
            {
                _store[profile.SN] = profile;
                return Task.CompletedTask;
            }

            public Task<bool> EnsureExistsAsync(string sn, DateTime collectTime, CancellationToken cancellationToken)
            {
                throw new NotImplementedException();
            }

            public Task<SnMesProfile> GetBySnAsync(string sn, CancellationToken cancellationToken)
            {
                _store.TryGetValue(sn, out var p);
                return Task.FromResult(p);
            }

            public Task UpdateMesResultAsync(
                string sn,
                string caseSn,
                SnMesProfile values,
                MesSyncStatus status,
                string lastError,
                CancellationToken cancellationToken)
            {
                throw new NotImplementedException();
            }

            public Task<IReadOnlyList<SnMesProfileQueryRow>> QueryAsync(
                string snOrNull,
                DateTime? start,
                DateTime? end,
                CancellationToken cancellationToken)
            {
                var q = _store.Values.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(snOrNull))
                {
                    q = q.Where(x => string.Equals(x.SN, snOrNull.Trim(), StringComparison.OrdinalIgnoreCase));
                }

                if (start.HasValue)
                {
                    q = q.Where(x => x.FirstCollectTime >= start.Value);
                }

                if (end.HasValue)
                {
                    q = q.Where(x => x.FirstCollectTime <= end.Value);
                }

                var list = q.OrderByDescending(x => x.FirstCollectTime)
                    .Select(SnMesProfileQueryRow.FromProfile)
                    .ToList();
                return Task.FromResult((IReadOnlyList<SnMesProfileQueryRow>)list);
            }
        }
    }
}
