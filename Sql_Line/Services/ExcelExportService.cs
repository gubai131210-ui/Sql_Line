using System;
using System.Collections.Generic;
using System.IO;
using OfficeOpenXml;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Services
{
    public sealed class ExcelExportService
    {
        private const string CollectTimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

        public void Export(IReadOnlyList<ExportRecordRow> rows, string filePath)
        {
            if (rows == null)
            {
                throw new ArgumentNullException(nameof(rows));
            }

            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));
            }

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var package = new ExcelPackage())
            {
                var sheet = package.Workbook.Worksheets.Add("整形数据");
                var headers = ExportRowMapper.ColumnHeaders;
                for (var c = 0; c < headers.Length; c++)
                {
                    sheet.Cells[1, c + 1].Value = headers[c];
                }

                sheet.View.FreezePanes(2, 1);

                for (var i = 0; i < rows.Count; i++)
                {
                    WriteRow(sheet, i + 2, rows[i]);
                }

                if (rows.Count > 0)
                {
                    sheet.Cells[1, 1, rows.Count + 1, headers.Length].AutoFitColumns();
                }
                else
                {
                    sheet.Cells[1, 1, 1, headers.Length].AutoFitColumns();
                }

                package.SaveAs(new FileInfo(filePath));
            }
        }

        public void ExportIncomingMes(IReadOnlyList<SnMesProfileQueryRow> rows, string filePath)
        {
            if (rows == null)
            {
                throw new ArgumentNullException(nameof(rows));
            }

            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));
            }

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var headers = new[]
            {
                "SN", "CaseSN", "首次采集时间", "最近采集时间", "MES同步状态", "MES同步时间", "MES错误",
                "tongxin difference1", "tongxin difference2", "tongxin difference3", "tongxin difference4",
                "tongxin difference5", "tongxin difference6", "tongxin difference7", "tongxin difference8",
                "tongxin difference9", "tongxin difference10", "tongxin difference11", "tongxin difference12",
                "MesEccentricX", "MesEccentricY", "MesEccentricD"
            };

            using (var package = new ExcelPackage())
            {
                var sheet = package.Workbook.Worksheets.Add("入料同心差");
                for (var c = 0; c < headers.Length; c++)
                {
                    sheet.Cells[1, c + 1].Value = headers[c];
                }

                sheet.View.FreezePanes(2, 1);

                for (var i = 0; i < rows.Count; i++)
                {
                    var item = rows[i];
                    var row = i + 2;
                    sheet.Cells[row, 1].Value = item.SN;
                    sheet.Cells[row, 2].Value = item.CaseSN;
                    sheet.Cells[row, 3].Value = item.FirstCollectTime.ToString(CollectTimeFormat);
                    sheet.Cells[row, 4].Value = item.LastCollectTime.ToString(CollectTimeFormat);
                    sheet.Cells[row, 5].Value = item.MesSyncStatusText;
                    sheet.Cells[row, 6].Value = item.MesSyncTime?.ToString(CollectTimeFormat);
                    sheet.Cells[row, 7].Value = item.MesLastError;
                    sheet.Cells[row, 8].Value = item.TongxinDifference1;
                    sheet.Cells[row, 9].Value = item.TongxinDifference2;
                    sheet.Cells[row, 10].Value = item.TongxinDifference3;
                    sheet.Cells[row, 11].Value = item.TongxinDifference4;
                    sheet.Cells[row, 12].Value = item.TongxinDifference5;
                    sheet.Cells[row, 13].Value = item.TongxinDifference6;
                    sheet.Cells[row, 14].Value = item.TongxinDifference7;
                    sheet.Cells[row, 15].Value = item.TongxinDifference8;
                    sheet.Cells[row, 16].Value = item.TongxinDifference9;
                    sheet.Cells[row, 17].Value = item.TongxinDifference10;
                    sheet.Cells[row, 18].Value = item.TongxinDifference11;
                    sheet.Cells[row, 19].Value = item.TongxinDifference12;
                    sheet.Cells[row, 20].Value = EccentricityXyCalculator.FormatExport(item.MesEccentricX);
                    sheet.Cells[row, 21].Value = EccentricityXyCalculator.FormatExport(item.MesEccentricY);
                    sheet.Cells[row, 22].Value = EccentricityXyCalculator.FormatExport(item.MesEccentricD);
                }

                if (rows.Count > 0)
                {
                    sheet.Cells[1, 1, rows.Count + 1, headers.Length].AutoFitColumns();
                }
                else
                {
                    sheet.Cells[1, 1, 1, headers.Length].AutoFitColumns();
                }

                package.SaveAs(new FileInfo(filePath));
            }
        }

        private static void WriteRow(ExcelWorksheet sheet, int row, ExportRecordRow item)
        {
            sheet.Cells[row, 1].Value = item.SN;
            sheet.Cells[row, 2].Value = item.CollectTime.ToString(CollectTimeFormat);
            sheet.Cells[row, 3].Value = item.MeasureIndex;
            sheet.Cells[row, 4].Value = item.CorrectionCount;
            sheet.Cells[row, 5].Value = item.CorrectionValue;
            sheet.Cells[row, 6].Value = item.CorrectionRatio;
            sheet.Cells[row, 7].Value = item.Torque;
            sheet.Cells[row, 8].Value = item.MaxEccentricPos;
            sheet.Cells[row, 9].Value = item.MaxEccentricVal;
            sheet.Cells[row, 10].Value = EccentricityXyCalculator.FormatExport(item.EccentricX);
            sheet.Cells[row, 11].Value = EccentricityXyCalculator.FormatExport(item.EccentricY);
            sheet.Cells[row, 12].Value = EccentricityXyCalculator.FormatExport(item.EccentricD);
            sheet.Cells[row, 13].Value = item.Point1;
            sheet.Cells[row, 14].Value = item.Point2;
            sheet.Cells[row, 15].Value = item.Point3;
            sheet.Cells[row, 16].Value = item.Point4;
            sheet.Cells[row, 17].Value = item.Point5;
            sheet.Cells[row, 18].Value = item.Point6;
            sheet.Cells[row, 19].Value = item.Point7;
            sheet.Cells[row, 20].Value = item.Point8;
            sheet.Cells[row, 21].Value = item.Point9;
            sheet.Cells[row, 22].Value = item.Point10;
            sheet.Cells[row, 23].Value = item.Point11;
            sheet.Cells[row, 24].Value = item.Point12;
        }
    }
}
