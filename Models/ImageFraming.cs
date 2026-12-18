namespace AndroidImageCamera.Models;

internal readonly record struct ImageFraming(double X = 0, double Y = 0, double Zoom = 1, int QuarterTurns = 0)
{
    public static ImageFraming Centered => new(0, 0, 1, 0);
}
