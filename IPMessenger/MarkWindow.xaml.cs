using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPMessenger;

public enum MarkTool { Pen, Line, Box, Arrow }

/// <summary>One thing drawn on a picture. An arrow points at where it was started and has its note at the end.</summary>
public record Mark(MarkTool Tool, Color Color, List<Point> Points, string Note = "");

/// <summary>Draws marks on a picture: the same on the screen and in the file.</summary>
public class Marks : FrameworkElement
{
    public List<Mark> All { get; } = [];
    public BitmapSource? Picture { get; set; }

    protected override void OnRender(DrawingContext to) { if (Picture is not null) Draw(to, Picture, All); }

    public static BitmapSource On(BitmapSource picture, IEnumerable<Mark> marks)
    {
        var drawing = new DrawingVisual();
        using (var d = drawing.RenderOpen())
        {
            d.DrawImage(picture, new(0, 0, picture.PixelWidth, picture.PixelHeight));
            Draw(d, picture, marks);
        }
        var marked = new RenderTargetBitmap(picture.PixelWidth, picture.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        marked.Render(drawing);
        marked.Freeze();
        return marked;
    }

    static void Draw(DrawingContext to, BitmapSource picture, IEnumerable<Mark> marks)
    {
        // Thicker on a large picture, which is shown smaller in the chat.
        var thick = Math.Max(3, Math.Max(picture.PixelWidth, picture.PixelHeight) / 400.0);
        foreach (var m in marks)
        {
            var brush = new SolidColorBrush(m.Color);
            var pen = new Pen(brush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            var (from, end) = (m.Points[0], m.Points[^1]);
            switch (m.Tool)
            {
                case MarkTool.Pen: to.DrawGeometry(null, pen, new PathGeometry([new PathFigure(from, [new PolyLineSegment(m.Points.Skip(1), true)], false)])); break;
                case MarkTool.Line: to.DrawLine(pen, from, end); break;
                case MarkTool.Box: to.DrawRoundedRectangle(null, pen, new(from, end), 4, 4); break;
                case MarkTool.Arrow:
                    var way = end - from;
                    if (way.Length < 1) break;
                    way.Normalize();
                    var (back, side) = (from + way * thick * 5, new Vector(-way.Y, way.X) * thick * 2.2);
                    to.DrawLine(pen, back, end);
                    to.DrawGeometry(brush, null, new PathGeometry([new PathFigure(from, [new LineSegment(back + side, false), new LineSegment(back - side, false)], true)]));
                    if (m.Note != "") DrawNote(to, picture, m, pen);
                    break;
            }
        }
    }

    static void DrawNote(DrawingContext to, BitmapSource picture, Mark m, Pen pen)
    {
        var gap = pen.Thickness * 2;
        var bright = m.Color.G > 128; // green and yellow cannot be read on white
        var text = new FormattedText(m.Note, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new("Segoe UI"), pen.Thickness * 5.5, pen.Brush, 1)
        {
            MaxTextWidth = Math.Max(1, picture.PixelWidth - 4 * gap)
        };
        var (w, h, end) = (text.Width + 2 * gap, text.Height + gap, m.Points[^1]);
        var x = Math.Clamp(end.X - w / 2, 0, Math.Max(0, picture.PixelWidth - w));
        var y = Math.Clamp(m.Points[0].Y > end.Y ? end.Y - h : end.Y, 0, Math.Max(0, picture.PixelHeight - h));
        to.DrawRoundedRectangle(bright ? Brushes.Black : Brushes.White, pen, new(x, y, w, h), 4, 4);
        to.DrawText(text, new(x + gap, y + gap / 2));
    }
}

/// <summary>Lets the user draw on a picture, with the tools and colours of the original IP Messenger.</summary>
public partial class MarkWindow : Window
{
    static int tool = (int)MarkTool.Box, color; // as last time
    readonly BitmapSource picture;

    /// <param name="captured">It was taken just now, so it can be taken again.</param>
    public MarkWindow(BitmapSource picture, bool captured)
    {
        InitializeComponent();
        this.picture = picture;
        Shown.Source = Marks.Picture = picture;
        (Paper.Width, Paper.Height) = (picture.PixelWidth, picture.PixelHeight);
        Width = Math.Clamp(picture.PixelWidth + 60, 620, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Clamp(picture.PixelHeight + 130, 300, SystemParameters.WorkArea.Height * 0.9);
        AgainButton.Visibility = captured ? Visibility.Visible : Visibility.Collapsed;
        ((ToggleButton)Tools.Children[tool]).IsChecked = true;
        ((ToggleButton)Colors.Children[color]).IsChecked = true;
    }

    /// <summary>The picture with the marks. Null if there are none.</summary>
    public BitmapSource? Marked { get; private set; }
    /// <summary>The user wants to capture something else.</summary>
    public bool Again { get; private set; }

    static int Chosen(Panel from) => from.Children.Cast<ToggleButton>().ToList().FindIndex(b => b.IsChecked == true);

    void Paper_MouseDown(object sender, MouseButtonEventArgs e)
    {
        EndNote(keep: true);
        (tool, color) = (Chosen(Tools), Chosen(Colors));
        var at = e.GetPosition(Paper);
        CopyButton.Content = "Copy"; // the copy does not have this mark
        Marks.All.Add(new((MarkTool)tool, ((SolidColorBrush)((Control)Colors.Children[color]).Foreground).Color, [at, at]));
        Paper.CaptureMouse();
    }

    void Paper_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Paper.IsMouseCaptured) return;
        var to = e.GetPosition(Paper);
        to = new(Math.Clamp(to.X, 0, Paper.Width), Math.Clamp(to.Y, 0, Paper.Height));
        var m = Marks.All[^1];
        if (m.Tool == MarkTool.Pen) m.Points.Add(to); else m.Points[^1] = to;
        Marks.InvalidateVisual();
    }

    void Paper_MouseUp(object sender, MouseButtonEventArgs e) => Paper.ReleaseMouseCapture();

    void Paper_Drawn(object sender, MouseEventArgs e)
    {
        var m = Marks.All[^1];
        if (m.Points.All(p => (p - m.Points[0]).Length < 5)) Marks.All.RemoveAt(Marks.All.Count - 1); // only a click
        else if (m.Tool == MarkTool.Arrow) AskNote(m);
        Marks.InvalidateVisual();
        CommandManager.InvalidateRequerySuggested();
    }

    void AskNote(Mark arrow)
    {
        NoteBox.Clear();
        NoteBox.Visibility = Visibility.Visible;
        var at = Paper.TranslatePoint(arrow.Points[^1], Over);
        Canvas.SetLeft(NoteBox, Math.Clamp(at.X - 90, 0, Math.Max(0, Over.ActualWidth - 180)));
        Canvas.SetTop(NoteBox, Math.Clamp(arrow.Points[0].Y > arrow.Points[^1].Y ? at.Y - 36 : at.Y, 0, Math.Max(0, Over.ActualHeight - 36)));
        Dispatcher.BeginInvoke(() => NoteBox.Focus());
    }

    void EndNote(bool keep)
    {
        if (NoteBox.Visibility != Visibility.Visible) return;
        NoteBox.Visibility = Visibility.Collapsed;
        if (keep) Marks.All[^1] = Marks.All[^1] with { Note = NoteBox.Text.Trim() };
        Marks.InvalidateVisual();
        CommandManager.InvalidateRequerySuggested();
    }

    void Note_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true; // not OK or Cancel for the whole picture
        EndNote(keep: e.Key == Key.Enter);
    }

    void Note_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndNote(keep: true);

    // Asked before Marks is there, too.
    void Undo_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = Marks?.All.Count > 0 && !Paper.IsMouseCaptured;

    void Undo_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        EndNote(keep: false);
        CopyButton.Content = "Copy";
        Marks.All.RemoveAt(Marks.All.Count - 1);
        Marks.InvalidateVisual();
    }

    void Copy_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        EndNote(keep: true);
        if (Pictures.Copy(Marks.All.Count > 0 ? Marks.On(picture, Marks.All) : picture)) CopyButton.Content = "Copied";
    }

    void Again_Click(object sender, RoutedEventArgs e)
    {
        Again = true;
        DialogResult = false;
    }

    void Done_Click(object sender, RoutedEventArgs e)
    {
        EndNote(keep: true);
        if (Marks.All.Count > 0) Marked = Marks.On(picture, Marks.All);
        DialogResult = true;
    }
}
