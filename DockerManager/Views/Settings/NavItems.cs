using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;
using DockerManager.Services;

namespace DockerManager.Views.Settings;

// ── 基底クラス ────────────────────────────────────────────────────────────
public abstract partial class SettingsNavItemBase : ObservableObject
{
    public abstract string DisplayLabel { get; }
    public virtual bool IsHeader { get; } = false;
    public virtual bool IsRemovable { get; } = false;
}

// ── カテゴリーヘッダー ────────────────────────────────────────────────────
public sealed class NavHeaderItem : SettingsNavItemBase
{
    private readonly string _title;
    public NavHeaderItem(string title) => _title = title;
    public override string DisplayLabel => _title;
    public override bool IsHeader => true;
}

// ── WSL 設定（スキャンフォルダを含む） ────────────────────────────────────
public partial class WslSettingsNavItem : SettingsNavItemBase
{
    public override string DisplayLabel => "WSL設定";

    [ObservableProperty] private string _wslDistribution;
    [ObservableProperty] private string _wslDockerPath;

    // スキャンフォルダ（WSL パス: /home/user/projects 形式で管理）
    public ObservableCollection<string> ScanFolders { get; }

    [ObservableProperty] private string? _selectedFolder;
    [ObservableProperty] private string  _newFolderPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanFolderPlaceholder))]
    private string _wslHome = "";

    // スキャンフォルダ入力欄のプレースホルダー
    public string ScanFolderPlaceholder =>
        string.IsNullOrEmpty(WslHome) ? "例: /home/username/docker" : $"{WslHome}/docker";

    [ObservableProperty] private string _connectionResult = "";
    [ObservableProperty] private bool   _connectionSuccess;
    [ObservableProperty] private bool   _isTesting;

    public WslSettingsNavItem(
        string distribution,
        string dockerPath,
        IEnumerable<string> scanFolders)
    {
        _wslDistribution = distribution;
        _wslDockerPath   = dockerPath;
        ScanFolders      = new ObservableCollection<string>(scanFolders);
        _ = FetchHomeAsync();
    }

    partial void OnWslDistributionChanged(string value) => _ = FetchHomeAsync();

    private async Task FetchHomeAsync()
    {
        WslHome = "";
        var home = await RunWslAsync("echo $HOME");
        WslHome = home ?? "";
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsTesting = true;
        ConnectionResult = "テスト中...";
        try
        {
            // WSL 疎通確認
            var home = await RunWslAsync("echo $HOME");
            if (home is null)
            {
                ConnectionResult = $"ディストリビューション '{WslDistribution}' に接続できません";
                ConnectionSuccess = false;
                return;
            }
            // Docker 確認
            var ver = await RunWslDockerAsync("version --format Client:{{.Client.Version}}");
            if (ver is null)
            {
                ConnectionResult = "WSL 接続OK / Docker が応答しません（起動しているか確認してください）";
                ConnectionSuccess = false;
                return;
            }
            ConnectionResult = $"接続OK  {ver.Trim()}  (ホーム: {home})";
            ConnectionSuccess = true;
        }
        finally { IsTesting = false; }
    }

    // wsl.exe -d <distro> -- sh -c "<cmd>" を実行して stdout を返す。失敗時は null
    private async Task<string?> RunWslAsync(string shellCmd)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "wsl.exe",
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute  = false,
                CreateNoWindow   = true,
            };
            psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(WslDistribution);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add("sh"); psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(shellCmd);
            using var proc = new System.Diagnostics.Process { StartInfo = psi };
            proc.Start();
            var ms = new System.IO.MemoryStream();
            await proc.StandardOutput.BaseStream.CopyToAsync(ms);
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0) return null;
            return DecodeWslBytes(ms.ToArray()).Trim('\0', '\r', '\n', ' ');
        }
        catch { return null; }
    }

    // wsl.exe -d <distro> -- <docker> <args> を実行して stdout を返す。失敗時は null
    private async Task<string?> RunWslDockerAsync(string args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "wsl.exe",
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute  = false,
                CreateNoWindow   = true,
            };
            psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(WslDistribution);
            psi.ArgumentList.Add("--");
            foreach (var a in WslDockerPath.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                psi.ArgumentList.Add(a);
            foreach (var a in args.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                psi.ArgumentList.Add(a);
            using var proc = new System.Diagnostics.Process { StartInfo = psi };
            proc.Start();
            var ms = new System.IO.MemoryStream();
            await proc.StandardOutput.BaseStream.CopyToAsync(ms);
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0) return null;
            return DecodeWslBytes(ms.ToArray()).Trim('\0', '\r', '\n', ' ');
        }
        catch { return null; }
    }

    // wsl.exe stdout の UTF-16 LE / UTF-8 を自動判別してデコード
    private static string DecodeWslBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length > 1 && bytes[1] == 0x00)
            return System.Text.Encoding.Unicode.GetString(bytes);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    [RelayCommand]
    private void AddFolder()
    {
        var path = NewFolderPath.Trim();
        if (string.IsNullOrEmpty(path)) return;
        if (!path.StartsWith('/')) path = "/" + path;
        if (!ScanFolders.Contains(path))
            ScanFolders.Add(path);
        NewFolderPath = "";
    }

    [RelayCommand]
    private void RemoveFolder()
    {
        if (SelectedFolder is not null)
            ScanFolders.Remove(SelectedFolder);
    }

    // \\wsl$\Ubuntu\home\user\... → /home/user/...
    // C:\foo\bar → /mnt/c/foo/bar
    internal static string UncOrWinToWslPath(string path)
    {
        if (path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase))
        {
            var withoutPrefix = path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase)
                ? path[7..] : path[16..];
            var idx = withoutPrefix.IndexOf('\\');
            return idx >= 0 ? withoutPrefix[idx..].Replace('\\', '/') : "/";
        }
        return DockerService.WindowsToWslPath(path);
    }
}

// ── システムボタン ─────────────────────────────────────────────────────────
public partial class SystemButtonNavItem : SettingsNavItemBase
{
    public string Id { get; }
    public string DefaultLabel { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLabel))]
    private string _label;

    [ObservableProperty]
    private bool _isVisible;

    public override string DisplayLabel => string.IsNullOrEmpty(Label) ? DefaultLabel : Label;

    public string ExecuteCommand => Id switch
    {
        "start"    => "docker compose up -d --remove-orphans",
        "stop"     => "docker compose down",
        "restart"  => "docker compose restart",
        "logs"     => "（ログウィンドウを開く）",
        "editinfo" => "（情報編集ダイアログを開く）",
        "explorer" => "explorer.exe <プロジェクトディレクトリ>",
        "terminal" => "powershell.exe -NoExit -Command Set-Location '<プロジェクトディレクトリ>'",
        _          => "",
    };

    public SystemButtonNavItem(string id, string defaultLabel, string currentLabel, bool isVisible)
    {
        Id = id;
        DefaultLabel = defaultLabel;
        _label = currentLabel;
        _isVisible = isVisible;
    }

    [RelayCommand]
    private void ResetToDefault()
    {
        Label = DefaultLabel;
        IsVisible = true;
    }
}

// ── カスタムボタン ─────────────────────────────────────────────────────────
public partial class CustomButtonNavItem : SettingsNavItemBase
{
    public CustomButton Model { get; }
    private readonly Func<Task<string?>> _iconPicker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLabel))]
    private string _label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon), nameof(IsIconValid))]
    private string _iconPath;

    [ObservableProperty]
    private string _commands;

    public bool HasIcon => File.Exists(IconPath);
    public bool IsIconValid => HasIcon;

    public override string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? "(名前なし)" : Label;
    public override bool IsRemovable => true;

    public CustomButtonNavItem(CustomButton model, Func<Task<string?>> iconPicker)
    {
        Model = model;
        _iconPicker = iconPicker;
        _label = model.Label;
        _iconPath = model.IconPath;
        _commands = model.Commands;
    }

    [RelayCommand]
    private async Task BrowseIconAsync()
    {
        var path = await _iconPicker();
        if (path is not null)
            IconPath = path;
    }

    [RelayCommand]
    private void ClearIcon() => IconPath = "";

    public void ApplyToModel()
    {
        Model.Label = Label.Trim();
        Model.IconPath = IconPath.Trim();
        Model.Commands = Commands;
    }
}
