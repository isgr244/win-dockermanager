using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DockerManager.Views.Console;

public partial class ConsoleWindow : Window
{
    public ConsoleWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ConsoleViewModel vm)
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ConsoleViewModel.Text))
                    Scroller.ScrollToEnd();
            };
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(System.EventArgs e)
    {
        (DataContext as ConsoleViewModel)?.Dispose();
        base.OnClosed(e);
    }
}
