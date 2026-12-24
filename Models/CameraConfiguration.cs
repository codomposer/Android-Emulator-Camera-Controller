namespace AndroidImageCamera.Models;

internal enum CameraSource { AvdDefault, FixedImage, Webcam, VirtualScene }
internal enum CameraFacing { Front, Rear }
internal enum BootMode { Normal, Cold, WithoutSnapshot }

internal sealed record CameraConfiguration(CameraSource Front, CameraSource Rear, string? FrontWebcam = null, string? RearWebcam = null)
{
    public bool RequiresImage => Front == CameraSource.FixedImage || Rear == CameraSource.FixedImage;
    public bool UsesRearScene => Rear == CameraSource.VirtualScene;

    public CameraConfiguration WithImageOn(CameraFacing facing) => facing switch
    {
        CameraFacing.Front => this with { Front = CameraSource.FixedImage, Rear = WithoutFixedImage(Rear) },
        CameraFacing.Rear => this with { Front = WithoutFixedImage(Front), Rear = CameraSource.FixedImage },
        _ => throw new ArgumentOutOfRangeException(nameof(facing))
    };

    public bool UsesTwoWebcams => Front == CameraSource.Webcam && Rear == CameraSource.Webcam;

    // The emulator connects a host webcam to at most one camera: when the rear camera uses a webcam,
    // it skips the front camera's webcam. The camera that was not just chosen falls back to its AVD default.
    public CameraConfiguration WithSingleWebcam(CameraFacing keep) => !UsesTwoWebcams ? this : keep switch
    {
        CameraFacing.Front => this with { Rear = CameraSource.AvdDefault },
        CameraFacing.Rear => this with { Front = CameraSource.AvdDefault },
        _ => throw new ArgumentOutOfRangeException(nameof(keep))
    };

    private static CameraSource WithoutFixedImage(CameraSource source) =>
        source == CameraSource.FixedImage ? CameraSource.AvdDefault : source;
}

internal sealed record WebcamDevice(string Id, string Name)
{
    public string Label => Name == Id ? Id : $"{Name} ({Id})";
}
