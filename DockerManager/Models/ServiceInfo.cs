using System.Collections.Generic;

namespace DockerManager.Models;

public class ServiceInfo
{
    public string ServiceName { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public List<PortMapping> Ports { get; set; } = [];
}

public class PortMapping
{
    public int PublishedPort { get; set; }
    public int TargetPort { get; set; }
    public string Protocol { get; set; } = "tcp";
    public string HostIp { get; set; } = "0.0.0.0";

    // 0.0.0.0 / :: は localhost に正規化
    public string DisplayHost => HostIp is "0.0.0.0" or "::" or "" ? "localhost" : HostIp;

    // HTTP URL として扱えるかどうか（DB系ポートは除外）
    private static readonly HashSet<int> NonWebPorts = [5432, 3306, 1433, 6379, 27017, 5672, 15672, 9200, 9300];

    public bool IsWebPort => Protocol == "tcp" && !NonWebPorts.Contains(PublishedPort);

    public string Url => IsWebPort
        ? $"http://{DisplayHost}:{PublishedPort}"
        : $"{DisplayHost}:{PublishedPort}";
}
