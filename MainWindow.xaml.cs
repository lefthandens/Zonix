using System.Windows;
using Zonix.ViewModels;

namespace Zonix;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        StateChanged += (_, _) => viewModel.SetWindowVisible(WindowState != WindowState.Minimized);
    }
}
