using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace IPMessenger;

/// <summary>The app's own colours, for light and dark mode. Used as DynamicResource, so they follow when Windows changes.</summary>
public static partial class Look
{
    // The names that Windows' theme gives to the colours of its buttons, boxes and lists, by the colour they get here.
    static readonly (string Light, string Dark, string Names)[] Own =
    [
        // The blue of the logo
        ("#0067C0", "#5AAAF2", """
            AccentFillColorDefaultBrush AccentButtonBackground ToggleButtonBackgroundChecked ComboBoxItemPillFillBrush ComboBoxBorderBrushFocused
            TextControlBorderBrushFocused TextControlElevationBorderFocusedBrush TextControlFocusedBorderBrush
            CheckBoxCheckBackgroundFillChecked CheckBoxCheckBackgroundStrokeChecked CheckBoxCheckBackgroundFillIndeterminate CheckBoxCheckBackgroundStrokeIndeterminate
            """),
        ("#00529A", "#83C0F6", """
            AccentFillColorSecondaryBrush AccentFillColorTertiaryBrush AccentButtonBackgroundPointerOver AccentButtonBackgroundPressed
            AccentButtonBorderBrush AccentButtonBorderBrushPointerOver
            CheckBoxCheckBackgroundFillCheckedPointerOver CheckBoxCheckBackgroundStrokeCheckedPointerOver
            CheckBoxCheckBackgroundFillCheckedPressed CheckBoxCheckBackgroundStrokeCheckedPressed
            """),
        ("#0067C0", "#1F6FB5", "TextControlSelectionHighlightColor AccentFillColorSelectedTextBackgroundBrush"),
        // Behind everything, and lists on it
        ("#E8EEF4", "#1A2027", "Page WindowBackground"),
        ("#FFFFFF", "#12171C", "ListBoxBackground"),
        ("#F4F7FA", "#1A2027", "Bar"),
        ("#D5DEE7", "#2A333D", "Line"),
        ("#DBE9F7", "#233A50", "ListBoxItemSelectedBackgroundThemeBrush ListBoxItemSelectedBackgroundPointerOverThemeBrush ListBoxItemSelectedBackgroundPressedThemeBrush"),
        ("#F0F4F8", "#1C232B", "ListBoxItemUnselectedBackgroundPointerOverThemeBrush"),
        // Buttons and boxes
        ("#FFFFFF", "#252D36", """
            ButtonBackground ComboBoxBackground TextControlBackground TextControlBackgroundPointerOver TextControlBackgroundFocused
            ComboBoxDropDownBackground ContextMenuBackground ToolTipBackgroundBrush TabViewItemHeaderBackgroundSelected
            """),
        ("#E6EDF4", "#2F3944", "ButtonBackgroundPointerOver ComboBoxBackgroundPointerOver ComboBoxItemBackgroundSelected"),
        ("#D9E3EC", "#1D242C", "ButtonBackgroundPressed ComboBoxBackgroundPressed"),
        ("#BFCBD7", "#3D4957", """
            ButtonBorderBrush ButtonBorderBrushPointerOver ButtonBorderBrushPressed ComboBoxBorderBrush ComboBoxBorderBrushPointerOver ComboBoxBorderBrushPressed
            TextControlElevationBorderBrush TextControlBorderBrush TextControlBorderBrushPointerOver
            ComboBoxDropDownBorderBrush ContextMenuBorderBrush ToolTipBorderBrush TabViewBorderBrush TabViewSelectedItemBorderBrush
            """)
    ];

    /// <param name="theme">As in <see cref="Settings.Theme"/>.</param>
    public static void Use(string theme)
    {
#pragma warning disable WPF0001 // may change in a later .NET, but the app brings its own
        Application.Current.ThemeMode = theme switch { "Light" => ThemeMode.Light, "Dark" => ThemeMode.Dark, _ => ThemeMode.System };
#pragma warning restore WPF0001
        Apply();
    }

    public static void Apply()
    {
        var all = Application.Current.Resources;
        var dark = Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color.R: > 128 };
        void Set(string name, string inDark, string inLight) => all[name] = Paint(dark ? inDark : inLight);
        Set("Mine", "#134A78", "#A8D3FA");
        Set("Theirs", "#262D35", "#FFFFFF");
        Set("Link", "#8AC8FF", "#004E9C");
        Set("Read", "#6CC0FF", "#0067C0");
        all["Paper"] = Paper(Paint(dark ? "#0D1115" : "#D3DEE8"), Paint(dark ? "#12FFFFFF" : "#12000000"));
        all["ControlCornerRadius"] = new CornerRadius(6); // more would turn check boxes into circles
        foreach (var (inLight, inDark, names) in Own)
            foreach (var name in names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (SystemParameters.HighContrast) all.Remove(name); // whoever needs these colours keeps them
                else Set(name, inDark, inLight);
        if (SystemParameters.HighContrast) all["Page"] = all["Bar"] = all["Line"] = SystemColors.WindowBrush;
        foreach (Window w in Application.Current.Windows) PaintTitle(w);
    }

    /// <summary>The title bar gets the colour of the window.</summary>
    public static void PaintTitle(Window w)
    {
        var c = ((SolidColorBrush)Application.Current.Resources["Page"]).Color;
        var color = SystemParameters.HighContrast ? -1 : c.R | c.G << 8 | c.B << 16; // -1: as Windows has it
        if (new WindowInteropHelper(w).Handle is not 0 and var h) _ = DwmSetWindowAttribute(h, 35, color, 4); // Windows 10 has no such colour and leaves it
    }

    /// <summary>Round corners and a shadow for a window without a title bar. Windows 10 has none and leaves it.</summary>
    public static void Round(Window w) => _ = DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 33, 2, 4);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    static SolidColorBrush Paint(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }

    /// <summary>Small icons, faint and a little crooked, from Windows' own icon font.</summary>
    static DrawingBrush Paper(Brush back, Brush icons)
    {
        const string Icons = "\uE8BD\uE76E\uE722\uE734\uE715\uEB51\uE787\uE8D6\uE706\uE8B9\uE774\uE724\uE723\uE823\uE717\uE707";
        const int Cell = 64, Side = 4 * Cell;
        var font = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var all = new DrawingGroup();
        all.Children.Add(new GeometryDrawing(back, null, new RectangleGeometry(new(0, 0, Side, Side))));
        for (var i = 0; i < Icons.Length; i++)
        {
            var (x, y) = (i % 4 * Cell + 20 + i * 7 % 11 - 5, i / 4 * Cell + 20 + i * 5 % 13 - 6);
            var icon = new FormattedText(Icons[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 24, icons, 1).BuildGeometry(new(x, y));
            icon = icon.Clone();
            icon.Transform = new RotateTransform(i * 37 % 50 - 25, x + 12, y + 12);
            all.Children.Add(new GeometryDrawing(icons, null, icon));
        }
        var tile = new Rect(0, 0, Side, Side);
        var paper = new DrawingBrush(all) { TileMode = TileMode.Tile, Viewport = tile, ViewportUnits = BrushMappingMode.Absolute, Viewbox = tile, ViewboxUnits = BrushMappingMode.Absolute };
        RenderOptions.SetCachingHint(paper, CachingHint.Cache); // not drawn again for every step while scrolling
        paper.Freeze();
        return paper;
    }
}

/// <summary>A text, and the time next to its last line if there is room, else below it.</summary>
public class TextAndTime : Panel
{
    const double Gap = 10;
    bool beside;

    protected override Size MeasureOverride(Size available)
    {
        var (text, time) = (InternalChildren[0], InternalChildren[1]);
        text.Measure(available);
        time.Measure(available);
        var (a, b) = (text.DesiredSize, time.DesiredSize);
        beside = a.Width > 0 && a.Width + Gap + b.Width <= available.Width;
        return beside ? new(a.Width + Gap + b.Width, Math.Max(a.Height, b.Height)) : new(Math.Max(a.Width, b.Width), a.Height + b.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (text, time) = (InternalChildren[0], InternalChildren[1]);
        var b = time.DesiredSize;
        text.Arrange(new(0, 0, beside ? Math.Max(0, final.Width - Gap - b.Width) : final.Width, text.DesiredSize.Height));
        time.Arrange(new(Math.Max(0, final.Width - b.Width), Math.Max(0, final.Height - b.Height), b.Width, b.Height));
        return final;
    }
}
