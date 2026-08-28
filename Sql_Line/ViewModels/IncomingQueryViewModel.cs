using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.ViewModels
{
    public sealed class IncomingQueryViewModel : ObservableObject
    {
        private static readonly CultureInfo DateCulture = CultureInfo.InvariantCulture;
        private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";

        private readonly ISnMesProfileRepository _repository;
        private readonly IAppLogger _logger;
        private readonly ExcelExportService _excelExport = new ExcelExportService();
        private readonly SemaphoreSlim _queryLock = new SemaphoreSlim(1, 1);

        private string _querySn = string.Empty;
        private string _startText;
        private string _endText;
        private string _statusText = "请填写 SN 和/或时间范围后查询（时间按首次采集 FirstCollectTime）。";

        public IncomingQueryViewModel(AppOptions options, ISnMesProfileRepository repository, IAppLogger logger)
        {
            _repository = repository;
            _logger = logger;

            var end = DateTime.Now;
            var start = end.AddHours(-Math.Max(1, options.DefaultLookbackHours));
            _startText = start.ToString(DateTimeFormat, DateCulture);
            _endText = end.ToString(DateTimeFormat, DateCulture);

            Rows = new ObservableCollection<SnMesProfileQueryRow>();
            QueryCommand = new AsyncRelayCommand(QueryAsync);
            ExportCommand = new AsyncRelayCommand(ExportAsync, CanExport);
        }

        public ObservableCollection<SnMesProfileQueryRow> Rows { get; }

        public IAsyncRelayCommand QueryCommand { get; }
        public IAsyncRelayCommand ExportCommand { get; }

        public string QuerySn
        {
            get => _querySn;
            set => SetProperty(ref _querySn, value ?? string.Empty);
        }

        public string StartText
        {
            get => _startText;
            set => SetProperty(ref _startText, value);
        }

        public string EndText
        {
            get => _endText;
            set => SetProperty(ref _endText, value);
        }

        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        private bool CanExport()
        {
            return Rows != null && Rows.Count > 0;
        }

        private async Task QueryAsync()
        {
            if (!ExportQueryCriteria.TryResolve(
                    QuerySn,
                    StartText,
                    EndText,
                    DateCulture,
                    DateTimeFormat,
                    out var snOrNull,
                    out var start,
                    out var end,
                    out var error))
            {
                StatusText = error;
                return;
            }

            if (!await _queryLock.WaitAsync(0).ConfigureAwait(true))
            {
                StatusText = "正在查询，请稍候…";
                return;
            }

            try
            {
                StatusText = "正在查询…";
                var list = await _repository.QueryAsync(snOrNull, start, end, CancellationToken.None)
                    .ConfigureAwait(true);
                Rows.Clear();
                foreach (var row in list)
                {
                    Rows.Add(row);
                }

                StatusText = "查询完成，共 " + Rows.Count + " 条（按 FirstCollectTime）。";
                ExportCommand.NotifyCanExecuteChanged();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "入料同心度查询失败");
                StatusText = "查询失败: " + ex.Message;
            }
            finally
            {
                _queryLock.Release();
            }
        }

        private async Task ExportAsync()
        {
            if (Rows.Count == 0)
            {
                StatusText = "没有可导出的数据，请先查询。";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "Excel 文件 (*.xlsx)|*.xlsx",
                FileName = "入料同心差_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx",
                AddExtension = true,
                DefaultExt = ".xlsx"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                await Task.Run(() => _excelExport.ExportIncomingMes(Rows.ToListSnapshot(), dialog.FileName))
                    .ConfigureAwait(true);
                StatusText = "已导出: " + dialog.FileName;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "入料同心差导出失败");
                StatusText = "导出失败: " + ex.Message;
                MessageBox.Show("导出失败：" + ex.Message, "入料同心度查询", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal static class IncomingRowListExtensions
    {
        public static System.Collections.Generic.List<SnMesProfileQueryRow> ToListSnapshot(
            this ObservableCollection<SnMesProfileQueryRow> source)
        {
            return new System.Collections.Generic.List<SnMesProfileQueryRow>(source);
        }
    }
}
