using System.Windows;
using System.Windows.Controls;
using Task.Domain.Recurrence;

namespace Task.Desktop.Views;

internal static class SeriesScope
{
    public static RecurrenceChangeScope? Ask(string action)
    {
        var content = new StackPanel { Margin = new Thickness(22) };
        var dialog = new Window
        {
            Title = action,
            Owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content,
            Width = 390,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        content.Children.Add(new TextBlock { Text = action, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        RecurrenceChangeScope? result = null;
        foreach (var (scope, label) in new[]
        {
            (RecurrenceChangeScope.ThisOccurrence, "Только этот экземпляр"),
            (RecurrenceChangeScope.ThisAndFuture, "Этот и следующие"),
            (RecurrenceChangeScope.EntireSeries, "Всю серию")
        })
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 10, 0, 0), MinHeight = 40 };
            button.SetResourceReference(FrameworkElement.StyleProperty, "Task.Button.Secondary");
            button.Click += (_, _) => { result = scope; dialog.DialogResult = true; };
            content.Children.Add(button);
        }
        content.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 14, 0, 0), MinHeight = 34 });
        dialog.ShowDialog();
        return result;
    }
}
