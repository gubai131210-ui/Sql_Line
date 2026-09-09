using System;
using System.Collections.ObjectModel;
using System.Globalization;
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
using Sql_Line.Views;

namespace Sql_Line.ViewModels
{
    public sealed class DataAnalysisViewModel : ObservableObject
    {
        private static readonly CultureInfo DateCulture = CultureInfo.InvariantCulture;
        private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";
        private const string KpiEmpty = "—";

        private readonly AppOptions _options;
        private readonly IShapingRecordRepository _repository;
        private readonly IAppLogger _logger;
        private readonly DataAnalysisChartBuilder _charts = new DataAnalysisChartBuilder();
        private readonly Dispatcher _dispatcher;
        private readonly SemaphoreSlim _loadLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _cts;
        private DataAnalysisCache _cache;

        private string _startText;
        private string _endText;
        private string _statusMessage = string.Empty;
        private string _avgMaxCorrectionText = KpiEmpty;
        private string _zeroCorrectionPercentText = KpiEmpty;
        private string _highCorrectionPercentText = KpiEmpty;
        private PlotModel _chart1;
        private PlotModel _chart2;
        private PlotModel _chart3;
        private PlotModel _chart4;
        private PlotModel _chart5;
        private PlotModel _chart6;
        private int _scatterPushPointFilter;
        private int _selectedChartView;
        private int? _fullscreenChartIndex;
        /// <summary>为 true 时所有 PlotView 解绑 Model，避免 OxyPlot 双绑卡死。</summary>
        private bool _detachPlotModels;

        public DataAnalysisViewModel(
            AppOptions options,
            IShapingRecordRepository repository,
            IAppLogger logger)
        {
            _options = options;
            _repository = repository;
            _logger = logger;
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            var end = DateTime.Now;
            var start = end.AddHours(-_options.DefaultLookbackHours);
            _startText = start.ToString(DateTimeFormat, DateCulture);
            _endText = end.ToString(DateTimeFormat, DateCulture);

            _chart1 = _charts.BuildEmpty("图1");
            _chart2 = _charts.BuildEmpty("图2");
            _chart3 = _charts.BuildEmpty("图3");
            _chart4 = _charts.BuildEmpty("图4");
            _chart5 = _charts.BuildEmpty("图5");
            _chart6 = _charts.BuildEmpty("图6");

            ScatterPointChoices = new ObservableCollection<ScatterPointChoice>
            {
                new ScatterPointChoice(0, "全部")
            };
            for (var i = 1; i <= 12; i++)
            {
                ScatterPointChoices.Add(new ScatterPointChoice(i, "P" + i));
            }

            QueryCommand = new AsyncRelayCommand(QueryAsync);
            BackfillCommand = new AsyncRelayCommand(BackfillAsync);
            ExitFullscreenCommand = new RelayCommand(ExitFullscreen);
        }

        public ObservableCollection<ScatterPointChoice> ScatterPointChoices { get; }
        public IAsyncRelayCommand QueryCommand { get; }
        public IAsyncRelayCommand BackfillCommand { get; }
        public IRelayCommand ExitFullscreenCommand { get; }

        public string StartText { get => _startText; set => SetProperty(ref _startText, value); }
        public string EndText { get => _endText; set => SetProperty(ref _endText, value); }
        public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
        public string AvgMaxCorrectionText { get => _avgMaxCorrectionText; private set => SetProperty(ref _avgMaxCorrectionText, value); }
        public string ZeroCorrectionPercentText { get => _zeroCorrectionPercentText; private set => SetProperty(ref _zeroCorrectionPercentText, value); }
        public string HighCorrectionPercentText { get => _highCorrectionPercentText; private set => SetProperty(ref _highCorrectionPercentText, value); }

        public string AvgMaxCorrectionToolTip =>
            "平均整形次数（窗内）\n窗内出现过的 SN：对每个 SN 取时间窗内 MAX(CorrectionCount)，再求平均。\n与折线图页 KPI 同一口径（过程口径）。";
        public string ZeroCorrectionPercentToolTip =>
            "零次占比（全历史）\n窗内出现过的 SN：对每个 SN 取全历史 MAX(CorrectionCount)（=图1 最终推动次数），\n其中等于 0 的 SN 数 / 窗内 SN 总数 ×100%。";
        public string HighCorrectionPercentToolTip =>
            "高次占比（全历史）\n窗内出现过的 SN：全历史 MAX(CorrectionCount) 大于 "
            + _options.HighCorrectionCountThreshold
            + " 的 SN 数 / 窗内 SN 总数 ×100%。\n门槛来自 App.config「高修正次数阈值」（当前 N="
            + _options.HighCorrectionCountThreshold
            + "，比较用 >）。与图1 终态口径一致。";

        public int SelectedChartView
        {
            get => _selectedChartView;
            set
            {
                if (value < 0 || value > 6) return;
                if (!SetProperty(ref _selectedChartView, value)) return;
                NotifyViewModeProperties();
                NotifyChartPresentation();
            }
        }

        public bool IsViewAll { get => _selectedChartView == 0; set { if (value) SelectedChartView = 0; } }
        public bool IsView1 { get => _selectedChartView == 1; set { if (value) SelectedChartView = 1; } }
        public bool IsView2 { get => _selectedChartView == 2; set { if (value) SelectedChartView = 2; } }
        public bool IsView3 { get => _selectedChartView == 3; set { if (value) SelectedChartView = 3; } }
        public bool IsView4 { get => _selectedChartView == 4; set { if (value) SelectedChartView = 4; } }
        public bool IsView5 { get => _selectedChartView == 5; set { if (value) SelectedChartView = 5; } }
        public bool IsView6 { get => _selectedChartView == 6; set { if (value) SelectedChartView = 6; } }

        public bool IsOverviewVisible => _selectedChartView == 0 && !_fullscreenChartIndex.HasValue;
        public bool IsSingleVisible => _selectedChartView >= 1 && _selectedChartView <= 6 && !_fullscreenChartIndex.HasValue;
        public bool IsFullscreenVisible => _fullscreenChartIndex.HasValue;
        public bool IsSingleScatterFilterVisible => IsSingleVisible && _selectedChartView == 4;
        public bool IsFullscreenScatterFilterVisible => IsFullscreenVisible && _fullscreenChartIndex == 4;
        public string SingleChartTitle => GetChartTitle(_selectedChartView);
        public string FullscreenChartTitle =>
            _fullscreenChartIndex.HasValue ? GetChartTitle(_fullscreenChartIndex.Value) : string.Empty;

        public PlotModel Chart1 { get => _chart1; private set { if (SetProperty(ref _chart1, value)) NotifyChartPresentation(); } }
        public PlotModel Chart2 { get => _chart2; private set { if (SetProperty(ref _chart2, value)) NotifyChartPresentation(); } }
        public PlotModel Chart3 { get => _chart3; private set { if (SetProperty(ref _chart3, value)) NotifyChartPresentation(); } }
        public PlotModel Chart4 { get => _chart4; private set { if (SetProperty(ref _chart4, value)) NotifyChartPresentation(); } }
        public PlotModel Chart5 { get => _chart5; private set { if (SetProperty(ref _chart5, value)) NotifyChartPresentation(); } }
        public PlotModel Chart6 { get => _chart6; private set { if (SetProperty(ref _chart6, value)) NotifyChartPresentation(); } }

        public PlotModel Chart1ForOverview => OverviewModel(1);
        public PlotModel Chart2ForOverview => OverviewModel(2);
        public PlotModel Chart3ForOverview => OverviewModel(3);
        public PlotModel Chart4ForOverview => OverviewModel(4);
        public PlotModel Chart5ForOverview => OverviewModel(5);
        public PlotModel Chart6ForOverview => OverviewModel(6);
        public PlotModel SingleChartModel =>
            (!_detachPlotModels && IsSingleVisible) ? GetChart(_selectedChartView) : null;
        public PlotModel FullscreenChartModel =>
            (!_detachPlotModels && _fullscreenChartIndex.HasValue)
                ? GetChart(_fullscreenChartIndex.Value)
                : null;

        public int ScatterPushPointFilter
        {
            get => _scatterPushPointFilter;
            set
            {
                if (SetProperty(ref _scatterPushPointFilter, value))
                {
                    RebuildScatterFromCache();
                }
            }
        }

        public string SpcIntervalHint => "SPC间隔 " + _options.SpcIntervalMinutes + " 分钟（App.config）";

        public Task EnterPageAsync() => Task.CompletedTask;

        public void LeavePage()
        {
            try { _cts?.Cancel(); } catch { }
            _dispatcher.Invoke(() =>
            {
                ExitFullscreen(rebindDeferred: false);
                ClearKpis();
                Chart1 = _charts.BuildEmpty("图1");
                Chart2 = _charts.BuildEmpty("图2");
                Chart3 = _charts.BuildEmpty("图3");
                Chart4 = _charts.BuildEmpty("图4");
                Chart5 = _charts.BuildEmpty("图5");
                Chart6 = _charts.BuildEmpty("图6");
            });
        }

        public void EnterFullscreen(int chartIndex)
        {
            if (chartIndex < 1 || chartIndex > 6) return;
            if (_fullscreenChartIndex == chartIndex && !_detachPlotModels) return;

            // 先让总览/单图彻底放开 Model，再挂到全屏 PlotView
            _detachPlotModels = true;
            NotifyChartPresentation();

            _dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _fullscreenChartIndex = chartIndex;
                _detachPlotModels = false;
                NotifyViewModeProperties();
                NotifyChartPresentation();
            }));
        }

        public void ExitFullscreen()
        {
            ExitFullscreen(rebindDeferred: true);
        }

        private void ExitFullscreen(bool rebindDeferred)
        {
            if (!_fullscreenChartIndex.HasValue && !_detachPlotModels) return;

            // 先解绑全屏，避免与总览同时持有同一 PlotModel（OxyPlot 会卡死）
            _fullscreenChartIndex = null;
            _detachPlotModels = true;
            NotifyViewModeProperties();
            NotifyChartPresentation();

            if (!rebindDeferred)
            {
                _detachPlotModels = false;
                NotifyChartPresentation();
                return;
            }

            _dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _detachPlotModels = false;
                NotifyChartPresentation();
            }));
        }

        private async Task QueryAsync()
        {
            if (!TryParseRange(out var start, out var end))
            {
                StatusMessage = "起止时间格式无效，请使用 yyyy-MM-dd HH:mm:ss";
                return;
            }

            if (end < start)
            {
                StatusMessage = "结束时间不能早于开始时间";
                return;
            }

            await _loadLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _cts?.Cancel();
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                StatusMessage = "查询中…";

                var avgTask = _repository.QueryAverageMaxCorrectionCountAsync(start, end, token);
                var snsTask = _repository.QuerySnFinalSummariesAsync(start, end, token);
                var eventsTask = _repository.QueryPushEventsForAnalysisAsync(start, end, token);
                await Task.WhenAll(avgTask, snsTask, eventsTask).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                var avg = await avgTask.ConfigureAwait(false);
                var sns = await snsTask.ConfigureAwait(false);
                var events = await eventsTask.ConfigureAwait(false);

                DataAnalysisAggregator.ComputeFinalPushSharePercents(
                    sns, _options.HighCorrectionCountThreshold, out var zeroPct, out var highPct);

                _cache = new DataAnalysisCache
                {
                    Start = start,
                    End = end,
                    SnSummaries = sns,
                    Events = events
                };

                await _dispatcher.InvokeAsync(() =>
                {
                    ApplyKpis(sns.Count, avg, zeroPct, highPct);
                    ApplyCacheToCharts(_cache);
                    StatusMessage = string.Empty;
                });
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "已取消";
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "数据分析查询失败");
                await _dispatcher.InvokeAsync(ClearKpis);
                StatusMessage = "查询失败：" + ex.Message;
            }
            finally
            {
                _loadLock.Release();
            }
        }

        private async Task BackfillAsync()
        {
            if (!await _loadLock.WaitAsync(0).ConfigureAwait(false))
            {
                StatusMessage = "查询或回填进行中，请稍候";
                return;
            }

            var cts = new CancellationTokenSource();
            var resultHolder = new BackfillResultHolder();
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    var window = new BackfillProgressWindow();
                    var owner = Application.Current?.MainWindow;
                    if (owner != null) window.Owner = owner;

                    window.CancelRequested += () => { try { cts.Cancel(); } catch { } };

                    var progress = new Progress<(int Done, int Total, string CurrentSn)>(report =>
                    {
                        if (!window.Dispatcher.CheckAccess())
                        {
                            window.Dispatcher.BeginInvoke(new Action(() =>
                                window.Report(report.Done, report.Total, report.CurrentSn)));
                        }
                        else
                        {
                            window.Report(report.Done, report.Total, report.CurrentSn);
                        }
                    });

                    var started = false;
                    window.ContentRendered += async (s, e) =>
                    {
                        if (started) return;
                        started = true;
                        try
                        {
                            var n = await _repository
                                .BackfillPushAnalyticsAsync(null, progress, cts.Token)
                                .ConfigureAwait(true);
                            resultHolder.EventCount = n;
                            window.MarkCompleted(n);
                        }
                        catch (OperationCanceledException)
                        {
                            resultHolder.Canceled = true;
                        }
                        catch (Exception ex)
                        {
                            resultHolder.Error = ex;
                            window.MarkFailed(ex.Message);
                        }
                        finally
                        {
                            window.Close();
                        }
                    };

                    window.ShowDialog();
                });

                if (resultHolder.Error != null)
                {
                    _logger.Error(resultHolder.Error, "推动事件回填失败");
                    StatusMessage = "回填失败：" + resultHolder.Error.Message + "（请先执行 Database 下新 SQL）";
                }
                else if (resultHolder.Canceled || cts.IsCancellationRequested)
                {
                    StatusMessage = "回填已取消";
                }
                else
                {
                    StatusMessage = "回填完成，请重新查询。";
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "推动事件回填失败");
                StatusMessage = "回填失败：" + ex.Message + "（请先执行 Database 下新 SQL）";
            }
            finally
            {
                cts.Dispose();
                _loadLock.Release();
            }
        }

        private sealed class BackfillResultHolder
        {
            public int EventCount { get; set; }
            public bool Canceled { get; set; }
            public Exception Error { get; set; }
        }

        private void ApplyKpis(int snCount, double avg, double? zeroPct, double? highPct)
        {
            if (snCount <= 0)
            {
                ClearKpis();
                return;
            }

            AvgMaxCorrectionText = avg.ToString("0.##", DateCulture);
            ZeroCorrectionPercentText = (zeroPct ?? 0).ToString("0.00", DateCulture) + "%";
            HighCorrectionPercentText = (highPct ?? 0).ToString("0.00", DateCulture) + "%";
        }

        private void ClearKpis()
        {
            AvgMaxCorrectionText = KpiEmpty;
            ZeroCorrectionPercentText = KpiEmpty;
            HighCorrectionPercentText = KpiEmpty;
        }

        private void ApplyCacheToCharts(DataAnalysisCache cache)
        {
            if (cache == null) return;

            var hist = DataAnalysisAggregator.BuildFinalPushCountHistogram(cache.SnSummaries);
            var pointCounts = DataAnalysisAggregator.BuildPushPointCounts(cache.Events);
            DataAnalysisAggregator.BuildPointRates(cache.Events, out var low, out var over);
            var spc = DataAnalysisAggregator.BuildSpcBuckets(
                cache.SnSummaries, _options.SpcIntervalMinutes, cache.Start, cache.End);
            var box = DataAnalysisAggregator.BuildPushRateSeriesByPoint(cache.Events);

            Chart1 = _charts.BuildPushCountHistogram(hist);
            Chart2 = _charts.BuildPushPointCounts(pointCounts);
            Chart3 = _charts.BuildPointRates(low, over);
            Chart4 = _charts.BuildDfVsRateScatter(
                cache.Events,
                ScatterPushPointFilter <= 0 ? (int?)null : ScatterPushPointFilter);
            Chart5 = _charts.BuildSpc(spc, _options.SpcIntervalMinutes);
            Chart6 = _charts.BuildPushRateBoxPlot(box);
        }

        private void RebuildScatterFromCache()
        {
            if (_cache?.Events == null) return;
            Chart4 = _charts.BuildDfVsRateScatter(
                _cache.Events,
                ScatterPushPointFilter <= 0 ? (int?)null : ScatterPushPointFilter);
        }

        private PlotModel OverviewModel(int index)
        {
            if (_detachPlotModels) return null;
            if (!IsOverviewVisible) return null;
            if (_fullscreenChartIndex == index) return null;
            return GetChart(index);
        }

        private PlotModel GetChart(int index)
        {
            switch (index)
            {
                case 1: return _chart1;
                case 2: return _chart2;
                case 3: return _chart3;
                case 4: return _chart4;
                case 5: return _chart5;
                case 6: return _chart6;
                default: return null;
            }
        }

        private static string GetChartTitle(int index)
        {
            switch (index)
            {
                case 1: return "图1 最终推动次数分布";
                case 2: return "图2 点位推动次数";
                case 3: return "图3 推不动/过推率";
                case 4: return "图4 DFBefore×推动率";
                case 5: return "图5 平均推动次数 SPC";
                case 6: return "图6 PushRatePct 箱线";
                default: return "全部六图";
            }
        }

        private void NotifyViewModeProperties()
        {
            OnPropertyChanged(nameof(IsViewAll));
            OnPropertyChanged(nameof(IsView1));
            OnPropertyChanged(nameof(IsView2));
            OnPropertyChanged(nameof(IsView3));
            OnPropertyChanged(nameof(IsView4));
            OnPropertyChanged(nameof(IsView5));
            OnPropertyChanged(nameof(IsView6));
            OnPropertyChanged(nameof(IsOverviewVisible));
            OnPropertyChanged(nameof(IsSingleVisible));
            OnPropertyChanged(nameof(IsFullscreenVisible));
            OnPropertyChanged(nameof(IsSingleScatterFilterVisible));
            OnPropertyChanged(nameof(IsFullscreenScatterFilterVisible));
            OnPropertyChanged(nameof(SingleChartTitle));
            OnPropertyChanged(nameof(FullscreenChartTitle));
        }

        private void NotifyChartPresentation()
        {
            // 先通知全屏解绑，再通知总览/单图挂回，降低同帧双绑概率
            OnPropertyChanged(nameof(FullscreenChartModel));
            OnPropertyChanged(nameof(SingleChartModel));
            OnPropertyChanged(nameof(Chart1ForOverview));
            OnPropertyChanged(nameof(Chart2ForOverview));
            OnPropertyChanged(nameof(Chart3ForOverview));
            OnPropertyChanged(nameof(Chart4ForOverview));
            OnPropertyChanged(nameof(Chart5ForOverview));
            OnPropertyChanged(nameof(Chart6ForOverview));
        }

        private bool TryParseRange(out DateTime start, out DateTime end)
        {
            start = default;
            end = default;
            return DateTime.TryParseExact(StartText?.Trim(), DateTimeFormat, DateCulture,
                       DateTimeStyles.None, out start)
                   && DateTime.TryParseExact(EndText?.Trim(), DateTimeFormat, DateCulture,
                       DateTimeStyles.None, out end);
        }
    }

    public sealed class ScatterPointChoice
    {
        public ScatterPointChoice(int value, string displayName)
        {
            Value = value;
            DisplayName = displayName;
        }

        public int Value { get; }
        public string DisplayName { get; }
    }
}
