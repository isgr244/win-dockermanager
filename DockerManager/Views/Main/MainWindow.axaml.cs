using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DockerManager.Views.Main;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    private void OnCustomButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn
            && btn.Tag is CustomButtonViewModel cbVm
            && DataContext is MainViewModel vm)
        {
            vm.ExecuteCustomButton(cbVm);
        }
    }
}
