using System.Windows;
using AdminPanel.ViewModels;

namespace AdminPanel;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new AdminViewModel(App.Database);
    }
}