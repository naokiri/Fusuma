using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Fusuma;

public partial class App : Application
{
    /// <summary>エラーの記録先。別の設定ファイルを使うときは、その設定ファイルと同じフォルダに置く。</summary>
    public static string ErrorLogPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Fusuma", "error.log");

    private bool _showingError;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 想定外の例外を最後に受け止める。ログに残し、画面の処理で起きたものはメッセージを出して動作を続ける
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteLog("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            // 画面以外のスレッドで起きた例外はアプリの終了を止められないので、せめてログに残す
            WriteLog("UnhandledException", args.ExceptionObject as Exception);
        };

        base.OnStartup(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteLog("DispatcherUnhandledException", e.Exception);
        e.Handled = true;

        // 同じ失敗が続けて起きたときに、メッセージが何枚も重ならないようにする
        if (_showingError) return;
        _showingError = true;
        try
        {
            MessageBox.Show(
                $"予期しないエラーが発生しました。\n\n{e.Exception.Message}\n\n詳細は次のファイルに記録しました:\n{ErrorLogPath}",
                "Fusuma", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _showingError = false;
        }
    }

    public static void WriteLog(string kind, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
            File.AppendAllText(ErrorLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {kind}\n{exception}\n\n");
        }
        catch
        {
            // ログを書けなくても何もしない
        }
    }
}
