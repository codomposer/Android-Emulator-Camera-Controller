namespace AndroidImageCamera.Models;

internal sealed class AppSettings
{
    public string? AndroidSdkPath { get; set; }
    public string? SelectedAvd { get; set; }
    public string CameraDirection { get; set; } = "front";
    public bool UseVirtualScene { get; set; }
    public CameraConfiguration? Cameras { get; set; }
    public string? SelectedImage { get; set; }
    public ImageFraming? Framing { get; set; }
    public bool FillWall { get; set; }
    public bool ShowOnWall { get; set; } = true;
    public bool ShowOnTable { get; set; }
    public string? TableImage { get; set; }
    public ImageFraming? TableFraming { get; set; }
    public List<string> RecentImages { get; set; } = [];
}
