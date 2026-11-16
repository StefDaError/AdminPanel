using System;
using System.IO;
using System.Text;

namespace AdminPanel;

public static class Logger
{
    private static readonly object _lock = new object();
    private static string _logDir;

    public static string LogDirectory => _logDir;

    public static void Init()
    {
        string exeDir = AppContext.BaseDirectory;
        if (CanWrite(exeDir))
        {
            _logDir = exeDir;
        }
        else
        {
            _logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AdminPanel", "logs");
            Directory.CreateDirectory(_logDir);
        }

        // Глобальные перехватчики
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogError("UnhandledException", e.ExceptionObject as Exception);

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogError("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        Log($"=== Старт AdminPanel. Папка логов: {_logDir} ===");
    }

    public static void Log(string message) => Write("INFO", message, null);
    public static void LogWarn(string message) => Write("WARN", message, null);
    public static void LogError(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (_logDir == null) Init();
        try
        {
            lock (_lock)
            {
                string file = Path.Combine(_logDir!, $"admin_panel_{DateTime.Now:yyyy-MM-dd}.txt");
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append("] [").Append(level).Append("] ").Append(message);
                if (ex != null)
                    sb.Append(Environment.NewLine)
                      .Append("    ").Append(ex.GetType().FullName).Append(": ").Append(ex.Message)
                      .Append(Environment.NewLine).Append(ex.StackTrace);
                sb.AppendLine();
                File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { /* логирование не должно ронять приложение */ }
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".write_test_" + Guid.NewGuid());
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}