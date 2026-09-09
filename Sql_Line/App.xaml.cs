using System;
using System.Windows;
using MESApiSource;
using Microsoft.Extensions.DependencyInjection;
using Sql_Line.Helpers;
using Sql_Line.Infrastructure.Logging;
using Sql_Line.Infrastructure.Persistence;
using Sql_Line.Infrastructure.Plc;
using Sql_Line.Models;
using Sql_Line.Services;
using Sql_Line.ViewModels;

namespace Sql_Line
{
    public partial class App : Application
    {
        private ServiceProvider _services;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                var options = AppOptionsLoader.Load();
                var services = new ServiceCollection();
                services.AddSingleton(options);
                services.AddSingleton<IAppLogger, AppLogger>();
                services.AddSingleton<IPlcClient, ModbusPlcClient>();
                services.AddSingleton<IShapingRecordRepository, ShapingRecordRepository>();
                services.AddSingleton<ISnMesProfileRepository, SnMesProfileRepository>();
                services.AddSingleton<ImesFunction>(sp =>
                    new MESWebController(options.MesFactory, options.MesEmpNo));
                services.AddSingleton<MesTongxinDifferenceService>();
                services.AddSingleton<IMesSyncCoordinator, MesSyncCoordinator>();
                services.AddSingleton<PlcPollingWorker>();
                services.AddSingleton<IncomingCompareViewModel>();
                services.AddSingleton<IncomingQueryViewModel>();
                services.AddSingleton<DataAnalysisViewModel>();
                services.AddSingleton<MainViewModel>();

                _services = services.BuildServiceProvider();
                var window = new MainWindow(_services.GetRequiredService<MainViewModel>());
                MainWindow = window;
                window.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：" + ex.Message, "Sql_Line", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        protected override async void OnExit(ExitEventArgs e)
        {
            if (_services != null)
            {
                try
                {
                    var vm = _services.GetService<MainViewModel>();
                    if (vm != null)
                    {
                        await vm.ShutdownAsync();
                    }
                }
                catch
                {
                    // ignore
                }

                _services.Dispose();
            }

            base.OnExit(e);
        }
    }
}
