using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OfficeOpenXml;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class ExportRowMapperTests
    {
        [Test]
        public void FromRecord_MapsAllColumnsInOrder()
        {
            var pts = Enumerable.Range(1, 12).Select(i => (decimal)(i * 0.1)).ToArray();
            var record = new ShapingRecord
            {
                SN = "SN-1",
                CollectTime = new DateTime(2026, 8, 26, 10, 0, 0, 123),
                MeasureIndex = 2,
                CorrectionCount = 1,
                CorrectionValue = 30,
                CorrectionRatio = 0.5m,
                Torque = 100,
                MaxEccentricPos = 5,
                MaxEccentricVal = 0.12m,
                EccentricX = -0.50000000m,
                EccentricY = 0.86602540m,
                EccentricD = 2.00000000m,
                Points = pts
            };

            var row = ExportRowMapper.FromRecord(record);
            Assert.That(row.SN, Is.EqualTo("SN-1"));
            Assert.That(row.CollectTime, Is.EqualTo(record.CollectTime));
            Assert.That(row.MeasureIndex, Is.EqualTo(2));
            Assert.That(row.CorrectionCount, Is.EqualTo(1));
            Assert.That(row.CorrectionValue, Is.EqualTo(30));
            Assert.That(row.CorrectionRatio, Is.EqualTo(0.5m));
            Assert.That(row.Torque, Is.EqualTo(100));
            Assert.That(row.MaxEccentricPos, Is.EqualTo(5));
            Assert.That(row.MaxEccentricVal, Is.EqualTo(0.12m));
            Assert.That(row.EccentricX, Is.EqualTo(-0.50000000m));
            Assert.That(row.EccentricY, Is.EqualTo(0.86602540m));
            Assert.That(row.EccentricD, Is.EqualTo(2.00000000m));
            Assert.That(row.Point1, Is.EqualTo(0.1m));
            Assert.That(row.Point12, Is.EqualTo(1.2m));
            Assert.That(ExportRowMapper.ColumnHeaders, Has.Length.EqualTo(24));
            Assert.That(ExportRowMapper.ColumnHeaders[0], Is.EqualTo("SN"));
            Assert.That(ExportRowMapper.ColumnHeaders[1], Is.EqualTo("采集时间"));
            Assert.That(ExportRowMapper.ColumnHeaders[9], Is.EqualTo("偏心X"));
            Assert.That(ExportRowMapper.ColumnHeaders[10], Is.EqualTo("偏心Y"));
            Assert.That(ExportRowMapper.ColumnHeaders[11], Is.EqualTo("偏心D"));
            Assert.That(ExportRowMapper.ColumnHeaders[23], Is.EqualTo("点12"));
        }
    }

    [TestFixture]
    public class ExportQueryCriteriaTests
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        private const string Format = "yyyy-MM-dd HH:mm:ss";

        [Test]
        public void BothEmpty_Fails()
        {
            var ok = ExportQueryCriteria.TryResolve("", "", "", Culture, Format,
                out _, out _, out _, out var error);
            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("至少"));
        }

        [Test]
        public void SnOnly_Succeeds()
        {
            var ok = ExportQueryCriteria.TryResolve("ABC", "", "", Culture, Format,
                out var sn, out var start, out var end, out _);
            Assert.That(ok, Is.True);
            Assert.That(sn, Is.EqualTo("ABC"));
            Assert.That(start, Is.Null);
            Assert.That(end, Is.Null);
        }

        [Test]
        public void TimeOnly_Succeeds()
        {
            var ok = ExportQueryCriteria.TryResolve(
                "",
                "2026-08-01 00:00:00",
                "2026-08-26 23:59:59",
                Culture,
                Format,
                out var sn,
                out var start,
                out var end,
                out _);
            Assert.That(ok, Is.True);
            Assert.That(sn, Is.Null);
            Assert.That(start, Is.EqualTo(new DateTime(2026, 8, 1)));
            Assert.That(end, Is.EqualTo(new DateTime(2026, 8, 26, 23, 59, 59)));
        }

        [Test]
        public void SnAndTime_Succeeds()
        {
            var ok = ExportQueryCriteria.TryResolve(
                "SN9",
                "2026-08-01 00:00:00",
                "2026-08-02 00:00:00",
                Culture,
                Format,
                out var sn,
                out var start,
                out var end,
                out _);
            Assert.That(ok, Is.True);
            Assert.That(sn, Is.EqualTo("SN9"));
            Assert.That(start.HasValue && end.HasValue, Is.True);
        }

        [Test]
        public void OnlyStartFilled_Fails()
        {
            var ok = ExportQueryCriteria.TryResolve("SN", "2026-08-01 00:00:00", "", Culture, Format,
                out _, out _, out _, out var error);
            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("同时"));
        }
    }

    [TestFixture]
    public class ExcelExportServiceTests
    {
        [Test]
        public void Export_WritesHeadersAndFirstRow()
        {
            var row = new ExportRecordRow
            {
                SN = "SN-X",
                CollectTime = new DateTime(2026, 8, 26, 9, 30, 0, 456),
                MeasureIndex = 1,
                CorrectionCount = 0,
                CorrectionValue = 10,
                CorrectionRatio = 0.25m,
                Torque = 50,
                MaxEccentricPos = 3,
                MaxEccentricVal = 0.01m,
                EccentricX = -0.50000000m,
                EccentricY = 0.86602540m,
                EccentricD = 2.00000000m,
                Point1 = 0.11m,
                Point12 = 0.22m
            };

            var path = Path.Combine(Path.GetTempPath(), "Sql_Line_Export_" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                new ExcelExportService().Export(new[] { row }, path);
                using (var package = new ExcelPackage(new FileInfo(path)))
                {
                    var sheet = package.Workbook.Worksheets[1];
                    Assert.That(sheet.Cells[1, 1].Text, Is.EqualTo("SN"));
                    Assert.That(sheet.Cells[1, 2].Text, Is.EqualTo("采集时间"));
                    Assert.That(sheet.Cells[1, 10].Text, Is.EqualTo("偏心X"));
                    Assert.That(sheet.Cells[1, 12].Text, Is.EqualTo("偏心D"));
                    Assert.That(sheet.Cells[1, 24].Text, Is.EqualTo("点12"));
                    Assert.That(sheet.Cells[2, 1].Text, Is.EqualTo("SN-X"));
                    Assert.That(sheet.Cells[2, 2].Text, Is.EqualTo("2026-08-26 09:30:00.456"));
                    Assert.That(sheet.Cells[2, 10].Text, Is.EqualTo("-0.50000000"));
                    Assert.That(sheet.Cells[2, 11].Text, Is.EqualTo("0.86602540"));
                    Assert.That(sheet.Cells[2, 12].Text, Is.EqualTo("2.00000000"));
                    Assert.That(Convert.ToDecimal(sheet.Cells[2, 13].Value), Is.EqualTo(0.11m));
                    Assert.That(Convert.ToDecimal(sheet.Cells[2, 24].Value), Is.EqualTo(0.22m));
                }
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    [TestFixture]
    public class QueryForExportContractTests
    {
        [Test]
        public void Repository_RejectsBothEmpty()
        {
            var repo = new ShapingRecordRepository(new AppOptions
            {
                ConnectionString = "Server=.;Database=x;Trusted_Connection=True;"
            });
            Assert.ThrowsAsync<ArgumentException>(async () =>
                await repo.QueryForExportAsync(null, null, null, default));
        }
    }
}
