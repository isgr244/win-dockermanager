// MainViewModel.cs
// メイン画面の ViewModel。プロジェクト一覧の管理・操作コマンドを担う。
// ────────────────────────────────────────────────────────────────
// 主要な責務:
//   1. スキャン: FolderScanner でプロジェクトを検出 → Projects に反映
//   2. 孤立プロジェクト検出: docker ps -a のラベルを利用してスキャン対象外プロジェクトを特定
//      → バックグラウンドで取得し、見つかれば末尾に追加（スキャン表示をブロックしない）
//   3. 状態ポーリング: StatusPoller が 10 秒間隔で各プロジェクトの状態を更新
//   4. コマンド実行: 起動/停止/再起動/ログ/削除 → ConsoleWindow でストリーミング表示
//   5. Docker 状態監視: 15 秒間隔で docker info を実行してステータスバーに反映
// ────────────────────────────────────────────────────────────────

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;
using DockerManager.Services;

namespace DockerManager.Views.Main;

public partial class MainViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly StatusPoller _poller = new();
    private CancellationTokenSource? _dockerCheckCts;
    private Settings.SettingsDialog? _settingsDialog;  // 設定ダイアログは最大1枚

    [ObservableProperty] private ObservableCollection<ProjectViewModel> _projects = [];
    [ObservableProperty] private ProjectViewModel? _selectedProject;
    [ObservableProperty] private string _statusMessage = "準備完了";
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private ObservableCollection<ServiceInfoViewModel> _selectedServices = [];
    [ObservableProperty] private bool _isLoadingServices;
    [ObservableProperty] private DockerDesktopStatus _dockerDesktopStatus = DockerDesktopStatus.Unknown;
    [ObservableProperty] private ObservableCollection<CustomButtonViewModel> _customButtons = [];

    // ── システムボタン（設定画面で表示/非表示・ラベルを変更可能） ──

    public string BtnStartLabel      => _settings.GetSystemButton("start").Label;
    public bool   BtnStartVisible    => _settings.GetSystemButton("start").IsVisible;
    public string BtnStopLabel       => _settings.GetSystemButton("stop").Label;
    public bool   BtnStopVisible     => _settings.GetSystemButton("stop").IsVisible;
    public string BtnRestartLabel    => _settings.GetSystemButton("restart").Label;
    public bool   BtnRestartVisible  => _settings.GetSystemButton("restart").IsVisible;
    public string BtnLogsLabel       => _settings.GetSystemButton("logs").Label;
    public bool   BtnLogsVisible     => _settings.GetSystemButton("logs").IsVisible;
    public string BtnEditInfoLabel   => _settings.GetSystemButton("editinfo").Label;
    public bool   BtnEditInfoVisible => _settings.GetSystemButton("editinfo").IsVisible;
    public string BtnExplorerLabel   => _settings.GetSystemButton("explorer").Label;
    public bool   BtnExplorerVisible => _settings.GetSystemButton("explorer").IsVisible;
    public string BtnTerminalLabel   => _settings.GetSystemButton("terminal").Label;
    public bool   BtnTerminalVisible => _settings.GetSystemButton("terminal").IsVisible;

    /// <summary>設定変更後にすべてのシステムボタンプロパティを再通知する。</summary>
    private void NotifySystemButtonsChanged()
    {
        OnPropertyChanged(nameof(BtnStartLabel));    OnPropertyChanged(nameof(BtnStartVisible));
        OnPropertyChanged(nameof(BtnStopLabel));     OnPropertyChanged(nameof(BtnStopVisible));
        OnPropertyChanged(nameof(BtnRestartLabel));  OnPropertyChanged(nameof(BtnRestartVisible));
        OnPropertyChanged(nameof(BtnLogsLabel));     OnPropertyChanged(nameof(BtnLogsVisible));
        OnPropertyChanged(nameof(BtnEditInfoLabel)); OnPropertyChanged(nameof(BtnEditInfoVisible));
        OnPropertyChanged(nameof(BtnExplorerLabel)); OnPropertyChanged(nameof(BtnExplorerVisible));
        OnPropertyChanged(nameof(BtnTerminalLabel)); OnPropertyChanged(nameof(BtnTerminalVisible));
    }

    public string DockerDesktopStatusText => DockerDesktopStatus switch
    {
        DockerDesktopStatus.Running => $"Docker (WSL:{_settings.WslDistribution}): 稼働中",
        DockerDesktopStatus.Stopped => $"Docker (WSL:{_settings.WslDistribution}): 停止中",
        _ => $"Docker (WSL:{_settings.WslDistribution}): 確認中...",
    };

    public string DockerDesktopStatusColor => DockerDesktopStatus switch
    {
        DockerDesktopStatus.Running => "#4caf50",
        DockerDesktopStatus.Stopped => "#f44336",
        _ => "#9e9e9e",
    };

    public MainViewModel()
    {
        _settings = AppSettings.Load();
        ApplyWslSettings();
        LoadCustomButtons();
        _ = CheckDockerDesktopAsync();
        _ = RefreshAsync();
    }

    private void ApplyWslSettings()
    {
        DockerService.WslDistribution = _settings.WslDistribution;
        DockerService.WslDockerPath   = _settings.WslDockerPath;
    }

    private void LoadCustomButtons()
    {
        CustomButtons = new ObservableCollection<CustomButtonViewModel>(
            _settings.CustomButtons.Select(b => new CustomButtonViewModel(b)));
        OnPropertyChanged(nameof(HasCustomButtons));
    }

    public bool HasCustomButtons       => CustomButtons.Count > 0;
    public bool CanExecuteCustomButton => SelectedProject is not null;

    /// <summary>
    /// カスタムボタンを実行する。コマンド文字列を WSL の bash に渡してコンソールウィンドウで表示。
    /// </summary>
    public void ExecuteCustomButton(CustomButtonViewModel btn)
    {
        if (string.IsNullOrWhiteSpace(btn.Model.Commands)) return;
        if (SelectedProject is null) return;
        OpenConsole(
            $"{btn.Label} — {SelectedProject.Name}",
            SelectedProject.Project,
            DockerService.RunBatchCommandsAsync(btn.Model.Commands, SelectedProject.Project.Directory));
    }

    /// <summary>孤立プロジェクトが選択されているかどうか。ツールバーのボタン切り替えに使用。</summary>
    public bool IsOrphanSelected => SelectedProject?.IsOrphan == true;

    partial void OnSelectedProjectChanged(ProjectViewModel? value)
    {
        OnPropertyChanged(nameof(CanExecuteCustomButton));
        OnPropertyChanged(nameof(IsOrphanSelected));
        _ = LoadServicesAsync(value);
    }

    /// <summary>プロジェクト選択時にサービス詳細（状態・ポート）を非同期で読み込む。</summary>
    private async Task LoadServicesAsync(ProjectViewModel? vm)
    {
        SelectedServices.Clear();
        if (vm is null) return;

        IsLoadingServices = true;
        try
        {
            var services = await DockerService.GetServicesAsync(vm.Project);
            foreach (var svc in services)
                SelectedServices.Add(new ServiceInfoViewModel(svc));
        }
        finally
        {
            IsLoadingServices = false;
        }
    }

    partial void OnDockerDesktopStatusChanged(DockerDesktopStatus value)
    {
        OnPropertyChanged(nameof(DockerDesktopStatusText));
        OnPropertyChanged(nameof(DockerDesktopStatusColor));
    }

    /// <summary>15 秒ごとに docker info を実行して Docker デーモンの状態を更新する。</summary>
    private async Task CheckDockerDesktopAsync()
    {
        _dockerCheckCts?.Cancel();
        _dockerCheckCts = new CancellationTokenSource();
        var ct = _dockerCheckCts.Token;

        using var timer = new PeriodicTimer(System.TimeSpan.FromSeconds(15));
        do
        {
            DockerDesktopStatus = await DockerService.GetDockerDesktopStatusAsync(ct);
        }
        while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct));
    }

    // ── スキャン ──

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        StatusMessage = "スキャン中...";

        // フォルダスキャンは同期的に実行（UNC パスへのアクセスのため時間がかかることはない）
        var found = FolderScanner.ScanWsl(_settings.ScanFolders, _settings.WslDistribution)
            .Select(p => new ProjectViewModel(p))
            .ToList();

        // スキャン結果をまず即座に表示してから孤立プロジェクトを後から追加する
        Projects      = new ObservableCollection<ProjectViewModel>(found);
        StatusMessage = $"{found.Count} 件のプロジェクトを検出";
        IsRefreshing  = false;

        // ポーリング再起動（孤立プロジェクトは除外 — WSL パス形式のままで compose ps が失敗するため）
        _poller.Start(
            found.Select(vm => vm.Project).ToList(),
            () => Dispatcher.UIThread.Post(() =>
            {
                foreach (var vm in Projects)
                    vm.NotifyStatusChanged();
            }));

        // 孤立プロジェクト検出はバックグラウンドで実行（docker ps が遅い場合にスキャン表示をブロックしない）
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                var orphans = await GetOrphanProjectsAsync(found, cts.Token);
                if (orphans.Count == 0) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var o in orphans)
                        Projects.Add(o);
                    StatusMessage = $"{found.Count} 件のプロジェクトを検出（スキャン対象外: {orphans.Count} 件）";
                });
            }
            catch { /* Docker が起動していない場合は孤立チェックをスキップ */ }
        });
    }

    /// <summary>
    /// docker ps -a のラベルから全 Compose プロジェクトを取得し、
    /// スキャン済みに含まれないものを孤立プロジェクトとして返す。
    ///
    /// 注意: System.IO.Path.GetDirectoryName は Windows 上で Unix パスの '/' を
    ///       '\' に変換してしまうため、文字列操作（LastIndexOf）で親ディレクトリを求める。
    /// </summary>
    private async Task<List<ProjectViewModel>> GetOrphanProjectsAsync(
        List<ProjectViewModel> scanned, System.Threading.CancellationToken ct = default)
    {
        var psEntries = await DockerService.GetRunningComposeProjectsFromPsAsync(ct);

        var scannedWslDirs = scanned
            .Select(vm => DockerService.WindowsToWslPath(vm.Project.Directory).TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = new List<ProjectViewModel>();
        foreach (var entry in psEntries)
        {
            var configFile = entry.ConfigFile;
            var lastSlash  = configFile.LastIndexOf('/');
            var wslDir     = lastSlash > 0 ? configFile[..lastSlash].TrimEnd('/') : "";

            if (!scannedWslDirs.Contains(wslDir))
                orphans.Add(ProjectViewModel.CreateOrphan(entry.ProjectName, configFile));
        }
        return orphans;
    }

    // ── プロジェクト操作コマンド ──

    [RelayCommand]
    private void EditProjectInfo()
    {
        if (SelectedProject is null) return;
        var vm     = new ProjectInfo.ProjectInfoViewModel(SelectedProject.Project);
        var dialog = new ProjectInfo.ProjectInfoDialog { DataContext = vm };
        vm.Saved += () =>
        {
            dialog.Close();
            SelectedProject.NotifyStatusChanged();
            SelectedProject.NotifyNameChanged();
        };
        dialog.Show();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        // すでに開いている場合は最前面に出すだけ（二重起動防止）
        if (_settingsDialog is not null)
        {
            _settingsDialog.Activate();
            return;
        }

        var vm = new Settings.SettingsViewModel(_settings);
        _settingsDialog = new Settings.SettingsDialog { DataContext = vm };

        // フォルダピッカーが閉じた後に設定画面を最前面へ（ピッカーに奪われたフォーカスを戻す）
        vm.ActivateWindow = () => _settingsDialog?.Activate();

        vm.Saved += async () =>
        {
            _settingsDialog?.Close();
            _settingsDialog = null;
            NotifySystemButtonsChanged();
            LoadCustomButtons();
            await RefreshAsync();
        };

        // ×ボタンで閉じられた場合も参照をクリアして次回 Show できるようにする
        _settingsDialog.Closed += (_, _) => _settingsDialog = null;

        _settingsDialog.Show();
    }

    [RelayCommand]
    private void StartSelected()
    {
        if (SelectedProject is null) return;
        OpenConsole(
            $"起動 — {SelectedProject.Name}",
            SelectedProject.Project,
            DockerService.UpStreamAsync(SelectedProject.Project));
    }

    [RelayCommand]
    private void StopSelected()
    {
        // 孤立プロジェクトはスキャン対象外削除ボタンで対応するため除外
        if (SelectedProject is null || SelectedProject.IsOrphan) return;
        OpenConsole(
            $"停止 — {SelectedProject.Name}",
            SelectedProject.Project,
            DockerService.DownStreamAsync(SelectedProject.Project));
    }

    /// <summary>
    /// 孤立プロジェクトを完全削除する。
    /// docker-compose.yml がないため compose down が使えず、
    /// ラベルフィルターでコンテナ/ネットワーク/ボリュームを個別に削除する。
    /// </summary>
    [RelayCommand]
    private void DeleteOrphanProject()
    {
        if (SelectedProject?.IsOrphan != true) return;
        OpenConsole(
            $"プロジェクト削除 — {SelectedProject.OrphanProjectName}",
            null,
            DockerService.CleanupOrphanStreamAsync(SelectedProject.OrphanProjectName));
    }

    [RelayCommand]
    private void RestartSelected()
    {
        if (SelectedProject is null) return;
        OpenConsole(
            $"再起動 — {SelectedProject.Name}",
            SelectedProject.Project,
            DockerService.RestartStreamAsync(SelectedProject.Project));
    }

    [RelayCommand]
    private void OpenExplorerSelected()
    {
        if (SelectedProject is null) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName        = "explorer.exe",
            Arguments       = $"\"{SelectedProject.Project.Directory}\"",
            UseShellExecute = true,
        });
    }

    [RelayCommand]
    private void OpenTerminalSelected()
    {
        if (SelectedProject is null) return;
        var wslPath = DockerService.WindowsToWslPath(SelectedProject.Project.Directory);
        var distro  = DockerService.WslDistribution;

        // Windows Terminal (wt.exe) があれば優先、なければ wsl.exe を直接起動
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName        = "wt.exe",
                Arguments       = $"wsl.exe -d {distro} --cd \"{wslPath}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName        = "wsl.exe",
                Arguments       = $"-d {distro} --cd \"{wslPath}\"",
                UseShellExecute = true,
            });
        }
    }

    [RelayCommand]
    private void ShowLogsSelected()
    {
        if (SelectedProject is null) return;
        var logVm     = new Log.LogViewModel(SelectedProject.Project);
        var logWindow = new Log.LogWindow { DataContext = logVm };
        logWindow.Show();
    }

    /// <summary>
    /// コンソールウィンドウを開いてストリームを流し込む。
    /// project が null の場合（孤立プロジェクトの削除など）はウィンドウタイトルのみ表示。
    /// </summary>
    private static void OpenConsole(
        string title,
        ComposeProject? project,
        System.Collections.Generic.IAsyncEnumerable<string> stream)
    {
        var vm  = new Console.ConsoleViewModel(title, project, stream);
        var win = new Console.ConsoleWindow { DataContext = vm };
        win.Show();
    }
}
