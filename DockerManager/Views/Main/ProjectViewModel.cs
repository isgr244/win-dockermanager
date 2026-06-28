// ProjectViewModel.cs
// プロジェクト一覧の1行分に対応する ViewModel。
// ComposeProject モデルをラップして、UI バインディング用のプロパティを提供する。
// ────────────────────────────────────────────────────────────────
// 通常プロジェクトと孤立プロジェクトの2種類を持つ:
//   通常: FolderScanner がスキャンして見つけたプロジェクト
//   孤立: docker ps -a のラベルで検出された、スキャン対象外のプロジェクト
//         IsOrphan = true の場合、行を半透明（Opacity 0.4）で表示し、
//         「プロジェクト削除」ボタン以外のシステムボタンを非表示にする。
// ────────────────────────────────────────────────────────────────

using CommunityToolkit.Mvvm.ComponentModel;
using DockerManager.Models;

namespace DockerManager.Views.Main;

public partial class ProjectViewModel : ObservableObject
{
    public ComposeProject Project { get; }

    /// <summary>スキャン対象外で docker が起動しているプロジェクトかどうか。</summary>
    public bool IsOrphan { get; init; }

    /// <summary>孤立プロジェクトの場合の docker compose プロジェクト名（削除コマンドで使用）。</summary>
    public string OrphanProjectName { get; init; } = "";

    /// <summary>孤立プロジェクトは半透明グレーで表示する。DataGrid.Styles から参照。</summary>
    public double RowOpacity => IsOrphan ? 0.4 : 1.0;

    // ComposeProject のプロパティをパススルー（AXAML バインディング用）
    public string Name        => Project.Name;
    public string Description => Project.Description;
    public string Directory   => Project.Directory;
    public ProjectStatus Status => Project.Status;

    public string StatusText => Project.Status switch
    {
        ProjectStatus.Running          => "稼働中",
        ProjectStatus.Stopped          => "停止中",
        ProjectStatus.PartiallyRunning => "一部稼働",
        ProjectStatus.Restarting       => "再起動中",
        _                              => "不明",
    };

    public string StatusColor => Project.Status switch
    {
        ProjectStatus.Running          => "#4caf50",
        ProjectStatus.Stopped          => "#9e9e9e",
        ProjectStatus.PartiallyRunning => "#ff9800",
        ProjectStatus.Restarting       => "#2196f3",
        _                              => "#9e9e9e",
    };

    public ProjectViewModel(ComposeProject project)
    {
        Project = project;
    }

    /// <summary>
    /// 孤立プロジェクト用の ProjectViewModel を生成するファクトリメソッド。
    /// ConfigFile は WSL パス形式（/home/.../docker-compose.yml）で渡す。
    /// </summary>
    public static ProjectViewModel CreateOrphan(string projectName, string configFile)
    {
        var project = new ComposeProject
        {
            Name            = projectName,
            Description     = "スキャン対象外",
            ComposeFilePath = configFile,  // WSL パス（Windows から直接開けないが表示用に保持）
            Status          = ProjectStatus.Running,
        };
        return new ProjectViewModel(project)
        {
            IsOrphan          = true,
            OrphanProjectName = projectName,
        };
    }

    /// <summary>StatusPoller がステータスを更新した後に UI へ変更を通知する。</summary>
    public void NotifyStatusChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColor));
    }

    /// <summary>docker-manager.txt を保存した後に UI の名前・説明を即時更新する。</summary>
    public void NotifyNameChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
    }
}
