using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPMessenger;

/// <summary>The app's own colours, for light and dark mode. Used as DynamicResource, so they follow when Windows changes.</summary>
public static partial class Look
{
    /// <summary>The colour behind a face, for the ring around its status. Set on what is around it.</summary>
    public static readonly DependencyProperty RingProperty = Inherited("Ring");
    public static Brush GetRing(DependencyObject o) => (Brush)o.GetValue(RingProperty);
    public static void SetRing(DependencyObject o, Brush value) => o.SetValue(RingProperty, value);

    /// <summary>The colour of quieter text in a bubble.</summary>
    public static readonly DependencyProperty MetaProperty = Inherited("Meta");
    public static Brush GetMeta(DependencyObject o) => (Brush)o.GetValue(MetaProperty);
    public static void SetMeta(DependencyObject o, Brush value) => o.SetValue(MetaProperty, value);

    static DependencyProperty Inherited(string name) => DependencyProperty.RegisterAttached(name, typeof(Brush), typeof(Look),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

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
        ("#EEF1F5", "#1B1F24", "Page WindowBackground"),
        ("#F8F9FB", "#20252B", "ListBoxBackground"),
        ("#E0E5EA", "#2D333A", "Line"),
        ("#FFFFFF", "#0A1A2A", "TextOnAccentFillColorPrimaryBrush"),
        ("#DFEBF8", "#2B3846", "ListBoxItemSelectedBackgroundThemeBrush ListBoxItemSelectedBackgroundPointerOverThemeBrush ListBoxItemSelectedBackgroundPressedThemeBrush"),
        ("#EDF1F5", "#272D34", "ListBoxItemUnselectedBackgroundPointerOverThemeBrush"),
        // Buttons and boxes
        ("#FFFFFF", "#272D34", """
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

    static (bool Dark, bool HighContrast)? applied;

    public static void Apply()
    {
        var all = Application.Current.Resources;
        var dark = Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color.R: > 128 };
        // Every colour is looked for in all windows, so only when they really change, and all at once.
        if (!SystemParameters.HighContrast && applied == (dark, false)) return;
        applied = (dark, SystemParameters.HighContrast);
        all.BeginInit();
        void Set(string name, string inDark, string inLight) => all[name] = Paint(dark ? inDark : inLight);
        Set("Paper", "#15181C", "#FFFFFF"); // behind the messages
        Set("Ink", "#F1F4F7", "#1A1F25");
        Set("Sub", "#A5AFBA", "#5A6470"); // quieter text
        Set("Mine", "#1C4C7A", "#D5E7F9");
        Set("MineSub", "#C4D9EC", "#3F566C");
        Set("MineQuote", "#173F66", "#C3DBF3");
        Set("Theirs", "#272D34", "#EFF2F5");
        Set("Star", "#FFC83D", "#B36B00");
        Set("Bad", "#FFB4AB", "#B3261E"); // a message that was not sent
        Set("Link", "#8CCBFF", "#004E9C");
        Set("Read", "#8CCBFF", "#0067C0");
        Set("Field", "#272D34", "#FFFFFF");
        Set("CardLine", "#363D45", "#E0E5EA"); // around and in a card of the settings
        Set("Inset", "#1D2228", "#FFFFFF"); // a box on a card
        Set("Edge", "#4A5663", "#C3CCD5"); // around it
        Set("Off", "#8D98A4", "#7A8591"); // a switch
        Set("SoftButton", "#36404B", "#FFFFFF");
        Set("SoftLine", "#4A5663", "#E0E5EA");
        all["ControlCornerRadius"] = new CornerRadius(6); // more would turn check boxes into circles
        foreach (var (inLight, inDark, names) in Own)
            foreach (var name in names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (SystemParameters.HighContrast) all.Remove(name); // whoever needs these colours keeps them
                else Set(name, inDark, inLight);
        if (SystemParameters.HighContrast) all["Page"] = all["Line"] = SystemColors.WindowBrush;
        all.EndInit();
        foreach (Window w in Application.Current.Windows) PaintTitle(w);
    }

    /// <summary>The app's own icon, large enough for any place.</summary>
    public static ImageSource Logo { get; } = BitmapDecoder.Create(new Uri("pack://application:,,,/IPMessenger;component/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
        .Frames.MaxBy(f => f.PixelWidth)!;

    /// <summary>A red spot with a number, for the taskbar button.</summary>
    public static ImageSource Badge(int number)
    {
        var text = new FormattedText(number > 9 ? "9+" : $"{number}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new(new("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), number > 9 ? 10 : 12, Brushes.White, 1);
        var image = new DrawingImage(new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing(Paint("#D13438"), null, new EllipseGeometry(new Point(8, 8), 8, 8)),
                new GeometryDrawing(Brushes.White, null, text.BuildGeometry(new(8 - text.Width / 2, 8 - text.Height / 2)))
            }
        });
        image.Freeze();
        return image;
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
}

/// <summary>A text, and the time next to its last line if there is room, else below it.</summary>
public class TextAndTime : Panel
{
    const double Gap = 12, Below = 4;
    bool beside;

    protected override Size MeasureOverride(Size available)
    {
        var (text, time) = (InternalChildren[0], InternalChildren[1]);
        text.Measure(available);
        time.Measure(available);
        var (a, b) = (text.DesiredSize, time.DesiredSize);
        beside = a.Width > 0 && a.Width + Gap + b.Width <= available.Width;
        return beside ? new(a.Width + Gap + b.Width, Math.Max(a.Height, b.Height)) : new(Math.Max(a.Width, b.Width), a.Height + (a.Height > 0 ? Below : 0) + b.Height);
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
