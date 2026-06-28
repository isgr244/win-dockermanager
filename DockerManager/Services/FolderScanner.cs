// FolderScanner.cs
// WSL 上のフォルダを再帰的にスキャンして docker-compose.yml を探す。
// ────────────────────────────────────────────────────────────────
// スキャン方針:
//   • WSL パス（/home/user/projects）を \\wsl$\{distro}\... UNC パスに変換して
//     Windows の Directory/File API でそのままアクセスする。
//   • docker-compose.yml が見つかったディレクトリはそれ以上再帰しない
//     （入れ子プロジェクトを個別に認識するため）。
//   • プロジェクト名/説明は docker-manager.txt から読み込み、なければフォルダ名を使う。
// ────────────────────────────────────────────────────────────────

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DockerManager.Models;

namespace DockerManager.Services;

public static class FolderScanner
{
    // 検索対象のファイル名（優先順位順）
    private static readonly string[] ComposeFileNames =
        ["docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml"];

    // プロジェクト情報ファイル名（docker-compose.yml と同階層に置く任意ファイル）
    private const string InfoFileName = "docker-manager.txt";

    /// <summary>
    /// WSL パス（/home/user/projects 形式）のリストを受け取り、
    /// UNC パスに変換してからスキャンする。
    /// </summary>
    public static IEnumerable<ComposeProject> ScanWsl(IEnumerable<string> wslPaths, string distroName)
    {
        var uncPaths = wslPaths.Select(p => WslToUnc(p, distroName));
        return Scan(uncPaths);
    }

    /// <summary>WSL パス（/home/user/...）を Windows UNC パス（\\wsl$\Ubuntu\...）に変換する。</summary>
    private static string WslToUnc(string wslPath, string distroName)
    {
        var winPart = wslPath.Replace('/', '\\').TrimStart('\\');
        return $@"\\wsl$\{distroName}\{winPart}";
    }

    /// <summary>
    /// 複数のルートフォルダを受け取り、それぞれの配下を再帰スキャンして
    /// ComposeProject のシーケンスを返す。
    /// </summary>
    public static IEnumerable<ComposeProject> Scan(IEnumerable<string> rootFolders)
    {
        foreach (var root in rootFolders)
        {
            if (!Directory.Exists(root)) continue;

            foreach (var composeFile in FindComposeFiles(root))
            {
                var dir = Path.GetDirectoryName(composeFile)!;
                var (name, description) = ReadProjectInfo(dir, Path.GetFileName(dir));
                yield return new ComposeProject
                {
                    Name            = name,
                    Description     = description,
                    ComposeFilePath = composeFile,
                };
            }
        }
    }

    /// <summary>
    /// docker-manager.txt を読み込んでプロジェクト名と説明を返す。
    /// ファイルが存在しない場合はフォルダ名をプロジェクト名として使う。
    /// フォーマット:
    ///   name=表示名
    ///   description=説明文
    /// </summary>
    private static (string name, string description) ReadProjectInfo(string dir, string fallbackName)
    {
        var infoPath = Path.Combine(dir, InfoFileName);
        if (!File.Exists(infoPath))
            return (fallbackName, string.Empty);

        var name        = fallbackName;
        var description = string.Empty;

        foreach (var line in File.ReadLines(infoPath))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                name = trimmed[5..].Trim();
            else if (trimmed.StartsWith("description=", StringComparison.OrdinalIgnoreCase))
                description = trimmed[12..].Trim();
        }

        return (name, description);
    }

    /// <summary>
    /// root 配下を再帰的に探索し、ComposeFileNames に一致するファイルのパスを返す。
    /// あるディレクトリで compose ファイルが見つかった場合、そのディレクトリは
    /// それ以上再帰しない（入れ子プロジェクトを個別エントリとして扱うため）。
    /// </summary>
    private static IEnumerable<string> FindComposeFiles(string root)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(root); }
        catch (UnauthorizedAccessException) { yield break; }  // アクセス不可フォルダはスキップ

        bool foundInThisDir = false;
        foreach (var fileName in ComposeFileNames)
        {
            var candidate = Path.Combine(root, fileName);
            if (File.Exists(candidate))
            {
                foundInThisDir = true;
                yield return candidate;
                break;  // 同一フォルダ内で複数のファイル名は返さない
            }
        }

        // このフォルダで見つかった場合はサブフォルダへ降りない
        if (foundInThisDir) yield break;

        foreach (var entry in entries)
        {
            if (Directory.Exists(entry))
            {
                foreach (var found in FindComposeFiles(entry))
                    yield return found;
            }
        }
    }
}
