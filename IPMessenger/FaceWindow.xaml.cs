using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPMessenger;

/// <summary>Lets the user choose which part of a picture is their profile picture. It starts with all of it.</summary>
public partial class FaceWindow : Window
{
    public byte[]? Face { get; private set; }

    public FaceWindow(BitmapSource picture)
    {
        InitializeComponent();
        Stage.Picture = picture;
        Zoom.Maximum = Pictures.Closest(picture);
        Stage.MouseWheel += (_, e) => Zoom.Value += Math.Sign(e.Delta) * 0.15;
        SourceInitialized += (_, _) => Look.PaintTitle(this);
    }

    void Zoom_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Stage.Show(e.NewValue, Stage.Middle);

    void Use_Click(object sender, RoutedEventArgs e)
    {
        Face = Pictures.MakeFace(Stage.Picture!, Stage.Zoom, Stage.Middle);
        DialogResult = true;
    }
}

/// <summary>The picture as it will be, with a circle around what others see.</summary>
public class FaceStage : FrameworkElement
{
    static readonly Brush Outside = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0));
    static readonly Pen Ring = new(Brushes.White, 2);
    Point? from;

    public BitmapSource? Picture { get; set; }
    public double Zoom { get; private set; } = 1;
    /// <summary>How far the picture is moved, in widths of the circle.</summary>
    public Vector Middle { get; private set; }

    static FaceStage() { Outside.Freeze(); Ring.Freeze(); }
    public FaceStage() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    public void Show(double zoom, Vector middle)
    {
        (Zoom, Middle) = (zoom, Picture is null ? default : Pictures.Within(Picture, zoom, middle));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext to)
    {
        if (Picture is null) return;
        var all = new Rect(RenderSize);
        to.PushClip(new RectangleGeometry(all, 11, 11));
        Pictures.DrawFace(to, Picture, all.Width, Zoom, Middle);
        var circle = new EllipseGeometry(new Rect(1, 1, all.Width - 2, all.Height - 2));
        to.DrawGeometry(Outside, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), circle));
        to.DrawGeometry(null, Ring, circle);
        to.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); from = e.GetPosition(this); CaptureMouse(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => from = null;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (from is not { } start) return;
        var now = e.GetPosition(this);
        from = now;
        Show(Zoom, Middle + (now - start) / ActualWidth);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        Vector? step = e.Key switch { Key.Left => new(-0.02, 0), Key.Right => new(0.02, 0), Key.Up => new(0, -0.02), Key.Down => new(0, 0.02), _ => null };
        if (step is not { } move) return;
        e.Handled = true;
        Show(Zoom, Middle + move);
    }
}
