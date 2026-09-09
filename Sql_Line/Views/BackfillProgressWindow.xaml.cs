using System;
using System.Windows;

namespace Sql_Line.Views
{
    public partial class BackfillProgressWindow : Window
    {
        private bool _cancelOnClose = true;

        public BackfillProgressWindow()
        {
            InitializeComponent();
            Closing += OnClosing;
        }

        public event Action CancelRequested;

        public void Report(int done, int total, string currentSn)
        {
            if (total <= 0)
            {
                ProgressBar.IsIndeterminate = true;
                ProgressBar.Value = 0;
                CountText.Text = "准备中…";
            }
            else
            {
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Maximum = total;
                ProgressBar.Value = Math.Max(0, Math.Min(done, total));
                CountText.Text = "已处理 " + done + " / " + total + " SN";
            }

            CurrentSnText.Text = string.IsNullOrWhiteSpace(currentSn)
                ? string.Empty
                : "当前：" + currentSn;
        }

        public void MarkCompleted(int eventCount)
        {
            _cancelOnClose = false;
            ProgressBar.IsIndeterminate = false;
            if (ProgressBar.Maximum > 0)
            {
                ProgressBar.Value = ProgressBar.Maximum;
            }

            CountText.Text = "完成，事件数≈" + eventCount;
            CurrentSnText.Text = string.Empty;
            CancelButton.IsEnabled = false;
        }

        public void MarkFailed(string message)
        {
            _cancelOnClose = false;
            CountText.Text = "失败：" + (message ?? string.Empty);
            CancelButton.IsEnabled = false;
        }

        private void CancelButton_OnClick(object sender, RoutedEventArgs e)
        {
            CancelButton.IsEnabled = false;
            CountText.Text = "正在取消…";
            CancelRequested?.Invoke();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_cancelOnClose)
            {
                CancelRequested?.Invoke();
            }
        }
    }
}
