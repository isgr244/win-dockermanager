using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;

namespace DockerManager.Views.Settings;

public partial class CustomButtonEditorViewModel : ObservableObject
{
    public event Action? Saved;
    public event Action? Cancelled;

    // 編集対象（nullなら新規）
    public CustomButton? Target { get; }

    [ObservableProperty]
    private string _label = "ボタン";

    [ObservableProperty]
    private string _iconPath = "";

    [ObservableProperty]
    private string _commands = "";

    public bool IsIconValid => File.Exists(IconPath);

    public CustomButtonEditorViewModel(CustomButton? target = null)
    {
        Target = target;
        if (target is not null)
        {
            Label = target.Label;
            IconPath = target.IconPath;
            Commands = target.Commands;
        }
    }

    partial void OnIconPathChanged(string value)
    {
        OnPropertyChanged(nameof(IsIconValid));
    }

    [RelayCommand]
    private async Task BrowseIconAsync()
    {
        var app = Avalonia.Application.Current!
            .ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var topLevel = TopLevel.GetTopLevel(app?.MainWindow);
        if (topLevel is null) return;

        var result = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "アイコン画像を選択",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("画像ファイル") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.ico", "*.bmp"] },
                new FilePickerFileType("すべてのファイル") { Patterns = ["*.*"] },
            ],
        });

        if (result.Count > 0)
            IconPath = result[0].Path.LocalPath;
    }

    [RelayCommand]
    private void ClearIcon() => IconPath = "";

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Label)) return;
        Saved?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Cancelled?.Invoke();

    public CustomButton ToModel()
    {
        var btn = Target ?? new CustomButton { Id = Guid.NewGuid().ToString() };
        btn.Label = Label.Trim();
        btn.IconPath = IconPath.Trim();
        btn.Commands = Commands;
        return btn;
    }
}
