using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IPMessenger;

/// <summary>A part of a message that most messages do not have. It is only made once it is needed, which keeps chats fast.</summary>
public class OnDemand : ContentControl
{
    public static readonly DependencyProperty WhenProperty = DependencyProperty.Register(nameof(When), typeof(bool), typeof(OnDemand), new(false, (o, e) => ((OnDemand)o).Show((bool)e.NewValue)));
    public bool When { get => (bool)GetValue(WhenProperty); set => SetValue(WhenProperty, value); }

    public static readonly DependencyProperty PartProperty = DependencyProperty.Register(nameof(Part), typeof(DataTemplate), typeof(OnDemand), new(null, (o, _) => ((OnDemand)o).Show(((OnDemand)o).When)));
    public DataTemplate? Part { get => (DataTemplate?)GetValue(PartProperty); set => SetValue(PartProperty, value); }
    /// <summary>Takes up its place even while it is not there.</summary>
    // Part may have been set before this, and has hidden it then.
    public bool KeepsPlace { get; set { field = value; if (value) Visibility = Visibility.Visible; } }

    static OnDemand()
    {
        FocusableProperty.OverrideMetadata(typeof(OnDemand), new FrameworkPropertyMetadata(false));
        VisibilityProperty.OverrideMetadata(typeof(OnDemand), new FrameworkPropertyMetadata(Visibility.Collapsed));
    }

    void Show(bool now)
    {
        if (!KeepsPlace) Visibility = now ? Visibility.Visible : Visibility.Collapsed;
        // Without its template, a part would be shown as plain text.
        ContentTemplate = now ? Part : null;
        if (now && Part is not null) SetBinding(ContentProperty, new Binding());
        else ClearValue(ContentProperty);
    }
}
