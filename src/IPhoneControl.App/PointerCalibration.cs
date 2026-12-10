namespace IPhoneControl.App;

// Relative HID has no position feedback. This helper retains fractional gain only;
// an alignment click is a local anchor, never a phone click or absolute-position claim.
internal sealed class PointerCalibration
{
    private double remainderX, remainderY;
    public bool AlignmentPending { get; private set; }
    public void BeginAlignment() { Reset(); AlignmentPending = true; }
    public bool ConsumeAlignment()
    {
        if (!AlignmentPending) return false;
        AlignmentPending = false;
        remainderX = remainderY = 0;
        return true;
    }
    public void ClearFractionalMotion() { remainderX = remainderY = 0; }
    public void Reset() { ClearFractionalMotion(); AlignmentPending = false; }
    public (int X, int Y) Scale(int x, int y, double gain)
    {
        if (!double.IsFinite(gain) || gain < 0.1 || gain > 8) throw new ArgumentOutOfRangeException(nameof(gain));
        if (AlignmentPending) return (0, 0);
        double sx = Math.Clamp(x * gain + remainderX, -16000, 16000);
        double sy = Math.Clamp(y * gain + remainderY, -16000, 16000);
        int ix = (int)sx, iy = (int)sy;
        remainderX = sx - ix; remainderY = sy - iy;
        return (ix, iy);
    }
}
