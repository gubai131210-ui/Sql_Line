using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OxyPlot;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.ViewModels
{
    public sealed class IncomingCompareViewModel : ObservableObject
    {
        private readonly AppOptions _options;
        private readonly IShapingRecordRepository _shapingRepo;
        private readonly ISnMesProfileRepository _mesRepo;
        private readonly IAppLogger _logger;
        private readonly Dispatcher _dispatcher;
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        private int _refreshPending;
        private bool _suppressFollowOff;

        private string _querySn = string.Empty;
        private bool _followLatestSn = true;
        private string _mesStatusText = "MES：—";
        private string _biasSummaryText = "偏心摘要：—";
        private string _earliestCollectText = string.Empty;
        private PlotModel _plcPlotModel;
        private PlotModel _mesPlotModel;
        private string _statusMessage = string.Empty;

        public IncomingCompareViewModel(
            AppOptions options,
            IShapingRecordRepository shapingRepo,
            ISnMesProfileRepository mesRepo,
            IAppLogger logger)
        {
            _options = options;
            _shapingRepo = shapingRepo;
            _mesRepo = mesRepo;
            _logger = logger;
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            RecentSnItems = new ObservableCollection<RecentSnItem>();
            _plcPlotModel = BuildEmptyPlc(string.Empty);
            _mesPlotModel = BuildEmptyMes(string.Empty);

            RefreshCommand = new AsyncRelayCommand(RefreshAsync);
            FollowLatestCommand = new RelayCommand(FollowLatestNow);
            LoadRecentSnCommand = new AsyncRelayCommand<RecentSnItem>(LoadRecentSnAsync);
            CopySnCommand = new RelayCommand<string>(CopySn);
        }

        public ObservableCollection<RecentSnItem> RecentSnItems { get; }

        public IAsyncRelayCommand RefreshCommand { get; }
        public IRelayCommand FollowLatestCommand { get; }
        public IAsyncRelayCommand<RecentSnItem> LoadRecentSnCommand { get; }
        public IRelayCommand<string> CopySnCommand { get; }

        public PlotModel PlcPlotModel
        {
            get => _plcPlotModel;
            private set => SetProperty(ref _plcPlotModel, value);
        }

        public PlotModel MesPlotModel
        {
            get => _mesPlotModel;
            private set => SetProperty(ref _mesPlotModel, value);
        }

        public string QuerySn
        {
            get => _querySn;
            set
            {
                if (!SetProperty(ref _querySn, value))
                {
                    return;
                }

                if (!_suppressFollowOff && FollowLatestSn)
                {
                    FollowLatestSn = false;
                }
            }
        }

        public bool FollowLatestSn
        {
            get => _followLatestSn;
            set => SetProperty(ref _followLatestSn, value);
        }

        public string MesStatusText
        {
            get => _mesStatusText;
            private set => SetProperty(ref _mesStatusText, value);
        }

        public string BiasSummaryText
        {
            get => _biasSummaryText;
            private set => SetProperty(ref _biasSummaryText, value);
        }

        public string EarliestCollectText
        {
            get => _earliestCollectText;
            private set => SetProperty(ref _earliestCollectText, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        public void OnShapingRecordCollected(ShapingRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.SN))
            {
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (FollowLatestSn || string.IsNullOrWhiteSpace(QuerySn))
                {
                    FollowLatestSn = true;
                    SetQuerySnWithoutDisablingFollow(record.SN);
                    _ = RefreshAsync();
                }
                else if (string.Equals(QuerySn, record.SN, StringComparison.OrdinalIgnoreCase))
                {
                    _ = RefreshAsync();
                }

                _ = RefreshRecentSnAsync();
            }));
        }

        public Task EnterPageAsync()
        {
            return Task.WhenAll(RefreshAsync(), RefreshRecentSnAsync());
        }

        private void FollowLatestNow()
        {
            FollowLatestSn = true;
            _ = RefreshAsync();
        }

        private void SetQuerySnWithoutDisablingFollow(string sn)
        {
            _suppressFollowOff = true;
            try
            {
                QuerySn = sn;
            }
            finally
            {
                _suppressFollowOff = false;
            }
        }

        private async Task RefreshAsync()
        {
            Interlocked.Exchange(ref _refreshPending, 1);
            if (!await _refreshLock.WaitAsync(0).ConfigureAwait(true))
            {
                return;
            }

            try
            {
                while (true)
                {
                    Interlocked.Exchange(ref _refreshPending, 0);
                    var sn = (QuerySn ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(sn))
                    {
                        PlcPlotModel = BuildEmptyPlc(string.Empty);
                        MesPlotModel = BuildEmptyMes(string.Empty);
                        MesStatusText = "MES：—";
                        BiasSummaryText = "偏心摘要：等待 SN。";
                        EarliestCollectText = string.Empty;
                        StatusMessage = "入料对比：等待 SN";
                    }
                    else
                    {
                        await RefreshForSnAsync(sn).ConfigureAwait(true);
                    }

                    if (Interlocked.CompareExchange(ref _refreshPending, 0, 1) != 1)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "入料对比刷新失败");
                StatusMessage = "入料对比刷新失败: " + ex.Message;
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private async Task RefreshForSnAsync(string sn)
        {
            var records = await _shapingRepo.QueryBySnAsync(sn, CancellationToken.None).ConfigureAwait(true);
            var earliest = EarliestShapingRecordSelector.SelectEarliest(records);
            var profile = await _mesRepo.GetBySnAsync(sn, CancellationToken.None).ConfigureAwait(true);

            decimal?[] plcSlots = new decimal?[12];
            if (earliest?.Points != null)
            {
                for (var i = 0; i < 12 && i < earliest.Points.Length; i++)
                {
                    plcSlots[i] = earliest.Points[i];
                }

                EarliestCollectText = "PLC最早采集: "
                    + earliest.CollectTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            }
            else
            {
                EarliestCollectText = "PLC最早采集: (无记录)";
            }

            decimal?[] mesRaw = profile?.TongxinDifferences;
            var mesSlots = MesPlcPointMapper.ToRadarSlots(mesRaw);

            MesStatusText = FormatMesStatus(profile);

            var bias = RadarBiasAnalyzer.Analyze(
                plcSlots,
                mesSlots,
                _options.ConcentricShapingPlcRadarMin,
                _options.ConcentricShapingPlcRadarMax,
                _options.IncomingMesRadarMin,
                _options.IncomingMesRadarMax);

            var plcX = earliest?.EccentricX;
            var plcY = earliest?.EccentricY;
            var plcD = earliest?.EccentricD;
            if (!plcX.HasValue || !plcY.HasValue)
            {
                EccentricityXyCalculator.TryComputeFromSlots(plcSlots, out plcX, out plcY, out plcD);
            }
            else if (!plcD.HasValue)
            {
                plcD = EccentricityXyCalculator.ComputeOffsetDiameter(plcX, plcY);
            }

            var mesX = profile?.MesEccentricX;
            var mesY = profile?.MesEccentricY;
            var mesD = profile?.MesEccentricD;
            if (!mesX.HasValue || !mesY.HasValue)
            {
                EccentricityXyCalculator.TryComputeMesFromRaw(mesRaw, out mesX, out mesY, out mesD);
            }
            else if (!mesD.HasValue)
            {
                mesD = EccentricityXyCalculator.ComputeOffsetDiameter(mesX, mesY);
            }

            BiasSummaryText = IncomingEccentricSummary.BuildCombinedSummary(bias, plcX, plcY, plcD, mesX, mesY, mesD);

            PlcPlotModel = RadarChartBuilder.BuildIncoming12(
                sn + " · PLC最早",
                sn,
                plcSlots,
                _options.ConcentricShapingPlcRadarMin,
                _options.ConcentricShapingPlcRadarMax,
                OxyColor.FromRgb(1, 114, 218),
                "PLC最早",
                plcSlots,
                mesSlots);

            MesPlotModel = RadarChartBuilder.BuildIncoming12(
                sn + " · MES基准",
                sn,
                mesSlots,
                _options.IncomingMesRadarMin,
                _options.IncomingMesRadarMax,
                OxyColor.FromRgb(220, 80, 60),
                "MES基准",
                plcSlots,
                mesSlots);

            StatusMessage = "入料对比已刷新 SN=" + sn;
        }

        private static string FormatMesStatus(SnMesProfile profile)
        {
            if (profile == null)
            {
                return "MES：无档案";
            }

            var text = "MES：" + profile.MesSyncStatus;
            if (!string.IsNullOrWhiteSpace(profile.CaseSN))
            {
                text += "  CaseSN=" + profile.CaseSN;
            }

            if (!string.IsNullOrWhiteSpace(profile.MesLastError)
                && (profile.MesSyncStatus == MesSyncStatus.Failed || profile.MesSyncStatus == MesSyncStatus.Partial))
            {
                text += "  " + profile.MesLastError;
            }

            return text;
        }

        private PlotModel BuildEmptyPlc(string sn)
        {
            return RadarChartBuilder.BuildIncoming12(
                "PLC最早",
                sn,
                new decimal?[12],
                _options.ConcentricShapingPlcRadarMin,
                _options.ConcentricShapingPlcRadarMax,
                OxyColor.FromRgb(1, 114, 218),
                "PLC最早",
                new decimal?[12],
                new decimal?[12]);
        }

        private PlotModel BuildEmptyMes(string sn)
        {
            return RadarChartBuilder.BuildIncoming12(
                "MES基准",
                sn,
                new decimal?[12],
                _options.IncomingMesRadarMin,
                _options.IncomingMesRadarMax,
                OxyColor.FromRgb(220, 80, 60),
                "MES基准",
                new decimal?[12],
                new decimal?[12]);
        }

        private async Task RefreshRecentSnAsync()
        {
            try
            {
                var items = await _shapingRepo
                    .QueryLatestDistinctSnAsync(_options.RecentSnCount, CancellationToken.None)
                    .ConfigureAwait(true);
                RecentSnItems.Clear();
                foreach (var item in items)
                {
                    RecentSnItems.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "入料对比刷新最新SN失败");
            }
        }

        private Task LoadRecentSnAsync(RecentSnItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.SN))
            {
                return Task.CompletedTask;
            }

            FollowLatestSn = false;
            QuerySn = item.SN;
            return RefreshAsync();
        }

        private void CopySn(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn))
            {
                return;
            }

            try
            {
                Clipboard.SetText(sn);
                StatusMessage = "已复制 SN: " + sn;
            }
            catch (Exception ex)
            {
                StatusMessage = "复制失败: " + ex.Message;
            }
        }
    }
}
