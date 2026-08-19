using PrintService.Tray;

namespace PrintService;

internal static class Program
{
    private const string MutexName = "Global\\PrintService.Tray.SingleInstance";

    [STAThread]
    private static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Config.AppLog.Error("UI thread exception", e.Exception);
            MessageBox.Show(e.Exception.Message, "Print Service", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                Config.AppLog.Error("Unhandled exception", ex);
            }
        };

        try
        {
            using var mutex = new Mutex(true, MutexName, out var created);
            if (!created)
            {
                MessageBox.Show(
                    "Print Service is already running in the notification area.",
                    "Print Service",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new PrintTrayApplicationContext());
        }
        catch (Exception ex)
        {
            Config.AppLog.Error("Startup failed", ex);
            MessageBox.Show(ex.Message, "Print Service", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
