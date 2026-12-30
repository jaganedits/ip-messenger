using System.Windows;
using System.Windows.Controls;

namespace IPMessenger;

public partial class PickPeopleWindow : Window
{
    public PickPeopleWindow(IEnumerable<Conversation> people, List<Conversation> ticked, bool files)
    {
        InitializeComponent();
        Hint.Text = "Everyone you tick gets the message in their own chat. People who are offline get it when they are back."
            + (files ? " People whose app cannot receive files are not listed." : "");
        List.ItemsSource = people.OrderBy(c => !c.Online).ThenBy(c => c.Peer.Group == "").ThenBy(c => c.Peer.Group).ThenBy(c => c.Name).ToList();
        foreach (var c in ticked.Where(List.Items.Contains)) List.SelectedItems.Add(c);
    }

    public List<Conversation> Chosen => [.. List.SelectedItems.Cast<Conversation>()];

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SendButton.IsEnabled = List.SelectedItems.Count > 0;
        SendButton.Content = List.SelectedItems.Count > 0 ? $"Send to {List.SelectedItems.Count}" : "Send";
    }

    void All_Click(object sender, RoutedEventArgs e) 
    {
        foreach (Conversation c in List.Items)
            if (c.Online && !List.SelectedItems.Contains(c)) List.SelectedItems.Add(c);
    }

    void Send_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
