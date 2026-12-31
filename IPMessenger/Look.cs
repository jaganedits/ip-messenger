using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace IPMessenger;

/// <summary>The colours of the chat, for light and dark mode. Used as DynamicResource, so they follow when Windows changes.</summary>
public static class Look
{
    public static void Apply()
    {
        var all = Application.Current.Resources;
        var dark = Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color.R: > 128 };
        void Set(string name, string inDark, string inLight) => all[name] = Paint(dark ? inDark : inLight);
        Set("Mine", "#144D37", "#D3F8CF");
        Set("Theirs", "#262929", "#FFFFFF");
        Set("Link", "#8AC8FF", "#004E9C");
        Set("Read", "#53BDEB", "#0A84D0");
        all["Paper"] = Paper(Paint(dark ? "#161818" : "#E7ECEA"), Paint(dark ? "#12FFFFFF" : "#12000000"));
    }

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
