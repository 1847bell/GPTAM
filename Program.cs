namespace GPTAM;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GPTAccountManager");
        using var window = new MainWindow(new AccountStore(Path.Combine(folder, "accounts.db")));
        Application.Run(window);
    }
}
