using System;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;

namespace DockerManager.Views.ProjectInfo;

public partial class ProjectInfoViewModel : ObservableObject
{
    private readonly ComposeProject _project;
    private string InfoFilePath => Path.Combine(_project.Directory, "docker-manager.txt");

    public event Action? Saved;

    public string WindowTitle => $"プロジェクト情報 — {_project.Directory}";
    public string InfoFileHint => $"保存先: {InfoFilePath}";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    public ProjectInfoViewModel(ComposeProject project)
    {
        _project = project;
        Load();
    }

    private void Load()
    {
        // 初期値はプロジェクトの現在値
        Name = _project.Name;
        Description = _project.Description;

        // ファイルが存在すれば再読み込み
        if (!File.Exists(InfoFilePath)) return;

        foreach (var line in File.ReadLines(InfoFilePath))
        {
            var t = line.Trim();
            if (t.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                Name = t[5..].Trim();
            else if (t.StartsWith("description=", StringComparison.OrdinalIgnoreCase))
                Description = t[12..].Trim();
        }
    }

    [RelayCommand]
    private void Save()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"name={Name}");
        if (!string.IsNullOrWhiteSpace(Description))
            sb.AppendLine($"description={Description}");

        File.WriteAllText(InfoFilePath, sb.ToString(), Encoding.UTF8);

        // モデルも即時反映
        _project.Name = Name;
        _project.Description = Description;

        Saved?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Saved?.Invoke();
}
