using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerManager.Models;

namespace DockerManager.Views.Main;

// PortMapping を View 用にラップ
public partial class PortViewModel : ObservableObject
{
    public string Url { get; }
    public bool IsWebPort { get; }
    public string DisplayText => Url;

    public PortViewModel(PortMapping p)
    {
        Url = p.Url;
        IsWebPort = p.IsWebPort;
    }

    [RelayCommand]
    private void Open()
    {
        try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); }
        catch { }
    }
}

public partial class ServiceInfoViewModel : ObservableObject
{
    public string ServiceName { get; }
    public string State { get; }
    public IReadOnlyList<PortViewModel> Ports { get; }
    public bool HasPorts => Ports.Count > 0;

    public string StateColor => State switch
    {
        "running"   => "#4caf50",
        "restarting"=> "#2196f3",
        "exited" or "dead" => "#f44336",
        _ => "#9e9e9e",
    };

    public string StateText => State switch
    {
        "running"    => "稼働中",
        "restarting" => "再起動中",
        "exited"     => "終了",
        "dead"       => "停止",
        "paused"     => "一時停止",
        _ => State,
    };

    public ServiceInfoViewModel(ServiceInfo info)
    {
        ServiceName = info.ServiceName;
        State = info.State;
        Ports = info.Ports.Select(p => new PortViewModel(p)).ToList();
    }
}
