using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;

namespace DockerManager.Views.Console;

public partial class ConsoleViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public string Title { get; }

    [ObservableProperty]
    private string _text = string.Empty;

    private readonly System.Text.StringBuilder _sb = new();

    [ObservableProperty]
    private bool _isRunning = true;

    [ObservableProperty]
    private string _exitMessage = string.Empty;

    public ConsoleViewModel(string title, ComposeProject? project,
        System.Collections.Generic.IAsyncEnumerable<string> stream)
    {
        Title = title;
        _cts = new CancellationTokenSource();
        _ = RunAsync(stream, _cts.Token);
    }

    private async Task RunAsync(System.Collections.Generic.IAsyncEnumerable<string> stream, CancellationToken ct)
    {
        try
        {
            await foreach (var line in stream.WithCancellation(ct))
            {
                var captured = line;
                Dispatcher.UIThread.Post(() =>
                {
                    _sb.AppendLine(captured);
                    Text = _sb.ToString();
                });
            }
            Dispatcher.UIThread.Post(() => ExitMessage = "✓ 完了");
        }
        catch (System.OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() => ExitMessage = "キャンセルされました");
        }
        catch (System.Exception ex)
        {
            Dispatcher.UIThread.Post(() => ExitMessage = $"エラー: {ex.Message}");
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsRunning = false);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
