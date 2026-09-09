using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OxyPlot;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Models;
using Sql_Line.Services;

namespace Sql_Line.ViewModels
{
    public sealed class MainViewModel : ObservableObject
    {
        private static readonly CultureInfo DateCulture = CultureInfo.InvariantCulture;
        private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";

        private readonly AppOptions _options;
        private readonly IShapingRecordRepository _repository;
        private readonly IAppLogger _logger;
        private readonly PlcPollingWorker _worker;
        private readonly ChartSeriesBuilder _chartBuilder = new ChartSeriesBuilder();
        private readonly RadarChartBuilder _radarBuilder;
        private readonly ExcelExportService _excelExport = new ExcelExportService();
        private readonly Dispatcher _dispatcher;
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _radarLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _exportLock = new SemaphoreSlim(1, 1);
        private int _refreshPending;
        private int _radarPending;

        private PlotModel _plotModel;
        private PlotModel _radarPlotModel;
        private PlotModel _radarPairPlotModel;
        private string _currentSn = string.Empty;
        private string _querySn = string.Empty;
        private string _radarQuerySn = string.Empty;
        private string _exportQuerySn = string.Empty;
        private string _exportStartText;
        private string _exportEndText;
        private string _exportStatusText = "请填写 SN 和/或时间范围后查询。";
        private ChartMode _selectedMode = ChartMode.SingleSn;
        private ChartAxisField _selectedXAxis = ChartAxisField.CorrectionCount;
        private ChartAxisField _selectedYAxis = ChartAxisField.MaxEccentricPos;
        private DateTime _historyStart;
        private DateTime _historyEnd;
        private string _historyStartText;
        private string _historyEndText;
        private bool _useRolling24Hours = true;
        private double _avgMaxCorrectionCount;
        private string _connectionStatusText = "未连接";
        private string _ipText;
        private string _portText;
        private bool _isConnected;
        private bool _xAxisEnabled = true;
        private bool _yAxisEnabled = true;
        private bool _followLatestSn = true;
        private bool _radarFollowLatestSn = true;
        private bool _suppressFollowOff;
        private bool _suppressRadarFollowOff;
        private bool _suppressStrokeRebuild;
        private bool _exportLatestBatchOnly;
        private string _statusMessage = "就绪";
        private int _shutdown;
        private int _selectedTabIndex;

        public MainViewModel(
            AppOptions options,
            IShapingRecordRepository repository,
            IAppLogger logger,
            PlcPollingWorker worker,
            IncomingCompareViewModel incomingCompare,
            IncomingQueryViewModel incomingQuery,
            DataAnalysisViewModel dataAnalysis)
        {
            _options = options;
            _repository = repository;
            _logger = logger;
            _worker = worker;
            IncomingCompare = incomingCompare ?? throw new ArgumentNullException(nameof(incomingCompare));
            IncomingQuery = incomingQuery ?? throw new ArgumentNullException(nameof(incomingQuery));
            DataAnalysis = dataAnalysis ?? throw new ArgumentNullException(nameof(dataAnalysis));
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            _historyEnd = DateTime.Now;
            _historyStart = _historyEnd.AddHours(-_options.DefaultLookbackHours);
            _historyStartText = _historyStart.ToString(DateTimeFormat, DateCulture);
            _historyEndText = _historyEnd.ToString(DateTimeFormat, DateCulture);
            _exportStartText = _historyStartText;
            _exportEndText = _historyEndText;

            _ipText = options.Ip;
            _portText = options.Port.ToString();
            _plotModel = _chartBuilder.BuildSingleSn(Array.Empty<ShapingRecord>(), SelectedXAxis, SelectedYAxis, string.Empty);
            _radarBuilder = new RadarChartBuilder(
                options.RadarMinValue,
                options.RadarMaxValue,
                options.Radar6MinValue,
                options.Radar6MaxValue);
            _radarPlotModel = _radarBuilder.Build12(string.Empty, Array.Empty<RadarStrokeSeries>(), options.Radar12RefMin, options.Radar12RefMax);
            _radarPairPlotModel = _radarBuilder.Build6(string.Empty, Array.Empty<RadarStrokeSeries>(), options.Radar6RefMin, options.Radar6RefMax);

            XAxisChoices = new ObservableCollection<AxisChoice>(
                ChartAxisHelper.XAxisFields
                    .Select(f => new AxisChoice(f, ChartAxisHelper.GetDisplayName(f))));

            YAxisChoices = new ObservableCollection<AxisChoice>(
                ChartAxisHelper.YAxisFields
                    .Select(f => new AxisChoice(f, ChartAxisHelper.GetDisplayName(f))));

            ModeChoices = new ObservableCollection<ModeChoice>
            {
                new ModeChoice(ChartMode.SingleSn, "单SN折线图"),
                new ModeChoice(ChartMode.History, "历史折线图")
            };

            LogEntries = new ObservableCollection<LogEntry>();
            RadarStrokeChoices = new ObservableCollection<RadarStrokeChoice>();
            RecentSnItems = new ObservableCollection<RecentSnItem>();
            ExportRows = new ObservableCollection<ExportRecordRow>();

            RefreshCommand = new AsyncRelayCommand(RefreshChartAsync);
            ClearLogsCommand = new RelayCommand(() => LogEntries.Clear());
            FollowLatestCommand = new RelayCommand(FollowLatestNow);
            ResetLast24HoursCommand = new RelayCommand(ResetLast24Hours);
            RefreshRadarCommand = new AsyncRelayCommand(RefreshRadarAsync);
            RadarFollowLatestCommand = new RelayCommand(RadarFollowLatestNow);
            LoadRecentSnCommand = new AsyncRelayCommand<RecentSnItem>(LoadRecentSnAsync);
            CopySnCommand = new RelayCommand<string>(CopySn);
            QueryExportDataCommand = new AsyncRelayCommand(QueryExportDataAsync);
            ExportToExcelCommand = new AsyncRelayCommand(ExportToExcelAsync, CanExportToExcel);
            DeselectAllRadarStrokesCommand = new RelayCommand(DeselectAllRadarStrokes);
            SelectFirstLastRadarStrokesCommand = new RelayCommand(SelectFirstLastRadarStrokes);

            _logger.EntryReceived += OnLogReceived;
            _worker.RecordCollected += OnRecordCollected;
            _worker.ConnectionStateChanged += OnConnectionChanged;
            UpdateAxisEnableFlags();
        }

        public ObservableCollection<LogEntry> LogEntries { get; }
        public ObservableCollection<AxisChoice> XAxisChoices { get; }
        public ObservableCollection<AxisChoice> YAxisChoices { get; }
        public ObservableCollection<ModeChoice> ModeChoices { get; }
        public ObservableCollection<RadarStrokeChoice> RadarStrokeChoices { get; }
        public ObservableCollection<RecentSnItem> RecentSnItems { get; }
        public ObservableCollection<ExportRecordRow> ExportRows { get; }

        public IncomingCompareViewModel IncomingCompare { get; }
        public IncomingQueryViewModel IncomingQuery { get; }
        public DataAnalysisViewModel DataAnalysis { get; }

        public IAsyncRelayCommand RefreshCommand { get; }
        public IRelayCommand ClearLogsCommand { get; }
        public IRelayCommand FollowLatestCommand { get; }
        public IRelayCommand ResetLast24HoursCommand { get; }
        public IAsyncRelayCommand RefreshRadarCommand { get; }
        public IRelayCommand RadarFollowLatestCommand { get; }
        public IAsyncRelayCommand<RecentSnItem> LoadRecentSnCommand { get; }
        public IRelayCommand<string> CopySnCommand { get; }
        public IAsyncRelayCommand QueryExportDataCommand { get; }
        public IAsyncRelayCommand ExportToExcelCommand { get; }
        public IRelayCommand DeselectAllRadarStrokesCommand { get; }
        public IRelayCommand SelectFirstLastRadarStrokesCommand { get; }

        public PlotModel PlotModel
        {
            get => _plotModel;
            private set => SetProperty(ref _plotModel, value);
        }

        public PlotModel RadarPlotModel
        {
            get => _radarPlotModel;
            private set => SetProperty(ref _radarPlotModel, value);
        }

        public PlotModel RadarPairPlotModel
        {
            get => _radarPairPlotModel;
            private set => SetProperty(ref _radarPairPlotModel, value);
        }

        public string CurrentSn
        {
            get => _currentSn;
            private set => SetProperty(ref _currentSn, value);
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

        public string RadarQuerySn
        {
            get => _radarQuerySn;
            set
            {
                if (!SetProperty(ref _radarQuerySn, value))
                {
                    return;
                }

                if (!_suppressRadarFollowOff && RadarFollowLatestSn)
                {
                    RadarFollowLatestSn = false;
                }
            }
        }

        public bool FollowLatestSn
        {
            get => _followLatestSn;
            set => SetProperty(ref _followLatestSn, value);
        }

        public bool RadarFollowLatestSn
        {
            get => _radarFollowLatestSn;
            set => SetProperty(ref _radarFollowLatestSn, value);
        }

        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                if (!SetProperty(ref _selectedTabIndex, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(IsLineChartSelected));
                OnPropertyChanged(nameof(IsRadarChartSelected));
                OnPropertyChanged(nameof(IsDataQuerySelected));
                OnPropertyChanged(nameof(IsIncomingCompareSelected));
                OnPropertyChanged(nameof(IsIncomingQuerySelected));
                OnPropertyChanged(nameof(IsDataAnalysisSelected));
                if (value != 5)
                {
                    DataAnalysis.LeavePage();
                }

                if (value == 1)
                {
                    _ = RefreshRadarAsync();
                    _ = RefreshRecentSnAsync();
                }
                else if (value == 3)
                {
                    _ = IncomingCompare.EnterPageAsync();
                }
                else if (value == 5)
                {
                    _ = DataAnalysis.EnterPageAsync();
                }
            }
        }

        /// <summary>状态栏切换：折线页。</summary>
        public bool IsLineChartSelected
        {
            get => _selectedTabIndex == 0;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 0;
                }
            }
        }

        /// <summary>状态栏切换：雷达页。</summary>
        public bool IsRadarChartSelected
        {
            get => _selectedTabIndex == 1;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 1;
                }
            }
        }

        /// <summary>状态栏切换：数据查询页。</summary>
        public bool IsDataQuerySelected
        {
            get => _selectedTabIndex == 2;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 2;
                }
            }
        }

        /// <summary>状态栏切换：入料同心度对比。</summary>
        public bool IsIncomingCompareSelected
        {
            get => _selectedTabIndex == 3;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 3;
                }
            }
        }

        /// <summary>状态栏切换：入料同心度查询。</summary>
        public bool IsIncomingQuerySelected
        {
            get => _selectedTabIndex == 4;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 4;
                }
            }
        }

        /// <summary>状态栏切换：数据分析。</summary>
        public bool IsDataAnalysisSelected
        {
            get => _selectedTabIndex == 5;
            set
            {
                if (value)
                {
                    SelectedTabIndex = 5;
                }
            }
        }

        public string ExportQuerySn
        {
            get => _exportQuerySn;
            set => SetProperty(ref _exportQuerySn, value ?? string.Empty);
        }

        public string ExportStartText
        {
            get => _exportStartText;
            set => SetProperty(ref _exportStartText, value);
        }

        public string ExportEndText
        {
            get => _exportEndText;
            set => SetProperty(ref _exportEndText, value);
        }

        public string ExportStatusText
        {
            get => _exportStatusText;
            private set => SetProperty(ref _exportStatusText, value);
        }

        /// <summary>仅最新批次（相邻间隔&gt;20分钟）；勾选后需再点查询。</summary>
        public bool ExportLatestBatchOnly
        {
            get => _exportLatestBatchOnly;
            set => SetProperty(ref _exportLatestBatchOnly, value);
        }

        public ChartMode SelectedMode
        {
            get => _selectedMode;
            set
            {
                if (SetProperty(ref _selectedMode, value))
                {
                    UpdateAxisEnableFlags();
                    _ = RefreshChartAsync();
                }
            }
        }

        public ChartAxisField SelectedXAxis
        {
            get => _selectedXAxis;
            set
            {
                if (SetProperty(ref _selectedXAxis, value) && SelectedMode == ChartMode.SingleSn)
                {
                    _ = RefreshChartAsync();
                }
            }
        }

        public ChartAxisField SelectedYAxis
        {
            get => _selectedYAxis;
            set
            {
                if (SetProperty(ref _selectedYAxis, value))
                {
                    _ = RefreshChartAsync();
                }
            }
        }

        public DateTime HistoryStart
        {
            get => _historyStart;
            private set => SetProperty(ref _historyStart, value);
        }

        public DateTime HistoryEnd
        {
            get => _historyEnd;
            private set => SetProperty(ref _historyEnd, value);
        }

        public string HistoryStartText
        {
            get => _historyStartText;
            set
            {
                if (SetProperty(ref _historyStartText, value))
                {
                    _useRolling24Hours = false;
                    TryParseHistoryTexts();
                }
            }
        }

        public string HistoryEndText
        {
            get => _historyEndText;
            set
            {
                if (SetProperty(ref _historyEndText, value))
                {
                    _useRolling24Hours = false;
                    TryParseHistoryTexts();
                }
            }
        }

        public double AvgMaxCorrectionCount
        {
            get => _avgMaxCorrectionCount;
            private set => SetProperty(ref _avgMaxCorrectionCount, value);
        }

        public string AvgMaxCorrectionCountText => AvgMaxCorrectionCount.ToString("0.##", DateCulture);

        public string ResetLookbackButtonText => "近" + _options.DefaultLookbackHours + "小时";

        public string ConnectionStatusText
        {
            get => _connectionStatusText;
            private set => SetProperty(ref _connectionStatusText, value);
        }

        public string IpText
        {
            get => _ipText;
            private set => SetProperty(ref _ipText, value);
        }

        public string PortText
        {
            get => _portText;
            private set => SetProperty(ref _portText, value);
        }

        public bool IsConnected
        {
            get => _isConnected;
            private set => SetProperty(ref _isConnected, value);
        }

        public bool XAxisEnabled
        {
            get => _xAxisEnabled;
            private set => SetProperty(ref _xAxisEnabled, value);
        }

        public bool YAxisEnabled
        {
            get => _yAxisEnabled;
            private set => SetProperty(ref _yAxisEnabled, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        public Task InitializeAsync()
        {
            _worker.Start();
            StatusMessage = "PLC 采集已启动";
            _ = RefreshChartAsync();
            _ = RefreshRadarAsync();
            _ = RefreshRecentSnAsync();
            return Task.CompletedTask;
        }

        public async Task ShutdownAsync()
        {
            if (Interlocked.Exchange(ref _shutdown, 1) == 1)
            {
                return;
            }

            await _worker.StopAsync().ConfigureAwait(false);
            _logger.EntryReceived -= OnLogReceived;
            _worker.RecordCollected -= OnRecordCollected;
            _worker.ConnectionStateChanged -= OnConnectionChanged;
            foreach (var choice in RadarStrokeChoices.ToList())
            {
                choice.PropertyChanged -= OnStrokeChoiceChanged;
            }
        }

        private void ResetLast24Hours()
        {
            _useRolling24Hours = true;
            ApplyRollingWindowToTexts();
            _ = RefreshChartAsync();
        }

        private void ApplyRollingWindowToTexts()
        {
            var end = DateTime.Now;
            var start = end.AddHours(-_options.DefaultLookbackHours);
            HistoryStart = start;
            HistoryEnd = end;
            _historyStartText = start.ToString(DateTimeFormat, DateCulture);
            _historyEndText = end.ToString(DateTimeFormat, DateCulture);
            OnPropertyChanged(nameof(HistoryStartText));
            OnPropertyChanged(nameof(HistoryEndText));
        }

        private bool TryParseHistoryTexts()
        {
            if (DateTime.TryParseExact(_historyStartText?.Trim(), DateTimeFormat, DateCulture, DateTimeStyles.None, out var start)
                && DateTime.TryParseExact(_historyEndText?.Trim(), DateTimeFormat, DateCulture, DateTimeStyles.None, out var end))
            {
                HistoryStart = start;
                HistoryEnd = end;
                return true;
            }

            return false;
        }

        private void EnsureTimeWindow()
        {
            if (_useRolling24Hours)
            {
                ApplyRollingWindowToTexts();
            }
            else
            {
                TryParseHistoryTexts();
            }
        }

        private void FollowLatestNow()
        {
            FollowLatestSn = true;
            if (!string.IsNullOrWhiteSpace(CurrentSn))
            {
                SetQuerySnWithoutDisablingFollow(CurrentSn);
                SelectedMode = ChartMode.SingleSn;
                _ = RefreshChartAsync();
            }
        }

        private void RadarFollowLatestNow()
        {
            RadarFollowLatestSn = true;
            if (!string.IsNullOrWhiteSpace(CurrentSn))
            {
                SetRadarQuerySnWithoutDisablingFollow(CurrentSn);
                _ = RefreshRadarAsync();
            }
        }

        private void UpdateAxisEnableFlags()
        {
            XAxisEnabled = SelectedMode == ChartMode.SingleSn;
            YAxisEnabled = true;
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

        private void SetRadarQuerySnWithoutDisablingFollow(string sn)
        {
            _suppressRadarFollowOff = true;
            try
            {
                RadarQuerySn = sn;
            }
            finally
            {
                _suppressRadarFollowOff = false;
            }
        }

        private void OnRecordCollected(object sender, CollectedEventArgs e)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                CurrentSn = e.Record.SN;

                if (SelectedMode == ChartMode.SingleSn)
                {
                    if (FollowLatestSn || string.IsNullOrWhiteSpace(QuerySn))
                    {
                        FollowLatestSn = true;
                        SetQuerySnWithoutDisablingFollow(e.Record.SN);
                        _ = RefreshChartAsync();
                    }
                    else if (string.Equals(QuerySn, e.Record.SN, StringComparison.OrdinalIgnoreCase))
                    {
                        _ = RefreshChartAsync();
                    }
                }
                else if (SelectedMode == ChartMode.History)
                {
                    EnsureTimeWindow();
                    if (e.Record.CollectTime >= HistoryStart && e.Record.CollectTime <= HistoryEnd)
                    {
                        _ = RefreshChartAsync();
                    }
                    else if (_useRolling24Hours)
                    {
                        _ = RefreshChartAsync();
                    }
                }

                if (RadarFollowLatestSn || string.IsNullOrWhiteSpace(RadarQuerySn))
                {
                    RadarFollowLatestSn = true;
                    SetRadarQuerySnWithoutDisablingFollow(e.Record.SN);
                    _ = RefreshRadarAsync();
                }
                else if (string.Equals(RadarQuerySn, e.Record.SN, StringComparison.OrdinalIgnoreCase))
                {
                    _ = RefreshRadarAsync();
                }

                IncomingCompare.OnShapingRecordCollected(e.Record);

                _ = RefreshRecentSnAsync();
            }));
        }

        private void OnConnectionChanged(object sender, ConnectionStateChangedEventArgs e)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                IsConnected = e.IsConnected;
                ConnectionStatusText = e.IsConnected ? "连接成功" : "断开连接";
            }));
        }

        private void OnLogReceived(LogEntry entry)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                LogEntries.Add(entry);
                while (LogEntries.Count > 300)
                {
                    LogEntries.RemoveAt(0);
                }
            }));
        }

        private async Task RefreshChartAsync()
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
                    EnsureTimeWindow();
                    StatusMessage = "正在刷新图表...";

                    AvgMaxCorrectionCount = await _repository
                        .QueryAverageMaxCorrectionCountAsync(HistoryStart, HistoryEnd, CancellationToken.None)
                        .ConfigureAwait(true);
                    OnPropertyChanged(nameof(AvgMaxCorrectionCountText));

                    if (SelectedMode == ChartMode.History)
                    {
                        var records = await _repository.QueryByTimeRangeAsync(HistoryStart, HistoryEnd, CancellationToken.None)
                            .ConfigureAwait(true);
                        PlotModel = _chartBuilder.BuildHistory(records, SelectedYAxis);
                        StatusMessage = "历史图已刷新，共 " + records.Count + " 点；KPI=" + AvgMaxCorrectionCountText;
                    }
                    else
                    {
                        var sn = string.IsNullOrWhiteSpace(QuerySn) ? CurrentSn : QuerySn.Trim();
                        if (string.IsNullOrWhiteSpace(sn))
                        {
                            PlotModel = _chartBuilder.BuildSingleSn(
                                Array.Empty<ShapingRecord>(), SelectedXAxis, SelectedYAxis, string.Empty);
                            StatusMessage = "等待 SN 数据；KPI=" + AvgMaxCorrectionCountText;
                        }
                        else
                        {
                            var records = await _repository.QueryBySnAsync(sn, CancellationToken.None).ConfigureAwait(true);
                            PlotModel = _chartBuilder.BuildSingleSn(records, SelectedXAxis, SelectedYAxis, sn);
                            StatusMessage = "单SN图已刷新，SN=" + sn + "，共 " + records.Count + " 条；KPI=" + AvgMaxCorrectionCountText;
                        }
                    }

                    if (Interlocked.CompareExchange(ref _refreshPending, 0, 1) != 1)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "刷新图表失败");
                StatusMessage = "刷新失败: " + ex.Message;
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private async Task RefreshRadarAsync()
        {
            Interlocked.Exchange(ref _radarPending, 1);
            if (!await _radarLock.WaitAsync(0).ConfigureAwait(true))
            {
                return;
            }

            try
            {
                while (true)
                {
                    Interlocked.Exchange(ref _radarPending, 0);
                    var sn = string.IsNullOrWhiteSpace(RadarQuerySn) ? CurrentSn : RadarQuerySn.Trim();
                    if (string.IsNullOrWhiteSpace(sn))
                    {
                        ReplaceStrokeChoices(Array.Empty<ShapingRecord>());
                        RebuildRadarPlot(string.Empty);
                    }
                    else
                    {
                        var records = await _repository.QueryBySnAsync(sn, CancellationToken.None).ConfigureAwait(true);
                        ReplaceStrokeChoices(records);
                        RebuildRadarPlot(sn);
                    }

                    if (Interlocked.CompareExchange(ref _radarPending, 0, 1) != 1)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "刷新雷达图失败");
                StatusMessage = "雷达刷新失败: " + ex.Message;
            }
            finally
            {
                _radarLock.Release();
            }
        }

        private void ReplaceStrokeChoices(IReadOnlyList<ShapingRecord> records)
        {
            foreach (var old in RadarStrokeChoices.ToList())
            {
                old.PropertyChanged -= OnStrokeChoiceChanged;
            }

            RadarStrokeChoices.Clear();
            var ordered = (records ?? Array.Empty<ShapingRecord>())
                .OrderBy(r => r.CollectTime)
                .ThenBy(r => r.Id)
                .ToList();

            for (var i = 0; i < ordered.Count; i++)
            {
                var record = ordered[i];
                var choice = new RadarStrokeChoice(i + 1, record, isSelected: true);
                choice.PropertyChanged += OnStrokeChoiceChanged;
                RadarStrokeChoices.Add(choice);
            }
        }

        private void OnStrokeChoiceChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressStrokeRebuild)
            {
                return;
            }

            if (e.PropertyName == nameof(RadarStrokeChoice.IsSelected))
            {
                var sn = string.IsNullOrWhiteSpace(RadarQuerySn) ? CurrentSn : RadarQuerySn.Trim();
                RebuildRadarPlot(sn);
            }
        }

        private void DeselectAllRadarStrokes()
        {
            if (RadarStrokeChoices.Count == 0)
            {
                return;
            }

            _suppressStrokeRebuild = true;
            try
            {
                foreach (var choice in RadarStrokeChoices)
                {
                    choice.IsSelected = false;
                }
            }
            finally
            {
                _suppressStrokeRebuild = false;
            }

            var sn = string.IsNullOrWhiteSpace(RadarQuerySn) ? CurrentSn : RadarQuerySn.Trim();
            RebuildRadarPlot(sn);
        }

        private void SelectFirstLastRadarStrokes()
        {
            if (RadarStrokeChoices.Count == 0)
            {
                return;
            }

            _suppressStrokeRebuild = true;
            try
            {
                for (var i = 0; i < RadarStrokeChoices.Count; i++)
                {
                    var select = i == 0 || i == RadarStrokeChoices.Count - 1;
                    RadarStrokeChoices[i].IsSelected = select;
                }
            }
            finally
            {
                _suppressStrokeRebuild = false;
            }

            var sn = string.IsNullOrWhiteSpace(RadarQuerySn) ? CurrentSn : RadarQuerySn.Trim();
            RebuildRadarPlot(sn);
        }

        private void RebuildRadarPlot(string sn)
        {
            var strokes = RadarStrokeChoices.Select(c => new RadarStrokeSeries
            {
                StrokeIndex = c.StrokeIndex,
                CollectTime = c.CollectTime,
                Points = c.Points,
                IsVisible = c.IsSelected,
                EccentricX = c.EccentricX,
                EccentricY = c.EccentricY,
                EccentricD = c.EccentricD
            }).ToList();

            // 共用勾选：12 点与 6 点对径差同时显隐同一笔
            RadarPlotModel = _radarBuilder.Build12(sn, strokes, _options.Radar12RefMin, _options.Radar12RefMax);
            RadarPairPlotModel = _radarBuilder.Build6(sn, strokes, _options.Radar6RefMin, _options.Radar6RefMax);
        }

        private async Task RefreshRecentSnAsync()
        {
            try
            {
                var items = await _repository.QueryLatestDistinctSnAsync(_options.RecentSnCount, CancellationToken.None).ConfigureAwait(true);
                RecentSnItems.Clear();
                foreach (var item in items)
                {
                    RecentSnItems.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "刷新最新SN列表失败");
            }
        }

        private Task LoadRecentSnAsync(RecentSnItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.SN))
            {
                return Task.CompletedTask;
            }

            RadarFollowLatestSn = false;
            RadarQuerySn = item.SN;
            SelectedTabIndex = 1;
            return RefreshRadarAsync();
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

        private bool CanExportToExcel()
        {
            return ExportRows != null && ExportRows.Count > 0;
        }

        private async Task QueryExportDataAsync()
        {
            if (!ExportQueryCriteria.TryResolve(
                    ExportQuerySn,
                    ExportStartText,
                    ExportEndText,
                    DateCulture,
                    DateTimeFormat,
                    out var snOrNull,
                    out var start,
                    out var end,
                    out var error))
            {
                ExportStatusText = error;
                StatusMessage = error;
                return;
            }

            if (!await _exportLock.WaitAsync(0).ConfigureAwait(true))
            {
                ExportStatusText = "正在查询，请稍候…";
                return;
            }

            try
            {
                ExportStatusText = "查询中…";
                var records = await _repository
                    .QueryForExportAsync(snOrNull, start, end, CancellationToken.None)
                    .ConfigureAwait(true);
                var rawCount = records.Count;
                if (ExportLatestBatchOnly)
                {
                    records = LatestBatchFilter.KeepLatestBatchPerSn(records);
                }

                var rows = ExportRowMapper.FromRecords(records);

                ExportRows.Clear();
                foreach (var row in rows)
                {
                    ExportRows.Add(row);
                }

                ExportToExcelCommand.NotifyCanExecuteChanged();
                if (ExportLatestBatchOnly && rawCount != ExportRows.Count)
                {
                    ExportStatusText = "共 " + ExportRows.Count + " 条（仅最新批次，原始 " + rawCount + " 条）";
                }
                else
                {
                    ExportStatusText = "共 " + ExportRows.Count + " 条";
                }

                StatusMessage = "数据查询完成: " + ExportRows.Count + " 条";
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "数据查询失败");
                ExportStatusText = "查询失败: " + ex.Message;
                StatusMessage = ExportStatusText;
            }
            finally
            {
                _exportLock.Release();
            }
        }

        private async Task ExportToExcelAsync()
        {
            if (ExportRows.Count == 0)
            {
                ExportStatusText = "没有可导出的数据，请先查询。";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                FileName = "整形数据_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", DateCulture) + ".xlsx",
                AddExtension = true,
                OverwritePrompt = true
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var path = dialog.FileName;
            var snapshot = ExportRows.ToList();
            try
            {
                ExportStatusText = "正在导出…";
                await Task.Run(() => _excelExport.Export(snapshot, path)).ConfigureAwait(true);
                ExportStatusText = "已导出 " + snapshot.Count + " 条 → " + path;
                StatusMessage = "Excel 导出完成";
                _logger.Info("Excel 导出: " + snapshot.Count + " 条 → " + path);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Excel 导出失败");
                ExportStatusText = "导出失败: " + ex.Message;
                StatusMessage = ExportStatusText;
            }
        }
    }

    public sealed class RadarStrokeChoice : ObservableObject
    {
        private bool _isSelected;

        public RadarStrokeChoice(int strokeIndex, ShapingRecord record, bool isSelected)
        {
            StrokeIndex = strokeIndex;
            RecordId = record.Id;
            CollectTime = record.CollectTime;
            Points = record.Points ?? new decimal[12];
            if (EccentricityXyCalculator.TryComputeDecimal(Points, out var ex, out var ey, out var ed))
            {
                EccentricX = ex;
                EccentricY = ey;
                EccentricD = ed;
            }
            else
            {
                EccentricX = record.EccentricX;
                EccentricY = record.EccentricY;
                EccentricD = record.EccentricD ?? EccentricityXyCalculator.ComputeOffsetDiameter(record.EccentricX, record.EccentricY);
            }

            _isSelected = isSelected;
            Label = strokeIndex.ToString();
        }

        public int StrokeIndex { get; }
        public long RecordId { get; }
        public DateTime CollectTime { get; }
        public decimal[] Points { get; }
        public decimal? EccentricX { get; }
        public decimal? EccentricY { get; }
        public decimal? EccentricD { get; }
        public string Label { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    public sealed class AxisChoice
    {
        public AxisChoice(ChartAxisField field, string displayName)
        {
            Field = field;
            DisplayName = displayName;
        }

        public ChartAxisField Field { get; }
        public string DisplayName { get; }
    }

    public sealed class ModeChoice
    {
        public ModeChoice(ChartMode mode, string displayName)
        {
            Mode = mode;
            DisplayName = displayName;
        }

        public ChartMode Mode { get; }
        public string DisplayName { get; }
    }
}
