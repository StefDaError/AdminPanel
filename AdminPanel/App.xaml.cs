using System.Windows;
using AdminPanel.Database;

namespace AdminPanel;

public partial class App : Application
{
    public static DatabaseService Database { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Logger.Init();

        base.OnStartup(e);

        try
        {
            SQLitePCL.Batteries_V2.Init();
            Logger.Log("SQLitePCL инициализирован.");

            Database = new DatabaseService();
            Database.Initialize();

            var mainWindow = new MainWindow();
            mainWindow.Show();
            Logger.Log("Главное окно открыто.");
        }
        catch (Exception ex)
        {
            Logger.LogError("Критическая ошибка при старте приложения", ex);
            MessageBox.Show($"Не удалось запустить приложение:\n{ex.Message}",
                "Критическая ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}