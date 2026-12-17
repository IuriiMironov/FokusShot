using System.Windows;
using FokusShot.Core;
using Xunit;
using Size = System.Windows.Size;

namespace FokusShot.Tests;

public class ToolbarPlacementTests
{
    private static readonly Size ToolbarSize = new(610, 84);

    private static Rect ToolbarRect(ToolbarPlacementResult placement)
    {
        return new Rect(
            placement.X,
            placement.Y,
            ToolbarSize.Width * placement.Scale,
            ToolbarSize.Height * placement.Scale);
    }

    private static void AssertInsideMonitorSafeArea(ToolbarPlacementResult placement, double margin = 8.0)
    {
        var tb = ToolbarRect(placement);
        var mon = placement.MonitorBounds;
        Assert.True(tb.Left >= mon.Left + margin - 0.01, $"Left {tb.Left} < {mon.Left + margin}");
        Assert.True(tb.Right <= mon.Right - margin + 0.01, $"Right {tb.Right} > {mon.Right - margin}");
        Assert.True(tb.Top >= mon.Top + margin - 0.01, $"Top {tb.Top} < {mon.Top + margin}");
        Assert.True(tb.Bottom <= mon.Bottom - margin + 0.01, $"Bottom {tb.Bottom} > {mon.Bottom - margin}");
    }

    private static (IReadOnlyList<Rect> Monitors, double CanvasW, double CanvasH) BuildUserThreeMonitorCanvas(double dpi = 1.5)
    {
        // Exact 3-monitor layout:
        // DISPLAY1: (885, -1080, 1920, 1080)
        // DISPLAY2 (Primary, 4K @ 150%): (0, 0, 3840, 2160)
        // DISPLAY3 (Portrait): (-1080, 0, 1080, 1920)
        var virtualBounds = new Int32Rect(-1080, -1080, 4920, 3240);
        var physicalMonitors = new[]
        {
            new Int32Rect(885, -1080, 1920, 1080),
            new Int32Rect(0, 0, 3840, 2160),
            new Int32Rect(-1080, 0, 1080, 1920)
        };
        double canvasW = virtualBounds.Width / dpi;
        double canvasH = virtualBounds.Height / dpi;
        var monitors = ToolbarPlacementHelper.MapMonitorsToCanvasDip(physicalMonitors, virtualBounds, dpi, dpi, canvasW, canvasH);
        return (monitors, canvasW, canvasH);
    }

    [Theory]
    [InlineData(20, 920, 220, 140)]   // bottom-left corner
    [InlineData(1680, 920, 220, 140)] // bottom-right corner
    [InlineData(20, 20, 220, 140)]    // top-left corner
    [InlineData(1680, 20, 220, 140)]  // top-right corner
    [InlineData(700, 1020, 200, 50)]  // very bottom edge
    public void SingleMonitor1080p_CornerAndEdgeSelections_StayInsideSafeBounds(
        double x, double y, double w, double h)
    {
        var monitors = new[] { new Rect(0, 0, 1920, 1080) };
        var sel = new Rect(x, y, w, h);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 1920, 1080, ToolbarSize);

        Assert.Equal(1.0, res.Scale);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void BottomEdgeSelection_FlipsAboveSelection()
    {
        var monitors = new[] { new Rect(0, 0, 1920, 1080) };
        var sel = new Rect(400, 900, 300, 160);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 1920, 1080, ToolbarSize);

        Assert.True(res.PlacedAboveSelection);
        Assert.Equal(sel.Top - 8 - ToolbarSize.Height, res.Y, 2);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void HorizontalTracking_CentersOnSelectionAcrossMonitor()
    {
        var monitors = new[] { new Rect(0, 0, 1920, 1080) };

        var leftSel = new Rect(400, 300, 200, 150);
        var midSel = new Rect(860, 300, 200, 150);
        var rightSel = new Rect(1320, 300, 200, 150);

        var leftRes = ToolbarPlacementHelper.ComputePlacement(leftSel, monitors, 1920, 1080, ToolbarSize);
        var midRes = ToolbarPlacementHelper.ComputePlacement(midSel, monitors, 1920, 1080, ToolbarSize);
        var rightRes = ToolbarPlacementHelper.ComputePlacement(rightSel, monitors, 1920, 1080, ToolbarSize);

        Assert.Equal(400 + (200 - ToolbarSize.Width) / 2.0, leftRes.X, 2);
        Assert.Equal(860 + (200 - ToolbarSize.Width) / 2.0, midRes.X, 2);
        Assert.Equal(1320 + (200 - ToolbarSize.Width) / 2.0, rightRes.X, 2);
        Assert.True(leftRes.X < midRes.X && midRes.X < rightRes.X);
    }

    [Fact]
    public void ThreeMonitorMixedDpi_Monitor1_TracksHorizontallyAndNeverClips()
    {
        var (monitors, canvasW, canvasH) = BuildUserThreeMonitorCanvas(dpi: 1.5);
        var mon1 = monitors[0]; // [1310 .. 2590] x [0 .. 720] in 1.5 DPI canvas

        var selLeft = new Rect(mon1.Left + 20, mon1.Top + 120, 200, 120);
        var selMid = new Rect(mon1.Left + 540, mon1.Top + 120, 200, 120);
        var selRight = new Rect(mon1.Right - 220, mon1.Top + 120, 200, 120);

        var resLeft = ToolbarPlacementHelper.ComputePlacement(selLeft, monitors, canvasW, canvasH, ToolbarSize);
        var resMid = ToolbarPlacementHelper.ComputePlacement(selMid, monitors, canvasW, canvasH, ToolbarSize);
        var resRight = ToolbarPlacementHelper.ComputePlacement(selRight, monitors, canvasW, canvasH, ToolbarSize);

        Assert.Equal(mon1, resLeft.MonitorBounds);
        Assert.Equal(mon1, resMid.MonitorBounds);
        Assert.Equal(mon1, resRight.MonitorBounds);
        Assert.True(resLeft.X < resMid.X && resMid.X < resRight.X);
        AssertInsideMonitorSafeArea(resLeft);
        AssertInsideMonitorSafeArea(resMid);
        AssertInsideMonitorSafeArea(resRight);
    }

    [Fact]
    public void ThreeMonitorMixedDpi_Monitor3Portrait_StaysInsideLeftAndRightBounds()
    {
        var (monitors, canvasW, canvasH) = BuildUserThreeMonitorCanvas(dpi: 1.5);
        var mon3 = monitors[2]; // [0 .. 720] x [720 .. 2000]

        var selLeft = new Rect(mon3.Left + 10, mon3.Top + 300, 160, 140);
        var selCenter = new Rect(mon3.Left + 260, mon3.Top + 300, 200, 140);
        var selRight = new Rect(mon3.Right - 170, mon3.Top + 300, 160, 140);
        var selBottom = new Rect(mon3.Left + 40, mon3.Bottom - 160, 240, 140);

        foreach (var sel in new[] { selLeft, selCenter, selRight, selBottom })
        {
            var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, canvasW, canvasH, ToolbarSize);
            Assert.Equal(mon3, res.MonitorBounds);
            Assert.Equal(1.0, res.Scale);
            AssertInsideMonitorSafeArea(res);
        }
    }

    [Fact]
    public void ThreeMonitorMixedDpi_Monitor2Primary_StaysWithinMonitor2SafeArea()
    {
        var (monitors, canvasW, canvasH) = BuildUserThreeMonitorCanvas(dpi: 1.5);
        var mon2 = monitors[1]; // [720 .. 3280] x [720 .. 2160]

        var selTopLeft = new Rect(mon2.Left + 10, mon2.Top + 10, 200, 120);
        var selBottomRight = new Rect(mon2.Right - 220, mon2.Bottom - 130, 200, 120);

        var resTL = ToolbarPlacementHelper.ComputePlacement(selTopLeft, monitors, canvasW, canvasH, ToolbarSize);
        var resBR = ToolbarPlacementHelper.ComputePlacement(selBottomRight, monitors, canvasW, canvasH, ToolbarSize);

        Assert.Equal(mon2, resTL.MonitorBounds);
        Assert.Equal(mon2, resBR.MonitorBounds);
        AssertInsideMonitorSafeArea(resTL);
        AssertInsideMonitorSafeArea(resBR);
    }

    [Fact]
    public void UltraNarrowMonitor_ScalesToFit()
    {
        var monitors = new[] { new Rect(0, 0, 540, 960) };
        var sel = new Rect(10, 800, 200, 140);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 540, 960, ToolbarSize);

        Assert.True(res.Scale < 1.0);
        Assert.True(res.Scale >= 0.5);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void TallSidebarSelection_AtLeftAndRightEdges_PlacesToSideWithoutOverlap()
    {
        var monitors = new[] { new Rect(0, 0, 1920, 1080) };

        var leftSidebar = new Rect(0, 0, 900, 1080);
        var resRight = ToolbarPlacementHelper.ComputePlacement(leftSidebar, monitors, 1920, 1080, ToolbarSize);
        Assert.True(resRight.X >= leftSidebar.Right + 8 - 0.01);
        AssertInsideMonitorSafeArea(resRight);
        Assert.True(Rect.Intersect(leftSidebar, ToolbarRect(resRight)).IsEmpty);

        var rightSidebar = new Rect(1220, 0, 700, 1080);
        var resLeft = ToolbarPlacementHelper.ComputePlacement(rightSidebar, monitors, 1920, 1080, ToolbarSize);
        Assert.True(resLeft.X + ToolbarSize.Width <= rightSidebar.Left - 8 + 0.01);
        AssertInsideMonitorSafeArea(resLeft);
        Assert.True(Rect.Intersect(rightSidebar, ToolbarRect(resLeft)).IsEmpty);
    }

    [Fact]
    public void FullScreenSelection_PlacesInsideNearBottom()
    {
        var monitors = new[] { new Rect(0, 0, 1920, 1080) };
        var sel = new Rect(0, 0, 1920, 1080);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 1920, 1080, ToolbarSize);

        Assert.False(res.PlacedAboveSelection);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void MultiMonitorLShape_BottomOfShorterMonitor_FlipsAboveInsteadOfDeadZone()
    {
        var monitors = new[]
        {
            new Rect(0, 0, 1920, 1080),
            new Rect(1920, 0, 2560, 1440)
        };
        var sel = new Rect(300, 960, 300, 100);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 4480, 1440, ToolbarSize);

        Assert.Equal(monitors[0], res.MonitorBounds);
        Assert.True(res.PlacedAboveSelection);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void MultiMonitorVerticallyOffset_TopOfLowerMonitor_StaysOnLowerMonitor()
    {
        var monitors = new[]
        {
            new Rect(0, 0, 1920, 1080),
            new Rect(1920, 360, 1920, 1080)
        };
        var sel = new Rect(2000, 370, 200, 80);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 3840, 1440, ToolbarSize);

        Assert.Equal(monitors[1], res.MonitorBounds);
        AssertInsideMonitorSafeArea(res);
    }

    [Fact]
    public void TinySyntheticCanvas_DoesNotThrowAndReturnsValidNumbers()
    {
        var monitors = Array.Empty<Rect>();
        var sel = new Rect(0, 0, 120, 80);

        var res = ToolbarPlacementHelper.ComputePlacement(sel, monitors, 120, 80, ToolbarSize);

        Assert.False(double.IsNaN(res.X));
        Assert.False(double.IsNaN(res.Y));
        Assert.True(res.Scale >= 0.5 && res.Scale <= 1.0);
    }
}
