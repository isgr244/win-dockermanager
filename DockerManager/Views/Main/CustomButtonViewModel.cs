using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using DockerManager.Models;

namespace DockerManager.Views.Main;

public partial class CustomButtonViewModel : ObservableObject
{
    public CustomButton Model { get; }

    public string Label => Model.Label;
    public string IconPath => Model.IconPath;
    public bool HasIcon => File.Exists(Model.IconPath);

    public CustomButtonViewModel(CustomButton model) => Model = model;
}
