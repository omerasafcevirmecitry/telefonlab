namespace TelefonLab;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception);
        Application.Run(new MainForm());
    }

    private static void ShowError(Exception? exception)
    {
        var message = exception?.Message ?? "Bilinmeyen hata.";
        try
        {
            MessageBox.Show(
                message + Environment.NewLine + Environment.NewLine +
                "Ayrıntı için: " + exception,
                "TelefonLab — Beklenmeyen hata",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
            // Mesaj penceresi açılamıyorsa yapılacak bir şey yok.
        }
    }
}
