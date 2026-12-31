using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPMessenger;

/// <summary>Pictures shown inside messages. They are kept as PNG files next to the message history.</summary>
public static class Pictures
{
    public static string FolderFor(int port) => Path.Combine(Path.GetDirectoryName(History.PathFor(port))!,
        port == LanClient.DefaultPort ? "Pictures" : $"Pictures-{port}");

    public static string NewName() => $"{DateTime.Now:yyyy-MM-dd HH.mm.ss}.png";

    public static string Save(string folder, BitmapSource picture)
    {
        Directory.CreateDirectory(folder);
        var path = FileWire.Reserve(folder, NewName(), folder: false);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var file = File.Create(path);
        png.Save(file);
        return path;
    }

    /// <summary>A copy small enough for the chat, or null if it is not a sane PNG. The file may come from anyone.</summary>
    public static BitmapSource? Load(string path, int longest = 800)
    {
        try
        {
            using var file = File.OpenRead(path);
            // Reads the size only. A tiny file can claim to be a gigantic picture.
            var frame = new PngBitmapDecoder(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            var (w, h) = (frame.PixelWidth, frame.PixelHeight);
            if ((long)w * h > 100_000_000) return null;
            file.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            if (w >= h) image.DecodePixelWidth = Math.Min(w, longest);
            else image.DecodePixelHeight = Math.Min(h, longest);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; } // damaged pictures fail in many different ways
    }

    /// <summary>Any picture file, upright, and no larger than a profile picture needs.</summary>
    /// <exception cref="IOException">It is not a usable picture.</exception>
    public static BitmapSource Open(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            // Phones store photos lying on their side, with a note how to turn them.
            object? turned = null;
            try { turned = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation"); }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException) { }
            var change = new TransformGroup { Children = { new RotateTransform(turned switch { (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0 }) } };
            var smaller = Math.Min(1, 1200.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
            // One side of a very long picture may not become nothing.
            change.Children.Insert(0, new ScaleTransform(Math.Max(smaller, 1.0 / frame.PixelWidth), Math.Max(smaller, 1.0 / frame.PixelHeight)));
            var picture = new CachedBitmap(new TransformedBitmap(frame, change), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is not (IOException or OutOfMemoryException)) { throw new IOException("This file is not a picture that can be used.", ex); }
    }

    /// <summary>The size at which all of the picture, with its corners, is in a circle that is 1 wide.</summary>
    static double Whole(BitmapSource p) => 1 / Math.Sqrt((double)p.PixelWidth * p.PixelWidth + (double)p.PixelHeight * p.PixelHeight);

    /// <summary>The largest zoom: three times as close as when the picture fills the circle.</summary>
    public static double Closest(BitmapSource p) => 3 / (Math.Min(p.PixelWidth, p.PixelHeight) * Whole(p));

    /// <summary>Keeps the picture in the circle, or the circle in the picture.</summary>
    public static Vector Within(BitmapSource p, double zoom, Vector middle)
    {
        double Keep(double at, int pixels) { var most = Math.Abs(pixels * Whole(p) * zoom - 1) / 2; return Math.Clamp(at, -most, most); }
        return new(Keep(middle.X, p.PixelWidth), Keep(middle.Y, p.PixelHeight));
    }

    /// <param name="zoom">1 = the whole picture is in the circle.</param>
    /// <param name="middle">How far it is moved, in widths of the circle.</param>
    public static void DrawFace(DrawingContext to, BitmapSource p, double side, double zoom, Vector middle)
    {
        var all = new Rect(0, 0, side, side);
        to.DrawRectangle(Brushes.White, null, all); // JPEG has no transparency
        // Around it, the picture's own colours: only a few points of it, made large.
        var few = new TransformedBitmap(p, new ScaleTransform(6.0 / p.PixelWidth, 6.0 / p.PixelHeight));
        to.DrawImage(few, all);
        var scale = Whole(p) * zoom * side;
        var size = new Size(p.PixelWidth * scale, p.PixelHeight * scale);
        to.DrawImage(p, new(new Point((side - size.Width) / 2 + middle.X * side, (side - size.Height) / 2 + middle.Y * side), size));
    }

    /// <summary>Makes a small square profile picture.</summary>
    public static byte[] MakeFace(BitmapSource picture, double zoom = 1, Vector middle = default)
    {
        const int side = 128;
        var drawing = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
        using (var d = drawing.RenderOpen()) DrawFace(d, picture, side, zoom, middle);
        var small = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
        small.Render(drawing);
        for (var quality = 90; ; quality -= 20)
        {
            using var result = new MemoryStream();
            new JpegBitmapEncoder { QualityLevel = quality, Frames = { BitmapFrame.Create(small) } }.Save(result);
            if (result.Length <= LanClient.MaxPictureBytes || quality <= 10) return result.ToArray();
        }
    }

    /// <summary>A received profile picture, or null if it is not a small JPEG.</summary>
    public static ImageSource? Face(byte[]? data)
    {
        if (data is null) return null;
        try
        {
            var frame = new JpegBitmapDecoder(new MemoryStream(data), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > 512 || frame.PixelHeight > 512) return null;
            var face = new JpegBitmapDecoder(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            face.Freeze();
            return face;
        }
        catch (Exception) { return null; } // damaged pictures fail in many different ways
    }

    /// <summary>For pasting in other apps. False, after a message, if it did not work.</summary>
    public static bool Copy(BitmapSource? picture)
    {
        try
        {
            if (picture is null) throw new IOException("The file is missing or damaged.");
            Clipboard.SetImage(picture);
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.ExternalException)
        {
            MessageWindow.Show(null, $"The picture could not be copied.\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>The picture in copied data, or null.</summary>
    public static BitmapSource? From(IDataObject data)
    {
        if (data.GetData("PNG") is Stream png)
        {
            try { return new PngBitmapDecoder(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0]; }
            catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException) { }
        }
        // Copied bitmaps often have a meaningless transparency channel that would make them invisible.
        return data.GetData(DataFormats.Bitmap, autoConvert: true) is BitmapSource b ? new FormatConvertedBitmap(b, PixelFormats.Bgr24, null, 0) : null;
    }
}
