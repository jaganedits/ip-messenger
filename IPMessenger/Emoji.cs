using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPMessenger;

/// <summary>Emoji in colour. WPF draws them in black and white only, so Windows' Direct2D draws them. Use l:Emoji.Text in place of Text.</summary>
public static unsafe partial class Emoji
{
    // Older signs that are emoji by themselves. Others, such as ❤, are when U+FE0F follows.
    const string Old = "⌚⌛⏩⏪⏫⏬⏰⏳◽◾☔☕♈♉♊♋♌♍♎♏♐♑♒♓♿⚓⚡⚪⚫⚽⚾⛄⛅⛎⛔⛪⛲⛳⛵⛺⛽✅✊✋✨❌❎❓❔❕❗➕➖➗➰➿⬛⬜⭐⭕";

    /// <summary>One visible character. Very long ones are not emoji but someone playing with the text.</summary>
    static bool Is(string one) => one.Length <= 40 && (one.Contains('\uFE0F') || Old.Contains(one[0])
        || Rune.TryGetRuneAt(one, 0, out var r) && r.Value is >= 0x1F000 and < 0x1FB00) && !one.Contains('\uFE0E');

    /// <summary>The text in pieces, each emoji by itself.</summary>
    public static IEnumerable<(string Text, bool Emoji)> Split(string text)
    {
        var plain = 0;
        for (int i = 0, n; i < text.Length; i += n)
        {
            n = StringInfo.GetNextTextElementLength(text, i);
            if (!Is(text.Substring(i, n))) continue;
            if (i > plain) yield return (text[plain..i], false);
            yield return (text.Substring(i, n), true);
            plain = i + n;
        }
        if (plain < text.Length) yield return (text[plain..], false);
    }

    public static bool In(string text) => Split(text).Any(p => p.Emoji);

    public static IEnumerable<Inline> Show(string text) =>
        Split(text).Select(p => p.Emoji ? (Inline)new InlineUIContainer(new Sign(p.Text)) : new Run(p.Text));

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Emoji), new(null, Changed));
    public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string value) => o.SetValue(TextProperty, value);

    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not TextBlock block) return;
        var text = e.NewValue as string ?? "";
        block.Inlines.Clear();
        block.Inlines.AddRange(Show(text));
        // With … at the end, WPF would draw emoji from the cut part on top of it.
        block.TextTrimming = In(text) ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        AutomationProperties.SetName(block, text); // a screen reader cannot read the drawn ones
    }

    /// <summary>Opens the emoji panel of Windows (Win + .), which types into the box that has the focus.</summary>
    public static void OpenPanel()
    {
        const byte Win = 0x5B, Dot = 0xBE;
        keybd_event(Win, 0, 0, 0); keybd_event(Dot, 0, 0, 0);
        keybd_event(Dot, 0, 2, 0); keybd_event(Win, 0, 2, 0);
    }

    /// <summary>Set on a text box, where people write. The box itself can only draw them in black and white.</summary>
    public static readonly DependencyProperty InColourProperty = DependencyProperty.RegisterAttached("InColour", typeof(bool), typeof(Emoji), new(false, (o, _) =>
        ((TextBox)o).Loaded += (_, _) =>
        {
            var box = (TextBox)o;
            if (AdornerLayer.GetAdornerLayer(box) is { } layer && layer.GetAdorners(box)?.Any(a => a is Cover) != true) layer.Add(new Cover(box));
        }));
    public static bool GetInColour(DependencyObject o) => (bool)o.GetValue(InColourProperty);
    public static void SetInColour(DependencyObject o, bool value) => o.SetValue(InColourProperty, value);

    /// <summary>Lies on top of a text box and draws each emoji over the black and white one.</summary>
    sealed class Cover : Adorner
    {
        readonly TextBox box;
        bool any;

        public Cover(TextBox box) : base(box)
        {
            this.box = box;
            IsHitTestVisible = false;
            box.TextChanged += (_, _) => Again(In(box.Text));
            box.SelectionChanged += (_, _) => Again(any);
            box.SizeChanged += (_, _) => Again(any);
            box.IsVisibleChanged += (_, _) => Again(any);
            box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Again(any)));
            any = In(box.Text);
        }

        void Again(bool now)
        {
            if (!now && !any) return;
            any = now;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext to)
        {
            if (!any || !box.IsVisible) return;
            if (!box.IsMeasureValid || !box.IsArrangeValid) box.UpdateLayout();
            var (size, dpi) = (box.FontSize, VisualTreeHelper.GetDpi(box).PixelsPerDip);
            var (from, until) = (box.SelectionStart, box.SelectionStart + box.SelectionLength);
            var back = (Brush)box.FindResource("Field");
            to.PushClip(new RectangleGeometry(new(0, 0, box.ActualWidth, box.ActualHeight)));
            var at = 0;
            foreach (var (text, emoji) in Split(box.Text))
            {
                var start = at;
                at += text.Length;
                if (!emoji || Picture(text, (int)Math.Round(size * dpi)) is not { } image) continue;
                var place = box.GetRectFromCharacterIndex(start);
                var end = box.GetRectFromCharacterIndex(at - 1, trailingEdge: true);
                if (place.IsEmpty || end.IsEmpty || place.Bottom < 0 || place.Top > box.ActualHeight) continue;
                var whole = new Rect(place.X, place.Y, Math.Max(1, end.X - place.X), place.Height);
                to.DrawRectangle(back, null, new(whole.X + 1, whole.Y, Math.Max(0, whole.Width - 1), whole.Height)); // the line where one writes stays in sight
                to.DrawImage(image, new(whole.X, whole.Y, image.PixelWidth / dpi, image.PixelHeight / dpi));
                if (start >= until || at <= from) continue;
                to.PushOpacity(box.SelectionOpacity);
                to.DrawRectangle(box.SelectionBrush, null, whole);
                to.Pop();
            }
            to.Pop();
        }
    }

    /// <summary>One emoji, as large as the text around it.</summary>
    sealed class Sign(string emoji) : FrameworkElement
    {
        const double Above = 1.08; // the part over the line the letters stand on, in font sizes

        (ImageSource? Image, double Width, double Height) Look()
        {
            var (size, dpi) = (TextElement.GetFontSize(this), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var image = Picture(emoji, (int)Math.Round(size * dpi));
            return image is null ? (null, size * 1.4, size * 1.4) : (image, image.PixelWidth / dpi, image.PixelHeight / dpi);
        }

        // The lower part hangs out below, as with the letter g.
        protected override Size MeasureOverride(Size available) => new(Look().Width, TextElement.GetFontSize(this) * Above);

        protected override void OnRender(DrawingContext to)
        {
            var (image, width, height) = Look();
            if (image is not null) to.DrawImage(image, new(0, 0, width, height));
            else to.DrawText(new(emoji, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new("Segoe UI Emoji"),
                TextElement.GetFontSize(this), TextElement.GetForeground(this), 1), new(0, 0));
        }
    }

    // --- Drawing

    static readonly Dictionary<(string, int), BitmapSource?> drawn = [];

    /// <summary>Null if Windows cannot draw it.</summary>
    public static BitmapSource? Picture(string emoji, int size)
    {
        if (drawn.TryGetValue((emoji, size), out var ready)) return ready;
        if (drawn.Count > 2000) drawn.Clear();
        BitmapSource? made = null;
        try { made = Draw(emoji, size); }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or NotImplementedException or OutOfMemoryException) { }
        return drawn[(emoji, size)] = made;
    }

    static nint direct2D, directWrite, imaging;

    struct Metrics { public float Left, Top, Width, WidthWithSpaces, Height, MaxWidth, MaxHeight; public int Depth, Lines; }
    struct Target { public int Type, Format, Alpha; public float DpiX, DpiY; public int Usage, Level; }
    struct Tint { public float R, G, B, A; }
    readonly record struct Spot(float X, float Y);

    /// <summary>Function number n of a COM object, counted as in the Windows header files.</summary>
    static void* Fn(nint o, int n) => (*(void***)o)[n];
    static void Ok(int result) => Marshal.ThrowExceptionForHR(result);

    static BitmapSource Draw(string emoji, int size)
    {
        if (direct2D == 0) Ok(D2D1CreateFactory(0, new("06152247-6f50-465a-9245-118bfd3b6007"), 0, out direct2D));
        if (directWrite == 0) Ok(DWriteCreateFactory(0, new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out directWrite));
        if (imaging == 0) Ok(CoCreateInstance(new("cacaf262-9370-4615-a13b-9f5539da4c0a"), 0, 1, new("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), out imaging));

        nint format = 0, layout = 0, bitmap = 0, target = 0, brush = 0;
        try
        {
            fixed (char* font = "Segoe UI Emoji", place = "en-us", text = emoji)
            {
                Ok(((delegate* unmanaged<nint, char*, nint, int, int, int, float, char*, nint*, int>)Fn(directWrite, 15))(directWrite, font, 0, 400, 0, 5, size, place, &format)); // CreateTextFormat
                Ok(((delegate* unmanaged<nint, char*, int, nint, float, float, nint*, int>)Fn(directWrite, 18))(directWrite, text, emoji.Length, format, 10000, 10000, &layout)); // CreateTextLayout
            }
            Metrics m;
            Ok(((delegate* unmanaged<nint, Metrics*, int>)Fn(layout, 60))(layout, &m)); // GetMetrics
            var (w, h) = (Math.Clamp((int)Math.Ceiling(m.Width), 1, size * 6), Math.Clamp((int)Math.Ceiling(m.Height), 1, size * 3));

            var pixels = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910"); // Pbgra32
            Ok(((delegate* unmanaged<nint, int, int, Guid*, int, nint*, int>)Fn(imaging, 17))(imaging, w, h, &pixels, 1, &bitmap)); // CreateBitmap
            var how = new Target { Format = 87, Alpha = 1, DpiX = 96, DpiY = 96 };
            Ok(((delegate* unmanaged<nint, nint, Target*, nint*, int>)Fn(direct2D, 13))(direct2D, bitmap, &how, &target)); // CreateWicBitmapRenderTarget
            var grey = new Tint { R = 0.5f, G = 0.5f, B = 0.5f, A = 1 }; // only for signs without colours
            Ok(((delegate* unmanaged<nint, Tint*, nint, nint*, int>)Fn(target, 8))(target, &grey, 0, &brush)); // CreateSolidColorBrush

            var none = new Tint();
            ((delegate* unmanaged<nint, void>)Fn(target, 48))(target); // BeginDraw
            ((delegate* unmanaged<nint, Tint*, void>)Fn(target, 47))(target, &none); // Clear
            ((delegate* unmanaged<nint, Spot, nint, nint, int, void>)Fn(target, 28))(target, default, layout, brush, 4); // DrawTextLayout, in colour
            Ok(((delegate* unmanaged<nint, long*, long*, int>)Fn(target, 49))(target, null, null)); // EndDraw

            var data = new byte[w * h * 4];
            fixed (byte* to = data) Ok(((delegate* unmanaged<nint, nint, int, int, byte*, int>)Fn(bitmap, 7))(bitmap, 0, w * 4, data.Length, to)); // CopyPixels
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, data, w * 4);
            image.Freeze();
            return image;
        }
        finally
        {
            foreach (var o in (ReadOnlySpan<nint>)[brush, target, bitmap, layout, format]) if (o != 0) Marshal.Release(o);
        }
    }

    [LibraryImport("d2d1.dll")] private static partial int D2D1CreateFactory(int threads, in Guid id, nint options, out nint made);
    [LibraryImport("dwrite.dll")] private static partial int DWriteCreateFactory(int shared, in Guid id, out nint made);
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(in Guid type, nint outer, int where, in Guid id, out nint made);
    [LibraryImport("user32.dll")] private static partial void keybd_event(byte key, byte scan, uint flags, nint extra);
}
