using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FokusShot.Annotations.Stamps;
using FokusShot.Core;

namespace FokusShot.Controls;

public partial class StampPickerPopup : System.Windows.Controls.UserControl
{
    private StampCategory _currentCategory = StampCategory.Statuses;
    private System.Windows.Media.Color _previewColor = System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30);
    private string _selectedStampId = "status_check";
    private List<string> _recentIds = new();
    private List<StampCategory> _categoryOrder = new(AppSettings.DefaultStampCategoryOrder);
    private string _rotateHotkeyName = "Space";
    private bool _hasConfiguredOnce;
    private bool _suppressBackdropEvent;

    public event Action<string>? StampPicked;
    public event Action<bool>? BackdropChanged;
    public event Action? RotateRequested;

    public StampPickerPopup()
    {
        InitializeComponent();
        SetRotateHotkeyLabel("Space");
        RebuildCategoryTabs();
        RebuildItems();
    }

    public void Configure(
        string selectedStampId,
        bool useBackdrop,
        double rotationDegrees,
        IReadOnlyList<string> recentStampIds,
        System.Windows.Media.Color previewColor,
        IReadOnlyList<StampCategory>? categoryOrder = null)
    {
        _selectedStampId = selectedStampId;
        _previewColor = previewColor;
        _recentIds = recentStampIds.ToList();

        var normalizedOrder = SettingsService.NormalizeStampCategoryOrder(categoryOrder);
        bool orderChanged = !_categoryOrder.SequenceEqual(normalizedOrder);
        _categoryOrder = normalizedOrder;

        if (!_hasConfiguredOnce || orderChanged)
        {
            _currentCategory = _categoryOrder[0];
            _hasConfiguredOnce = true;
        }

        _suppressBackdropEvent = true;
        ChkBackdrop.IsChecked = useBackdrop;
        _suppressBackdropEvent = false;

        UpdateRotationLabel(rotationDegrees);
        RebuildCategoryTabs();
        RebuildRecent();
        RebuildItems();
    }

    private void RebuildCategoryTabs()
    {
        if (CategoryTabsPanel is null) return;
        CategoryTabsPanel.Children.Clear();

        var categoriesToShow = new List<StampCategory>(_categoryOrder);
        if (StampCatalog.HasCustomStamps)
            categoriesToShow.Add(StampCategory.Custom);

        if (!categoriesToShow.Contains(_currentCategory))
            _currentCategory = categoriesToShow[0];

        var tabStyle = (Style)FindResource("CategoryTabStyle");
        foreach (var cat in categoriesToShow)
        {
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = StampCategoryHelper.GetDisplayName(cat),
                Style = tabStyle,
                Tag = cat,
                IsChecked = cat == _currentCategory
            };
            rb.Checked += CategoryTab_Checked;
            CategoryTabsPanel.Children.Add(rb);
        }
    }

    public void UpdateRotationLabel(double rotationDegrees)
    {
        TxtRotateLabel.Text = $"↻ 45° ({rotationDegrees:0}°)";
    }

    public void SetRotateHotkeyLabel(string hotkeyName)
    {
        _rotateHotkeyName = hotkeyName;
        BtnRotate.ToolTip = LocalizationService.Format("StampPopup_RotateTip", hotkeyName);
    }

    public void RefreshLocalizedTexts()
    {
        SetRotateHotkeyLabel(_rotateHotkeyName);
        RebuildCategoryTabs();
        RebuildRecent();
        RebuildItems();
    }

    private void CategoryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is System.Windows.Controls.RadioButton rb)
        {
            if (rb.Tag is StampCategory cat)
            {
                _currentCategory = cat;
                RebuildItems();
            }
            else if (rb.Tag is string tag && Enum.TryParse<StampCategory>(tag, out var parsed))
            {
                _currentCategory = parsed;
                RebuildItems();
            }
        }
    }

    private void RebuildRecent()
    {
        RecentPanel.Children.Clear();
        var valid = _recentIds
            .Select(StampCatalog.FindById)
            .Where(d => d is not null)
            .Cast<StampDefinition>()
            .Take(6)
            .ToList();

        if (valid.Count == 0)
        {
            RecentSection.Visibility = Visibility.Collapsed;
            return;
        }

        RecentSection.Visibility = Visibility.Visible;
        foreach (var def in valid)
        {
            RecentPanel.Children.Add(CreateStampTile(def, compact: true));
        }
    }

    private void RebuildItems()
    {
        if (StampsPanel is null) return;
        StampsPanel.Children.Clear();

        foreach (var def in StampCatalog.GetByCategory(_currentCategory))
        {
            StampsPanel.Children.Add(CreateStampTile(def, compact: false));
        }
    }

    private System.Windows.Controls.Button CreateStampTile(StampDefinition def, bool compact)
    {
        bool isSelected = string.Equals(def.Id, _selectedStampId, StringComparison.OrdinalIgnoreCase);

        var preview = new System.Windows.Controls.Image
        {
            Width = compact ? 28 : 36,
            Height = compact ? 28 : 36,
            Source = StampCatalog.CreatePreviewImage(def, _previewColor, compact ? 30 : 38),
            Stretch = Stretch.Uniform
        };

        var stack = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        stack.Children.Add(preview);

        if (!compact)
        {
            stack.Children.Add(new TextBlock
            {
                Text = def.ShortName,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(225, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        var btn = new System.Windows.Controls.Button
        {
            Width = compact ? 42 : 74,
            Height = compact ? 40 : 64,
            Margin = new Thickness(2.5),
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = def.Name,
            Content = stack,
            Template = CreateTileTemplate(isSelected)
        };

        btn.Click += (_, _) =>
        {
            _selectedStampId = def.Id;
            StampPicked?.Invoke(def.Id);
        };

        return btn;
    }

    private static ControlTemplate CreateTileTemplate(bool isSelected)
    {
        var template = new ControlTemplate(typeof(System.Windows.Controls.Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "Bd";
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1.3));
        bd.SetValue(Border.PaddingProperty, new Thickness(3));
        bd.SetValue(Border.BackgroundProperty, new SolidColorBrush(
            isSelected
                ? System.Windows.Media.Color.FromArgb(75, 0, 153, 255)
                : System.Windows.Media.Color.FromArgb(16, 255, 255, 255)));
        bd.SetValue(Border.BorderBrushProperty, new SolidColorBrush(
            isSelected
                ? System.Windows.Media.Color.FromRgb(0x00, 0x99, 0xFF)
                : System.Windows.Media.Color.FromArgb(28, 255, 255, 255)));

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            new SolidColorBrush(System.Windows.Media.Color.FromArgb(55, 255, 255, 255)), "Bd"));
        template.Triggers.Add(hover);

        return template;
    }

    private void Backdrop_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressBackdropEvent) return;
        BackdropChanged?.Invoke(ChkBackdrop.IsChecked == true);
    }

    private void Rotate_Click(object sender, RoutedEventArgs e) => RotateRequested?.Invoke();
}
