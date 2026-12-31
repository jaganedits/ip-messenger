using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace IPMessenger;

/// <summary>New messages from one person, on top of other windows but without taking the keyboard.</summary>
public partial class PopUpWindow : Window
{
    readonly ObservableCollection<ChatLine> lines = [];
    readonly Func<string, Task<string?>> reply;
    readonly Action open;
    readonly Action<ChatLine> unseal;

    /// <param name="reply">Sends the text. Returns what went wrong, or null.</param>
    /// <param name="place">Counts the pop-ups already open, so they don't cover each other.</param>
    public PopUpWindow(Conversation from, Func<string, Task<string?>> reply, Action open, Action<ChatLine> unseal, int place)
    {
        InitializeComponent();
        (this.reply, this.open, this.unseal) = (reply, open, unseal);
        SourceInitialized += (_, _) => Look.Round(this);
        DataContext = from;
        Title = $"New message from {from.Name}";
        Messages.ItemsSource = lines;
        SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 12 - place % 8 * 32;
            Top = Math.Max(area.Top, area.Bottom - ActualHeight - 12 - place % 8 * 40);
        };
    }

    public void Add(ChatLine line)
    {
        lines.Add(line);
        Scroller.ScrollToEnd();
    }

    async void Reply_Click(object sender, RoutedEventArgs e)
    {
        var text = ReplyBox.Text.Trim();
        if (text == "" || !ReplyButton.IsEnabled) return;
        ReplyButton.IsEnabled = false;
        var problem = await reply(text);
        ReplyButton.IsEnabled = true;
        if (problem is null) { Close(); return; }
        Problem.Text = problem;
        Problem.Visibility = Visibility.Visible;
    }

    void Reply_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        Reply_Click(sender, e);
    }

    void Unseal_Click(object sender, RoutedEventArgs e) => unseal((ChatLine)((FrameworkElement)sender).DataContext);

    void Open_Click(object sender, RoutedEventArgs e) { Close(); open(); }

    void Drag(object sender, MouseButtonEventArgs e) => DragMove();

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
