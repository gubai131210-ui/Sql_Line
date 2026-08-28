using System;
using Sql_Line.Models;

namespace Sql_Line.Infrastructure.Logging
{
    public interface IAppLogger
    {
        event Action<LogEntry> EntryReceived;
        void Info(string message);
        void Warn(string message);
        void Error(string message);
        void Error(Exception ex, string message);
    }

    public sealed class AppLogger : IAppLogger
    {
        private readonly NLog.Logger _logger = NLog.LogManager.GetCurrentClassLogger();

        public event Action<LogEntry> EntryReceived;

        public void Info(string message) => Write("INFO", message, null);
        public void Warn(string message) => Write("WARN", message, null);
        public void Error(string message) => Write("ERROR", message, null);

        public void Error(Exception ex, string message)
        {
            Write("ERROR", message + " | " + ex.Message, ex);
        }

        private void Write(string level, string message, Exception ex)
        {
            if (ex != null)
            {
                _logger.Error(ex, message);
            }
            else if (level == "WARN")
            {
                _logger.Warn(message);
            }
            else if (level == "ERROR")
            {
                _logger.Error(message);
            }
            else
            {
                _logger.Info(message);
            }

            EntryReceived?.Invoke(new LogEntry(DateTime.Now, level, message));
        }
    }
}
