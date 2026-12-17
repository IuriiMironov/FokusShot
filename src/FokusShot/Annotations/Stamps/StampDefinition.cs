using System.Windows;
using System.Windows.Media;
using FokusShot.Core;

namespace FokusShot.Annotations.Stamps;

public enum StampCategory
{
    ZraKip,
    Arrows,
    Statuses,
    Shapes,
    Custom
}

public static class StampCategoryHelper
{
    public static string GetDisplayName(StampCategory category) => category switch
    {
        StampCategory.Statuses => LocalizationService.Get("StampCat_Statuses"),
        StampCategory.Shapes => LocalizationService.Get("StampCat_Shapes"),
        StampCategory.Arrows => LocalizationService.Get("StampCat_Arrows"),
        StampCategory.ZraKip => LocalizationService.Get("StampCat_ZraKip"),
        StampCategory.Custom => LocalizationService.Get("StampCat_Custom"),
        _ => category.ToString()
    };
}

public sealed class StampDefinition
{
    private readonly string _defaultName;
    private readonly string _defaultShortName;

    public string Id { get; }
    public string Name => Category == StampCategory.Custom
        ? _defaultName
        : LocalizationService.Get($"Stamp_{Id}_Name", _defaultName);
    public string ShortName => Category == StampCategory.Custom
        ? _defaultShortName
        : LocalizationService.Get($"Stamp_{Id}_Short", _defaultShortName);
    public StampCategory Category { get; }
    public double DefaultWidth { get; }
    public double DefaultHeight { get; }
    public bool SupportsEditableLabel { get; }
    public string DefaultLabel { get; }
    public System.Windows.Point LabelAnchorNormalized { get; }
    public Action<DrawingContext, Rect, System.Windows.Media.Color, double> RenderGeometry { get; }

    public StampDefinition(
        string id,
        string name,
        string shortName,
        StampCategory category,
        double defaultWidth,
        double defaultHeight,
        Action<DrawingContext, Rect, System.Windows.Media.Color, double> renderGeometry,
        bool supportsEditableLabel = false,
        string defaultLabel = "",
        System.Windows.Point? labelAnchorNormalized = null)
    {
        Id = id;
        _defaultName = name;
        _defaultShortName = shortName;
        Category = category;
        DefaultWidth = defaultWidth;
        DefaultHeight = defaultHeight;
        RenderGeometry = renderGeometry;
        SupportsEditableLabel = supportsEditableLabel;
        DefaultLabel = defaultLabel;
        LabelAnchorNormalized = labelAnchorNormalized ?? new System.Windows.Point(0.5, 0.5);
    }
}
