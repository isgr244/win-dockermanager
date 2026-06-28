using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;
using DockerManager.Services;

namespace DockerManager.Views.Settings;

public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private WslSettingsNavItem? _wslItem;

    public event Action? Saved;

    // ピッカーが閉じた後に設定ウィンドウを最前面に戻す
    public Action? ActivateWindow { get; set; }

    public ObservableCollection<SettingsNavItemBase> NavItems { get; } = [];

    [ObservableProperty]
    private SettingsNavItemBase? _selectedNavItem;

    // ── カスタムボタンの上下移動コマンドの有効/無効 ──
    public bool CanMoveUp => SelectedNavItem is CustomButtonNavItem cn
        && NavItems.IndexOf(cn) > 0
        && NavItems[NavItems.IndexOf(cn) - 1] is CustomButtonNavItem;

    public bool CanMoveDown => SelectedNavItem is CustomButtonNavItem cn
        && NavItems.IndexOf(cn) < NavItems.Count - 1
        && NavItems[NavItems.IndexOf(cn) + 1] is CustomButtonNavItem;

    public bool CanRemove => SelectedNavItem?.IsRemovable == true;

    public SettingsViewModel(AppSettings settings)
    {
        _settings = settings;
        BuildNavItems();
        SelectedNavItem = _wslItem;
    }

    private void BuildNavItems()
    {
        NavItems.Clear();

        // WSL設定（スキャンフォルダを含む）
        _wslItem = new WslSettingsNavItem(
            _settings.WslDistribution,
            _settings.WslDockerPath,
            _settings.ScanFolders);
        NavItems.Add(_wslItem);

        NavItems.Add(new NavHeaderItem("システムボタン"));
        foreach (var (id, def) in new[] { ("start", "起動"), ("stop", "停止"), ("restart", "再起動"), ("logs", "ログ"), ("editinfo", "情報編集"), ("explorer", "エクスプローラー"), ("terminal", "ターミナル") })
        {
            var cfg = _settings.GetSystemButton(id);
            NavItems.Add(new SystemButtonNavItem(id, def, cfg.Label, cfg.IsVisible));
        }

        NavItems.Add(new NavHeaderItem("カスタムボタン"));
        foreach (var btn in _settings.CustomButtons)
            NavItems.Add(new CustomButtonNavItem(btn, PickIconAsync));
    }

    partial void OnSelectedNavItemChanged(SettingsNavItemBase? value)
    {
        // ヘッダー選択時は次の非ヘッダー項目に飛ぶ
        if (value?.IsHeader == true)
        {
            var idx = NavItems.IndexOf(value);
            for (int i = idx + 1; i < NavItems.Count; i++)
            {
                if (!NavItems[i].IsHeader) { SelectedNavItem = NavItems[i]; return; }
            }
            SelectedNavItem = null;
        }
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
        OnPropertyChanged(nameof(CanRemove));
    }

    // ── カスタムボタン操作 ──

    [RelayCommand]
    private void AddCustomButton()
    {
        var model = new CustomButton { Label = "新しいボタン" };
        var item = new CustomButtonNavItem(model, PickIconAsync);
        NavItems.Add(item);
        SelectedNavItem = item;
    }

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void RemoveSelected()
    {
        if (SelectedNavItem is not CustomButtonNavItem cn) return;
        var idx = NavItems.IndexOf(cn);
        NavItems.Remove(cn);
        for (int i = Math.Min(idx, NavItems.Count - 1); i >= 0; i--)
        {
            if (!NavItems[i].IsHeader) { SelectedNavItem = NavItems[i]; return; }
        }
        SelectedNavItem = null;
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp()
    {
        if (SelectedNavItem is not CustomButtonNavItem) return;
        var idx = NavItems.IndexOf(SelectedNavItem!);
        if (idx > 0 && NavItems[idx - 1] is CustomButtonNavItem)
        {
            NavItems.Move(idx, idx - 1);
            OnPropertyChanged(nameof(CanMoveUp));
            OnPropertyChanged(nameof(CanMoveDown));
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown()
    {
        if (SelectedNavItem is not CustomButtonNavItem) return;
        var idx = NavItems.IndexOf(SelectedNavItem!);
        if (idx < NavItems.Count - 1 && NavItems[idx + 1] is CustomButtonNavItem)
        {
            NavItems.Move(idx, idx + 1);
            OnPropertyChanged(nameof(CanMoveUp));
            OnPropertyChanged(nameof(CanMoveDown));
        }
    }

    // ── 保存 / キャンセル ──

    [RelayCommand]
    private void Save()
    {
        if (_wslItem is not null)
        {
            _settings.ScanFolders      = [.. _wslItem.ScanFolders];
            _settings.WslDistribution  = _wslItem.WslDistribution.Trim();
            _settings.WslDockerPath    = _wslItem.WslDockerPath.Trim();
            DockerService.WslDistribution = _settings.WslDistribution;
            DockerService.WslDockerPath   = _settings.WslDockerPath;
        }

        _settings.SystemButtons = [.. NavItems.OfType<SystemButtonNavItem>().Select(n => new SystemButtonConfig
        {
            Id = n.Id, Label = n.Label, IsVisible = n.IsVisible,
        })];

        foreach (var cn in NavItems.OfType<CustomButtonNavItem>())
            cn.ApplyToModel();
        _settings.CustomButtons = [.. NavItems.OfType<CustomButtonNavItem>().Select(n => n.Model)];

        _settings.Save();
        Saved?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Saved?.Invoke();

    // ── フォルダ / ファイルピッカー ──

    private async Task<string?> PickFolderAsync()
    {
        var topLevel = GetTopLevel();
        if (topLevel is null) return null;
        var result = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "フォルダを選択", AllowMultiple = false });
        ActivateWindow?.Invoke();
        return result.Count > 0 ? result[0].Path.LocalPath : null;
    }

    // WSL UNC パス起点でフォルダを開く（返値は UNC or ローカルパス → WslSettingsNavItem で変換）
    private async Task<string?> PickFolderFromUncAsync(string _startUnc)
    {
        var topLevel = GetTopLevel();
        if (topLevel is null) return null;

        IStorageFolder? startFolder = null;
        try
        {
            // Avalonia は file:// URI で UNC パスを扱う: file:////wsl$/Ubuntu/
            var unc = _startUnc.Replace('\\', '/').TrimStart('/');
            startFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(
                new Uri($"file:////{unc}"));
        }
        catch { }

        var result = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = $"WSL スキャンフォルダを選択（\\\\wsl$\\... を参照）",
                AllowMultiple = false,
                SuggestedStartLocation = startFolder,
            });
        ActivateWindow?.Invoke();
        return result.Count > 0 ? result[0].Path.LocalPath : null;
    }

    private async Task<string?> PickIconAsync()
    {
        var topLevel = GetTopLevel();
        if (topLevel is null) return null;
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
        ActivateWindow?.Invoke();
        return result.Count > 0 ? result[0].Path.LocalPath : null;
    }

    private static TopLevel? GetTopLevel()
    {
        var app = Avalonia.Application.Current!.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        return TopLevel.GetTopLevel(app?.MainWindow);
    }
}
