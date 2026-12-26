namespace TypoSwitch;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            if (!SingleInstance.TryLock())
            {
                if (!SingleInstance.ActivateExisting())
                {
                    System.Windows.Forms.MessageBox.Show(
                        "Turbo Switcher уже запущен.",
                        "Turbo Switcher",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
                return;
            }

            InstallCrashHandlers();
            AppLog.Info($"Запуск {AppVersion.Display}");

            ApplicationConfiguration.Initialize();
            Application.Run(new TrayApplication());
            AppLog.Info("Выход");
        }
        catch (Exception ex)
        {
            AppLog.Error("Turbo Switcher не смог запуститься", ex);
            TryWriteStartupError(ex);

            System.Windows.Forms.MessageBox.Show(
                $"Turbo Switcher не смог запуститься.\n\n{ex.Message}\n\nПожалуйста, пришлите файлы:\n{AppLog.FilePath}\n{AppConfig.FilePath.Replace("config.json", "startup_error.txt")}",
                "Turbo Switcher",
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Error);
        }
    }

    private static void InstallCrashHandlers()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            AppLog.Error("Необработанная ошибка интерфейса", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("Необработанная ошибка", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Необработанная ошибка фоновой задачи", e.Exception);
            e.SetObserved();
        };
    }

    private static void TryWriteStartupError(Exception ex)
    {
        try
        {
            var dir = AppConfig.DirectoryPath;
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "startup_error.txt");
            System.IO.File.WriteAllText(path, ex.ToString());
        }
        catch
        {
            // ignore logging failures
        }
    }
}
