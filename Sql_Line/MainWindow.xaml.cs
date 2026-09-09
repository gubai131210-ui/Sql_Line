using System.Windows;
using System.Windows.Input;
using Sql_Line.ViewModels;

namespace Sql_Line
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _viewModel;

        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = _viewModel;
            Loaded += async (s, e) => await _viewModel.InitializeAsync();
            PreviewKeyDown += MainWindow_OnPreviewKeyDown;
            Closing += (s, e) =>
            {
                // 不在 Closing 里 await，避免和 App.OnExit 重复等待；OnExit 负责 Shutdown
            };
        }

        private void MainWindow_OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (_viewModel?.DataAnalysis == null || !_viewModel.DataAnalysis.IsFullscreenVisible) return;
            _viewModel.DataAnalysis.ExitFullscreen();
            e.Handled = true;
        }

        private void AnalysisChart_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel?.DataAnalysis == null) return;
            var tag = (sender as FrameworkElement)?.Tag;
            if (tag == null) return;
            if (!int.TryParse(tag.ToString(), out var index) || index < 1 || index > 6) return;
            _viewModel.DataAnalysis.EnterFullscreen(index);
            e.Handled = true;
        }
    }
}
