namespace TrackFerry.Desktop.Services;

public enum WindowBackdropPreference
{
    Acrylic,
    Mica,
    Solid
}

internal static class WindowMaterial
{
    public const WindowBackdropPreference Default = WindowBackdropPreference.Acrylic;

    public static double SheetTint(WindowBackdropPreference backdrop, bool dark) =>
        backdrop == WindowBackdropPreference.Solid ? 1 : dark ? 0.43 : 0.39;

    public static double Stroke(double width, double scale) =>
        Math.Max(1, Math.Round(width * scale, MidpointRounding.AwayFromZero)) / scale;

    public static double LineCenter(double position, double width, double scale) =>
        Math.Round((position - width / 2) * scale) / scale + width / 2;

    public static WindowBackdropPreference FromPreference(string? saved) =>
        Enum.TryParse<WindowBackdropPreference>(saved, true, out var value) && Enum.IsDefined(value)
            ? value : Default;

    public static byte ShellAlpha(WindowBackdropPreference backdrop, bool dark) => backdrop switch
    {
        WindowBackdropPreference.Acrylic => dark ? (byte)60 : (byte)48,
        WindowBackdropPreference.Mica => dark ? (byte)80 : (byte)68,
        _ => 255
    };

    public static byte PanelAlpha(WindowBackdropPreference backdrop, bool dark) => backdrop switch
    {
        WindowBackdropPreference.Acrylic => dark ? (byte)184 : (byte)196,
        WindowBackdropPreference.Mica => dark ? (byte)206 : (byte)216,
        _ => 255
    };
}
