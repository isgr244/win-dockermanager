namespace DockerManager.Models;

public class ComposeProject
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ComposeFilePath { get; init; } = string.Empty;
    public string Directory => System.IO.Path.GetDirectoryName(ComposeFilePath) ?? string.Empty;
    public ProjectStatus Status { get; set; } = ProjectStatus.Unknown;
}

public enum ProjectStatus
{
    Unknown,
    Running,
    PartiallyRunning,
    Stopped,
    Restarting,
}
