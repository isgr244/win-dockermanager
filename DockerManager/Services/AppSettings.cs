// AppSettings.cs
// アプリケーション設定の読み書きを担当する。
// ────────────────────────────────────────────────────────────────
// 保存場所:
//   実行ファイルと同じフォルダ（AppContext.BaseDirectory）に settings.json を置く。
//   これにより、アプリをフォルダごと新バージョンに差し替えても設定を引き継げる。
//
// 旧バージョンからの移行:
//   以前は %APPDATA%\DockerManager\ に保存していた。
//   起動時に旧ファイルが存在する場合は新パスへコピーして旧ファイルを削除する。
//
// スキャンフォルダ:
//   WSL パス形式（/home/user/projects）で保管する。
//   FolderScanner が UNC パスに変換してアクセスする。
// ────────────────────────────────────────────────────────────────

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DockerManager.Services;

public class AppSettings
{
    // 現行の保存先（実行ファイルの隣）
    private static readonly string SettingsDir  = AppContext.BaseDirectory;
    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    // 移行元（旧バージョンの保存先）
    private static readonly string LegacyDir   = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DockerManager");
    private static readonly string LegacyPath  = Path.Combine(LegacyDir, "settings.json");
    private static readonly string LegacyPath2 = Path.Combine(LegacyDir, "appsettings.json");

    // ── 設定項目 ──

    /// <summary>スキャン対象フォルダ（WSL パス形式: /home/user/docker）</summary>
    public List<string> ScanFolders { get; set; } = [];

    /// <summary>カスタムボタン一覧</summary>
    public List<Models.CustomButton> CustomButtons { get; set; } = [];

    /// <summary>システムボタン（表示/非表示・ラベル）の設定</summary>
    public List<Models.SystemButtonConfig> SystemButtons { get; set; } = [];

    /// <summary>WSL ディストリビューション名（wsl --list で確認）</summary>
    public string WslDistribution { get; set; } = "Ubuntu";

    /// <summary>WSL 内の docker コマンドパス（通常は "docker"）</summary>
    public string WslDockerPath { get; set; } = "docker";

    // ── ヘルパー ──

    /// <summary>
    /// 指定 ID のシステムボタン設定を返す。
    /// 設定が存在しない場合はデフォルト値（ラベル=DefaultLabel, IsVisible=true）を返す。
    /// </summary>
    public Models.SystemButtonConfig GetSystemButton(string id)
    {
        return SystemButtons.FirstOrDefault(b => b.Id == id)
            ?? new Models.SystemButtonConfig { Id = id, Label = DefaultLabel(id), IsVisible = true };
    }

    /// <summary>システムボタンのデフォルト表示ラベル。</summary>
    public static string DefaultLabel(string id) => id switch
    {
        "start"    => "起動",
        "stop"     => "停止",
        "restart"  => "再起動",
        "logs"     => "ログ",
        "editinfo" => "情報編集",
        "explorer" => "エクスプローラー",
        "terminal" => "ターミナル",
        _ => id,
    };

    // ── 永続化 ──

    /// <summary>
    /// settings.json を読み込んで返す。
    /// 見つからない場合は旧 %APPDATA% パスからの移行を試み、
    /// それも存在しなければデフォルト設定を返す。
    /// </summary>
    public static AppSettings Load()
    {
        try
        {
            var path = File.Exists(SettingsPath) ? SettingsPath
                     : File.Exists(LegacyPath)   ? LegacyPath
                     : File.Exists(LegacyPath2)  ? LegacyPath2
                     : null;

            if (path is not null)
            {
                var json     = File.ReadAllText(path);
                var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();

                if (path != SettingsPath)
                {
                    // 旧パスから読んだ場合 → 新パスへ保存して旧ファイルを削除（移行完了）
                    settings.Save();
                    try { File.Delete(path); } catch { }
                }
                return settings;
            }
        }
        catch { }
        return new AppSettings();
    }

    /// <summary>現行の設定パス（実行ファイルの隣の settings.json）へ書き込む。</summary>
    public void Save()
    {
        Directory.CreateDirectory(SettingsDir);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsPath, json);
    }
}
