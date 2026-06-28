using System;

namespace DockerManager.Models;

public class CustomButton
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Label { get; set; } = "ボタン";
    public string IconPath { get; set; } = "";
    public string Commands { get; set; } = "";
}
