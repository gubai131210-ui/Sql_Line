using System.Windows;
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
            Closing += (s, e) =>
            {
                // 不在 Closing 里 await，避免和 App.OnExit 重复等待；OnExit 负责 Shutdown
            };
        }
    }
}
