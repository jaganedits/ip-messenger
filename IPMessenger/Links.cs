using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace IPMessenger;

/// <summary>Shows web addresses in a message as links, and emoji in colour. Use l:Links.Text in place of Text.</summary>
public static partial class Links
{
    [GeneratedRegex("""(?:https?://|\bwww\.)[^\s<>"'`]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    public static bool In(string text) => Split(text).Any(p => p.Link is not null);

    /// <summary>The text in pieces. Only web addresses become links, so a message can never start a program.</summary>
    public static IEnumerable<(string Text, Uri? Link)> Split(string text)
    {
        var done = 0;
        foreach (Match m in Address().Matches(text))
        {
            // The end of a sentence is not part of the address, and neither is a bracket that was opened before it.
            var found = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '*');
            while (found.EndsWith(')') && found.Count(c => c == ')') > found.Count(c => c == '(') || found.EndsWith(']') || found.EndsWith('}'))
                found = found[..^1].TrimEnd('.', ',', ';', ':', '!', '?', '*');
            if (!Uri.TryCreate(found.Contains("://") ? found : "http://" + found, UriKind.Absolute, out var link)
                || link.Scheme is not ("http" or "https") || link.Host == "") continue;
            if (m.Index > done) yield return (text[done..m.Index], null);
            yield return (found, link);
            done = m.Index + found.Length;
        }
        if (done < text.Length) yield return (text[done..], null);
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Links), new(null, Changed));
    public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string value) => o.SetValue(TextProperty, value);

    /// <summary>What is around the text has a menu for it.</summary>
    public static readonly DependencyProperty HasMenuProperty = DependencyProperty.RegisterAttached("HasMenu", typeof(bool), typeof(Links), new(false, (o, _) => o.ClearValue(FrameworkElement.ContextMenuProperty)));
    public static bool GetHasMenu(DependencyObject o) => (bool)o.GetValue(HasMenuProperty);
    public static void SetHasMenu(DependencyObject o, bool value) => o.SetValue(HasMenuProperty, value);

    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not TextBlock block) return;
        var text = e.NewValue as string ?? "";
        block.Inlines.Clear();
        block.Inlines.AddRange(Show(text));
        System.Windows.Automation.AutomationProperties.SetName(block, text);
        if (GetHasMenu(block)) return;
        block.ContextMenu = In(text) || Emoji.In(text) ? Copy("Copy message", text) : null; // such text cannot be selected
    }

    static ContextMenu Copy(string label, string text)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { } };
        return new() { Items = { item } };
    }

    static IEnumerable<Inline> Show(string text)
    {
        foreach (var (part, link) in Split(text))
        {
            if (link is not null)
            {
                var shown = new Hyperlink(new Run(part)) { NavigateUri = link, ToolTip = link.AbsoluteUri, ContextMenu = Copy("Copy link", link.OriginalString) };
                shown.SetResourceReference(TextElement.ForegroundProperty, "Link");
                shown.RequestNavigate += (_, e) => { e.Handled = true; Open(link); };
                yield return shown;
                continue;
            }
            var lines = part.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) yield return new LineBreak();
                foreach (var piece in Emoji.Show(lines[i])) yield return piece;
            }
        }
    }

    public static void Open(Uri link)
    {
        try { Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception ex) { MessageWindow.Show(null, $"The link could not be opened.\n\n{ex.Message}"); }
    }
}
