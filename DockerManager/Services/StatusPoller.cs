// StatusPoller.cs
// 一定間隔でプロジェクトのコンテナ状態を問い合わせ、UI に通知するバックグラウンドタスク。
// ────────────────────────────────────────────────────────────────
// 動作:
//   • Start() を呼ぶと既存のタスクを停止して新しいタスクを起動する。
//   • 初回チェックは Start() 直後に即実行する（ポーリング間隔を待たない）。
//   • 各プロジェクトの Status を直接書き換えた後、onUpdated コールバックで
//     UI スレッドへ変更を通知する（ViewModelの NotifyStatusChanged 経由）。
//   • 孤立プロジェクト（IsOrphan = true）はポーリング対象に含めない。
//     WSL パス形式のまま Directory を持つため docker compose ps が失敗するため。
// ────────────────────────────────────────────────────────────────

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DockerManager.Models;

namespace DockerManager.Services;

public sealed class StatusPoller : IDisposable
{
    private readonly TimeSpan _interval;
    private CancellationTokenSource? _cts;
    private Task? _task;

    /// <param name="interval">ポーリング間隔（デフォルト 10 秒）</param>
    public StatusPoller(TimeSpan? interval = null)
    {
        _interval = interval ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>
    /// ポーリングを開始する。すでに動いている場合は停止してから再起動する。
    /// </summary>
    /// <param name="projects">監視対象プロジェクトリスト（孤立プロジェクトは含めないこと）</param>
    /// <param name="onUpdated">状態更新後に呼び出されるコールバック（UI スレッドへの Post を行うこと）</param>
    public void Start(IReadOnlyList<ComposeProject> projects, Action onUpdated)
    {
        Stop();
        _cts  = new CancellationTokenSource();
        var ct = _cts.Token;
        _task = Task.Run(async () =>
        {
            // 初回は即時チェック
            foreach (var project in projects)
            {
                if (ct.IsCancellationRequested) return;
                project.Status = await DockerService.GetStatusAsync(project, ct);
            }
            onUpdated();

            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var project in projects)
                {
                    if (ct.IsCancellationRequested) return;
                    project.Status = await DockerService.GetStatusAsync(project, ct);
                }
                onUpdated();
            }
        }, ct);
    }

    /// <summary>ポーリングを停止する。</summary>
    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts  = null;
    }

    public void Dispose() => Stop();
}
