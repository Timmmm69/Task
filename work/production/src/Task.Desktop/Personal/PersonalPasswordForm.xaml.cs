using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Task.Desktop.Personal;

internal enum PasswordAction { Unlock, Create, Change, Disable }

public partial class PersonalPasswordForm : UserControl
{
    private readonly PersonalPassword _password;
    private readonly PasswordAction _action;
    internal event Action? Completed;

    internal PersonalPasswordForm(PersonalPassword password, PasswordAction action)
    {
        InitializeComponent();
        _password = password;
        _action = action;
        Heading.Text = action switch
        {
            PasswordAction.Create => "Установить пароль",
            PasswordAction.Change => "Изменить пароль",
            PasswordAction.Disable => "Отключить пароль?",
            _ => "Личное пространство"
        };
        Hint.Text = action switch
        {
            PasswordAction.Unlock => "Введите пароль или PIN-код для входа.",
            PasswordAction.Disable => "Личное пространство будет открываться без пароля.",
            _ => "Введите 4 цифры или пароль от 8 символов. Восстановить пароль в приложении нельзя."
        };
        Submit.Content = action switch
        {
            PasswordAction.Unlock => "Войти",
            PasswordAction.Disable => "Отключить",
            _ => "Сохранить"
        };
        Existing.Visibility = action == PasswordAction.Create ? Visibility.Collapsed : Visibility.Visible;
        Replacement.Visibility = action is PasswordAction.Create or PasswordAction.Change ? Visibility.Visible : Visibility.Collapsed;
        CurrentLabel.Content = action == PasswordAction.Unlock ? "Пароль" : "Текущий пароль";
        Cancel.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => (action == PasswordAction.Create ? NewPassword : Current).Focus();
    }

    internal Window InWindow(Window? owner = null)
    {
        var window = new Window
        {
            Title = Heading.Text,
            Owner = owner,
            Style = (Style)FindResource("Task.Window.Style"),
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Content = new ScrollViewer
            {
                Content = this,
                MaxHeight = SystemParameters.WorkArea.Height - 64,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };
        Cancel.Visibility = Visibility.Visible;
        Cancel.Content = "Отмена";
        if (owner != null)
        {
            Cancel.IsCancel = true;
            Completed += () => window.DialogResult = true;
        }
        return window;
    }

    private void OnSubmit(object sender, RoutedEventArgs e)
    {
        string? message;
        try
        {
            message = _action switch
            {
                PasswordAction.Unlock => _password.Verify(Current.Password),
                PasswordAction.Disable => _password.Change(Current.Password, null, null),
                _ => _password.Change(_action == PasswordAction.Create ? null : Current.Password, NewPassword.Password, Repeat.Password)
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            message = "Не удалось проверить или сохранить пароль. Проверьте доступ к папке личных данных.";
        }
        Current.Clear();
        if (message != null)
        {
            Error.Text = message;
            (_action == PasswordAction.Create ? NewPassword : Current).Focus();
            return;
        }
        NewPassword.Clear();
        Repeat.Clear();
        Completed?.Invoke();
    }
}
