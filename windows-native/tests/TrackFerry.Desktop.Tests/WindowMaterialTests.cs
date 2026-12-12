using TrackFerry.Desktop.Services;
using Xunit;

namespace TrackFerry.Desktop.Tests;

public sealed class WindowMaterialTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("99")]
    public void FreshAndLegacyPreferencesUseAcrylic(string? saved)
    {
        Assert.Equal(WindowBackdropPreference.Acrylic, WindowMaterial.Default);
        Assert.Equal(WindowBackdropPreference.Acrylic, WindowMaterial.FromPreference(saved));
    }

    [Theory]
    [InlineData("Acrylic", WindowBackdropPreference.Acrylic)]
    [InlineData("mica", WindowBackdropPreference.Mica)]
    [InlineData("Solid", WindowBackdropPreference.Solid)]
    public void ExplicitSelectionSurvivesReload(string saved, WindowBackdropPreference expected)
    {
        Assert.Equal(expected, WindowMaterial.FromPreference(saved));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowsStayTranslucentWhileTextPanelsHaveMoreTint(bool dark)
    {
        foreach (var backdrop in new[] { WindowBackdropPreference.Acrylic, WindowBackdropPreference.Mica })
        {
            var shell = WindowMaterial.ShellAlpha(backdrop, dark);
            var panel = WindowMaterial.PanelAlpha(backdrop, dark);
            Assert.InRange((int)shell, 1, 127);
            Assert.InRange((int)panel, 128, 254);
        }
        Assert.Equal(255, WindowMaterial.ShellAlpha(WindowBackdropPreference.Solid, dark));
        Assert.Equal(255, WindowMaterial.PanelAlpha(WindowBackdropPreference.Solid, dark));
    }
}
