using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using CrdlGui.Services;

namespace CrdlGui;

/// <summary>
/// Application entry point. Installs handlers for both UI and background
/// exceptions so an unexpected failure is logged to disk and surfaced to the
/// user instead of closing the window silently.
/// </summary>
public partial class App : Application
{
    private static readonly object CrashLogLock = new();
    private static int _showingError;

    public static string CrashLogPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CrdlGui",
            "crash.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobservedTask;
        base.OnStartup(e);
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var logPath = WriteCrashLog("DispatcherUnhandledException", e.Exception);
        ShowErrorOnce(e.Exception, logPath);
        e.Handled = true;
    }

    private void OnDomainUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        var logPath = WriteCrashLog(
            $"AppDomain.UnhandledException (terminating={e.IsTerminating})",
            ex,
            ex is null ? e.ExceptionObject?.ToString() : null);

        if (ex is not null)
            ShowErrorOnce(ex, logPath);
    }

    private void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    public static string? WriteCrashLog(string source, Exception? ex, string? fallback = null)
    {
        try
        {
            var path = CrashLogPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var body = ex?.ToString() ?? fallback ?? "(no exception details)";
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {source}{Environment.NewLine}{body}{Environment.NewLine}{new string('-', 72)}{Environment.NewLine}";
            lock (CrashLogLock)
            {
                File.AppendAllText(path, entry);
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static void ShowErrorOnce(Exception ex, string? logPath)
    {
        if (Interlocked.Exchange(ref _showingError, 1) != 0) return;
        try
        {
            var suffix = string.IsNullOrEmpty(logPath)
                ? ""
                : $"{Environment.NewLine}{Environment.NewLine}{Loc.Instance["Dialog.CrashSavedAt"]}{Environment.NewLine}{logPath}";
            MessageBox.Show(
                ex.Message + suffix,
                Loc.Instance["Dialog.CrashTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Ignore secondary UI errors while reporting a crash.
        }
        finally
        {
            Interlocked.Exchange(ref _showingError, 0);
        }
    }
}
