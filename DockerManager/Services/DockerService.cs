// DockerService.cs
// WSL 上の Docker を操作するすべての低レイヤー処理を集約したサービスクラス。
// ────────────────────────────────────────────────────────────────
// 設計上の注意点:
//   • すべてのコマンドは wsl.exe 経由で実行される（Docker Desktop 不使用）
//   • stdout / stderr は Channel<string> でマージしてストリーミング表示
//   • Windows パス ⇔ WSL パスの変換は WindowsToWslPath() に集約
//   • wsl.exe の出力エンコーディングは UTF-8 前提（CreateWslPsi 参照）
// ────────────────────────────────────────────────────────────────

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DockerManager.Models;

namespace DockerManager.Services;

public enum DockerDesktopStatus
{
    Unknown,
    Running,
    Stopped,
}

public static class DockerService
{
    // 設定画面から変更されるため static プロパティとして保持
    public static string WslDistribution { get; set; } = "Ubuntu";
    public static string WslDockerPath   { get; set; } = "docker";

    // ────────── Docker デーモン死活確認 ──────────

    /// <summary>
    /// wsl 内で docker info を実行して Docker の稼働状態を返す。
    /// 終了コード 0 → Running、非 0 → Stopped、例外 → Unknown。
    /// </summary>
    public static async Task<DockerDesktopStatus> GetDockerDesktopStatusAsync(CancellationToken ct = default)
    {
        try
        {
            using var process = CreateDockerDirectProcess(["info", "--format", "{{.ServerVersion}}"]);
            process.Start();
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? DockerDesktopStatus.Running : DockerDesktopStatus.Stopped;
        }
        catch
        {
            return DockerDesktopStatus.Unknown;
        }
    }

    // ────────── スキャン対象外コンテナ検出 ──────────
    // docker compose ls では Windows の Path.GetDirectoryName が
    // スラッシュをバックスラッシュに変換してパス比較が失敗するため、
    // docker ps -a のコンテナラベルを直接参照する方式に変更。

    /// <summary>コンテナラベルから取得した Compose プロジェクト情報。</summary>
    public record OrphanInfo(string ProjectName, string ConfigFile);

    /// <summary>
    /// docker ps -a の com.docker.compose.project ラベルを使い、
    /// 現在存在するすべての Compose プロジェクト（停止中含む）を取得する。
    /// Compose 管理外のコンテナ（ラベルなし）は除外される。
    /// 同一プロジェクト名の重複は先頭エントリで代表させる。
    /// </summary>
    public static async Task<List<OrphanInfo>> GetRunningComposeProjectsFromPsAsync(CancellationToken ct = default)
    {
        try
        {
            var psi = CreateWslPsi(null);
            psi.ArgumentList.Add(WslDockerPath);
            psi.ArgumentList.Add("ps");
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add("--no-trunc");
            psi.ArgumentList.Add("--format");
            // Go テンプレートで2ラベルをパイプ区切りで1行出力
            // 例: "infra|/home/developer/docker/infra/docker-compose.yml"
            psi.ArgumentList.Add("{{.Label \"com.docker.compose.project\"}}|{{.Label \"com.docker.compose.project.config_files\"}}");
            using var proc = new Process { StartInfo = psi };
            proc.Start();
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            return output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim().Split('|'))
                .Where(p => p.Length == 2 && !string.IsNullOrEmpty(p[0]))  // Compose 外コンテナを除外
                .Select(p => new OrphanInfo(p[0].Trim(), p[1].Trim()))
                .GroupBy(p => p.ProjectName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())  // プロジェクトごとに1エントリ
                .ToList();
        }
        catch { return []; }
    }

    // ────────── スキャン対象外プロジェクトの完全削除 ──────────
    // docker-compose.yml が存在しないプロジェクトは compose down が使えないため、
    // ラベルフィルターで直接コンテナ/ネットワーク/ボリュームを操作する。

    /// <summary>
    /// 指定プロジェクト名のコンテナ・ネットワーク・ボリュームを一括削除する。
    /// 各ステップの出力は IAsyncEnumerable&lt;string&gt; としてコンソールウィンドウへストリーミングされる。
    /// </summary>
    public static IAsyncEnumerable<string> CleanupOrphanStreamAsync(string projectName, CancellationToken ct = default)
    {
        async IAsyncEnumerable<string> Core(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct2)
        {
            yield return $"# プロジェクト '{projectName}' を削除しています...";
            yield return "";

            var label = $"label=com.docker.compose.project={projectName}";

            // ── ① コンテナ停止・削除 ──
            var containerIds = (await RunDockerDirectOutputAsync(["ps", "-aq", "--filter", label], ct2))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (containerIds.Length > 0)
            {
                yield return "▶ コンテナを停止中...";
                await foreach (var l in StreamDockerDirectAsync(["stop", ..containerIds], ct2)) yield return l;
                yield return "";
                yield return "▶ コンテナを削除中...";
                await foreach (var l in StreamDockerDirectAsync(["rm", ..containerIds], ct2)) yield return l;
                yield return "";
            }
            else
            {
                yield return "コンテナなし";
                yield return "";
            }

            // ── ② ネットワーク削除 ──
            var networkIds = (await RunDockerDirectOutputAsync(["network", "ls", "-q", "--filter", label], ct2))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (networkIds.Length > 0)
            {
                yield return "▶ ネットワークを削除中...";
                await foreach (var l in StreamDockerDirectAsync(["network", "rm", ..networkIds], ct2)) yield return l;
                yield return "";
            }

            // ── ③ ボリューム削除 ──
            var volumeNames = (await RunDockerDirectOutputAsync(["volume", "ls", "-q", "--filter", label], ct2))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (volumeNames.Length > 0)
            {
                yield return "▶ ボリュームを削除中...";
                await foreach (var l in StreamDockerDirectAsync(["volume", "rm", ..volumeNames], ct2)) yield return l;
                yield return "";
            }

            yield return "✓ 削除完了";
        }
        return Core(ct);
    }

    // ────────── プロジェクト操作（コンソール出力付き） ──────────

    public static IAsyncEnumerable<string> UpStreamAsync(ComposeProject project, CancellationToken ct = default) =>
        RunComposeStreamAsync(project.Directory, ["up", "-d", "--remove-orphans"], ct);

    public static IAsyncEnumerable<string> DownStreamAsync(ComposeProject project, CancellationToken ct = default) =>
        RunComposeStreamAsync(project.Directory, ["down"], ct);

    public static IAsyncEnumerable<string> RestartStreamAsync(ComposeProject project, CancellationToken ct = default) =>
        RunComposeStreamAsync(project.Directory, ["restart"], ct);

    // ────────── ログストリーミング ──────────

    /// <summary>docker compose logs --follow をストリーミングする。ウィンドウを閉じると CancellationToken で停止。</summary>
    public static IAsyncEnumerable<string> StreamLogsAsync(
        ComposeProject project,
        CancellationToken ct = default) =>
        StreamProcessAsync(project.Directory, ["logs", "--follow", "--tail=200"], ct);

    // ────────── サービス詳細（ポート付き） ──────────

    /// <summary>
    /// docker compose ps --format json を解析してサービス一覧を返す。
    /// Docker バージョンによって JSON 配列形式と NDJSON 形式の両方が存在するため
    /// どちらにも対応している。
    /// </summary>
    public static async Task<List<Models.ServiceInfo>> GetServicesAsync(
        Models.ComposeProject project, CancellationToken ct = default)
    {
        var services = new List<Models.ServiceInfo>();
        try
        {
            var output = await RunComposeOutputAsync(project.Directory, ["ps", "--format", "json"], ct);
            if (string.IsNullOrWhiteSpace(output)) return services;

            var trimmed = output.Trim();

            IEnumerable<JsonElement> elements;
            if (trimmed.StartsWith('['))
            {
                // JSON 配列形式（Docker Compose v2.21+ など）
                using var doc = JsonDocument.Parse(trimmed);
                elements = doc.RootElement.EnumerateArray().Select(e => e.Clone());
            }
            else
            {
                // NDJSON 形式（1行1オブジェクト）
                elements = trimmed
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line =>
                    {
                        try { return (JsonElement?)JsonDocument.Parse(line.Trim()).RootElement.Clone(); }
                        catch { return null; }
                    })
                    .Where(e => e.HasValue)
                    .Select(e => e!.Value);
            }

            foreach (var root in elements)
            {
                var svc = new Models.ServiceInfo
                {
                    ServiceName = root.TryGetProperty("Service", out var s) ? s.GetString() ?? "" : "",
                    State       = root.TryGetProperty("State",   out var st) ? st.GetString() ?? "" : "",
                };

                if (root.TryGetProperty("Publishers", out var pubs)
                    && pubs.ValueKind == JsonValueKind.Array)
                {
                    var seenPorts = new HashSet<int>();
                    foreach (var pub in pubs.EnumerateArray())
                    {
                        var published = pub.TryGetProperty("PublishedPort", out var pp) ? pp.GetInt32() : 0;
                        if (published == 0) continue;
                        // IPv4 / IPv6 で同じポートが2回現れるため重複排除
                        if (!seenPorts.Add(published)) continue;

                        svc.Ports.Add(new Models.PortMapping
                        {
                            PublishedPort = published,
                            TargetPort    = pub.TryGetProperty("TargetPort", out var tp) ? tp.GetInt32()    : 0,
                            Protocol      = pub.TryGetProperty("Protocol",   out var pr) ? pr.GetString() ?? "tcp" : "tcp",
                            HostIp        = pub.TryGetProperty("URL",        out var u)  ? u.GetString()  ?? "0.0.0.0" : "0.0.0.0",
                        });
                    }
                }
                services.Add(svc);
            }
        }
        catch { }
        return services;
    }

    // ────────── コンテナ状態ポーリング ──────────

    /// <summary>
    /// docker compose ps の JSON を解析してプロジェクト全体の状態を判定する。
    /// 全サービス running → Running、全停止 → Stopped、混在 → PartiallyRunning。
    /// </summary>
    public static async Task<ProjectStatus> GetStatusAsync(ComposeProject project, CancellationToken ct = default)
    {
        try
        {
            var result = await RunComposeOutputAsync(project.Directory, ["ps", "--format", "json"], ct);
            if (string.IsNullOrWhiteSpace(result)) return ProjectStatus.Stopped;

            int running = 0, total = 0;
            foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line.Trim());
                    total++;
                    var state = doc.RootElement.TryGetProperty("State", out var s) ? s.GetString() : null;
                    if (state == "running") running++;
                }
                catch { }
            }

            if (total == 0)         return ProjectStatus.Stopped;
            if (running == total)   return ProjectStatus.Running;
            if (running == 0)       return ProjectStatus.Stopped;
            return ProjectStatus.PartiallyRunning;
        }
        catch
        {
            return ProjectStatus.Unknown;
        }
    }

    // ────────── カスタムボタン（バッチ実行） ──────────

    /// <summary>
    /// 改行区切りのコマンド文字列を一時シェルスクリプトとして WSL bash で実行する。
    /// Windows の Temp フォルダに .sh ファイルを生成し、実行後に削除する。
    /// </summary>
    public static async IAsyncEnumerable<string> RunBatchCommandsAsync(
        string commands,
        string? workingDirectory = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var lines = commands.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            yield return "実行するコマンドがありません。";
            yield break;
        }

        // 一時スクリプトは BOM なし UTF-8 で書き出す（WSL bash は BOM に対応していないため）
        var tempSh = Path.GetTempFileName() + ".sh";
        try
        {
            await File.WriteAllTextAsync(tempSh,
                string.Join("\n", lines) + "\n",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

            yield return $"> 実行コマンド ({lines.Length} 行)";
            yield return string.Empty;

            var wslShPath = WindowsToWslPath(tempSh);
            var psi = CreateWslPsi(workingDirectory);
            psi.ArgumentList.Add("bash");
            psi.ArgumentList.Add(wslShPath);

            using var process = new Process { StartInfo = psi };
            process.Start();

            var channel = System.Threading.Channels.Channel.CreateUnbounded<string>();
            _ = Task.Run(async () =>
            {
                await foreach (var line in ReadStreamAsync(process.StandardOutput, ct))
                    await channel.Writer.WriteAsync(line, ct);
            }, ct);
            _ = Task.Run(async () =>
            {
                await foreach (var line in ReadStreamAsync(process.StandardError, ct))
                    await channel.Writer.WriteAsync(line, ct);
            }, ct);
            _ = Task.Run(async () =>
            {
                await process.WaitForExitAsync(ct);
                channel.Writer.Complete();
            }, ct);

            await foreach (var line in channel.Reader.ReadAllAsync(ct))
                yield return line;
        }
        finally
        {
            try { File.Delete(tempSh); } catch { }
        }
    }

    // ────────── 内部ヘルパー ──────────

    /// <summary>docker compose コマンドを実行し、先頭にコマンド文字列を表示してからストリーミングする。</summary>
    private static async IAsyncEnumerable<string> RunComposeStreamAsync(
        string workDir,
        string[] args,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return $"> docker compose {string.Join(' ', args)}";
        yield return string.Empty;

        await foreach (var line in StreamProcessAsync(workDir, args, ct))
            yield return line;
    }

    /// <summary>
    /// docker compose プロセスを起動し、stdout/stderr を Channel でマージしてストリーミングする。
    /// Channel を使うことで両ストリームをブロッキングなく並列に読める。
    /// </summary>
    private static async IAsyncEnumerable<string> StreamProcessAsync(
        string workDir,
        string[] args,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var process = CreateProcess(workDir, args);
        process.Start();

        var channel = System.Threading.Channels.Channel.CreateUnbounded<string>();
        _ = Task.Run(async () =>
        {
            await foreach (var line in ReadStreamAsync(process.StandardOutput, ct))
                await channel.Writer.WriteAsync(line, ct);
        }, ct);
        _ = Task.Run(async () =>
        {
            await foreach (var line in ReadStreamAsync(process.StandardError, ct))
                await channel.Writer.WriteAsync(line, ct);
        }, ct);
        _ = Task.Run(async () =>
        {
            await process.WaitForExitAsync(ct);
            channel.Writer.Complete();
        }, ct);

        await foreach (var line in channel.Reader.ReadAllAsync(ct))
            yield return line;
    }

    /// <summary>docker direct（compose なし）をストリーミングするヘルパー。CleanupOrphan で使用。</summary>
    private static async IAsyncEnumerable<string> StreamDockerDirectAsync(
        string[] args,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var proc = CreateDockerDirectProcess(args);
        proc.Start();
        var ch = System.Threading.Channels.Channel.CreateUnbounded<string>();
        _ = Task.Run(async () => { await foreach (var l in ReadStreamAsync(proc.StandardOutput, ct)) await ch.Writer.WriteAsync(l, ct); }, ct);
        _ = Task.Run(async () => { await foreach (var l in ReadStreamAsync(proc.StandardError,  ct)) await ch.Writer.WriteAsync(l, ct); }, ct);
        _ = Task.Run(async () => { await proc.WaitForExitAsync(ct); ch.Writer.Complete(); }, ct);
        await foreach (var line in ch.Reader.ReadAllAsync(ct)) yield return line;
    }

    /// <summary>docker direct（compose なし）を実行して stdout を文字列で返す。CleanupOrphan で使用。</summary>
    private static async Task<string> RunDockerDirectOutputAsync(string[] args, CancellationToken ct = default)
    {
        try
        {
            using var proc = CreateDockerDirectProcess(args);
            proc.Start();
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return output.Trim();
        }
        catch { return ""; }
    }

    /// <summary>StreamReader から1行ずつ非同期で読み込む。EOF または CancellationToken で終了。</summary>
    private static async IAsyncEnumerable<string> ReadStreamAsync(
        StreamReader reader,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line;
            try { line = await reader.ReadLineAsync(ct); }
            catch { yield break; }
            if (line is null) yield break;
            yield return line;
        }
    }

    /// <summary>docker compose の出力を一括取得して文字列で返す。ポーリング用。</summary>
    private static async Task<string> RunComposeOutputAsync(string workDir, string[] args, CancellationToken ct)
    {
        using var process = CreateProcess(workDir, args);
        process.Start();
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return output;
    }

    /// <summary>
    /// wsl.exe -d {distro} --cd {wslWorkDir} -- docker compose {args} を起動する。
    /// workDir は Windows パスを WSL パスに変換して --cd に渡す。
    /// </summary>
    private static Process CreateProcess(string workDir, string[] args)
    {
        var psi = CreateWslPsi(workDir);
        psi.ArgumentList.Add(WslDockerPath);
        psi.ArgumentList.Add("compose");
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        return new Process { StartInfo = psi };
    }

    /// <summary>wsl.exe -d {distro} -- docker {args} を起動する（compose サブコマンドなし）。</summary>
    private static Process CreateDockerDirectProcess(string[] args)
    {
        var psi = CreateWslPsi(null);
        psi.ArgumentList.Add(WslDockerPath);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        return new Process { StartInfo = psi };
    }

    /// <summary>
    /// wsl.exe の共通 ProcessStartInfo を組み立てる。
    /// windowsWorkDir が指定された場合は WindowsToWslPath で変換して --cd に渡す。
    /// stdout/stderr はリダイレクトして .NET 側で読む。
    /// </summary>
    private static ProcessStartInfo CreateWslPsi(string? windowsWorkDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName               = "wsl.exe",
            WorkingDirectory       = "",
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(WslDistribution);
        if (!string.IsNullOrEmpty(windowsWorkDir))
        {
            psi.ArgumentList.Add("--cd");
            psi.ArgumentList.Add(WindowsToWslPath(windowsWorkDir));
        }
        psi.ArgumentList.Add("--");
        return psi;
    }

    /// <summary>
    /// Windows パスを WSL 内パスに変換する。
    ///   C:\foo\bar              →  /mnt/c/foo/bar
    ///   \\wsl$\Ubuntu\home\...  →  /home/...
    ///   \\wsl.localhost\...     →  /home/...
    ///
    /// 注意: \\wsl$\ は7文字。path[7..] でディストリビューション名から始まる部分を切り出す。
    /// </summary>
    public static string WindowsToWslPath(string windowsPath)
    {
        if (windowsPath.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase) ||
            windowsPath.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase))
        {
            // \\wsl$\ = 7文字 / \\wsl.localhost\ = 16文字
            var withoutPrefix = windowsPath.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase)
                ? windowsPath[7..] : windowsPath[16..];
            // "Ubuntu\home\..." → 最初の \ の後が WSL パス
            var slashIdx = withoutPrefix.IndexOf('\\');
            return slashIdx >= 0
                ? withoutPrefix[slashIdx..].Replace('\\', '/')
                : "/";
        }
        // ドライブレター形式: C:\... → /mnt/c/...
        if (windowsPath.Length >= 2 && windowsPath[1] == ':')
        {
            var drive = char.ToLower(windowsPath[0]);
            var rest  = windowsPath[2..].Replace('\\', '/');
            return $"/mnt/{drive}{rest}";
        }
        return windowsPath.Replace('\\', '/');
    }
}
