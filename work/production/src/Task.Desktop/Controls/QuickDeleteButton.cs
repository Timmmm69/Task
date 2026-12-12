using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AsyncTask = System.Threading.Tasks.Task;

namespace Task.Desktop.Controls;

/// <summary>One row action shared by the button, context menu and Delete accelerator.</summary>
public sealed class QuickDeleteButton : Button
{
    private sealed record Invocation(FrameworkElement? Row, object? Item, string? Subject);
    private static readonly AsyncLocal<Invocation?> CurrentAction = new();
    internal static string? CurrentSubject => CurrentAction.Value?.Subject;
    public static readonly DependencyProperty SubjectProperty = DependencyProperty.Register(
        nameof(Subject), typeof(string), typeof(QuickDeleteButton));
    public string? Subject { get => (string?)GetValue(SubjectProperty); set => SetValue(SubjectProperty, value); }
    public static readonly DependencyProperty ConfirmationProperty = DependencyProperty.Register(
        nameof(Confirmation), typeof(string), typeof(QuickDeleteButton));
    public string? Confirmation { get => (string?)GetValue(ConfirmationProperty); set => SetValue(ConfirmationProperty, value); }

    internal void InvokeAction() { if (IsVisible && IsEnabled) OnClick(); }

    protected override void OnClick()
    {
        if (!string.IsNullOrWhiteSpace(Confirmation) && (Window.GetWindow(this) is not { } owner ||
            !Personal.PersonalConfirmationDialog.Confirm(owner, ToolTip?.ToString() ?? "Удаление", Confirmation, "Удалить"))) return;
        var previous = CurrentAction.Value;
        CurrentAction.Value = new(row, row?.DataContext, Subject);
        try { base.OnClick(); }
        finally { CurrentAction.Value = previous; }
    }
    public static readonly DependencyProperty IsRowProperty = DependencyProperty.RegisterAttached(
        "IsRow", typeof(bool), typeof(QuickDeleteButton), new PropertyMetadata(false));
    public static bool GetIsRow(DependencyObject element) => (bool)element.GetValue(IsRowProperty);
    public static void SetIsRow(DependencyObject element, bool value) => element.SetValue(IsRowProperty, value);

    private FrameworkElement? row;
    private ContextMenu? ownedMenu;
    private MenuItem? menuItem;
    private ContextMenu? activeMenu;
    private bool revealed = true;
    private static FrameworkElement? NearestRow(DependencyObject? node)
    {
        for (; node != null; node = ParentOf(node))
            if (node is FrameworkElement element && (GetIsRow(element) || element is ListBoxItem or TreeViewItem or DataGridRow))
                return element;
        return null;
    }

    public QuickDeleteButton()
    {
        Loaded += Attach;
        Unloaded += Detach;
        IsEnabledChanged += (_, _) => UpdateReveal();
        IsVisibleChanged += (_, _) => UpdateReveal();
    }

    private void Attach(object sender, RoutedEventArgs args)
    {
        row = NearestRow(ParentOf(this));
        if (row != null)
        {
            row.MouseEnter += RowMouseChanged;
            row.MouseLeave += RowMouseChanged;
            if (row is TreeViewItem) row.MouseMove += RowMouseChanged;
            row.IsKeyboardFocusWithinChanged += RowFocusChanged;
            row.AddHandler(Selector.SelectedEvent, new RoutedEventHandler(RowSelected));
            row.AddHandler(Selector.UnselectedEvent, new RoutedEventHandler(RowSelected));
            row.AddHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler(RowSelected));
            row.AddHandler(TreeViewItem.UnselectedEvent, new RoutedEventHandler(RowSelected));
            row.KeyDown += RowKey;
            if (row.ContextMenu is null)
                row.SetCurrentValue(ContextMenuProperty, ownedMenu = new ContextMenu());
            row.ContextMenuOpening += OpeningMenu;
        }
        UpdateReveal(false);
    }

    private void Detach(object sender, RoutedEventArgs args)
    {
        if (row is null) return;
        row.MouseEnter -= RowMouseChanged;
        row.MouseLeave -= RowMouseChanged;
        if (row is TreeViewItem) row.MouseMove -= RowMouseChanged;
        row.IsKeyboardFocusWithinChanged -= RowFocusChanged;
        row.RemoveHandler(Selector.SelectedEvent, new RoutedEventHandler(RowSelected));
        row.RemoveHandler(Selector.UnselectedEvent, new RoutedEventHandler(RowSelected));
        row.RemoveHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler(RowSelected));
        row.RemoveHandler(TreeViewItem.UnselectedEvent, new RoutedEventHandler(RowSelected));
        row.KeyDown -= RowKey;
        row.ContextMenuOpening -= OpeningMenu;
        CloseMenu();
        if (ownedMenu != null && row.ContextMenu == ownedMenu) row.ClearValue(ContextMenuProperty);
        row = null;
        ownedMenu = null;
    }

    internal static DependencyObject? ParentOf(DependencyObject node) => node is Visual
        ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    private void RowSelected(object sender, RoutedEventArgs e) => UpdateReveal();
    private void RowMouseChanged(object sender, MouseEventArgs e) => UpdateReveal();
    private void RowFocusChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateReveal();

    private void UpdateReveal(bool animate = true)
    {
        bool pointer = row?.IsMouseOver == true && (row is not TreeViewItem || NearestRow(Mouse.DirectlyOver as DependencyObject) == row);
        bool show = row is null || IsEnabled && (pointer || row.IsKeyboardFocusWithin && NearestRow(Keyboard.FocusedElement as DependencyObject) == row || row switch
        {
            ListBoxItem item => item.IsSelected,
            TreeViewItem item => item.IsSelected,
            DataGridRow item => item.IsSelected,
            _ => false
        });
        if (!animate || show != revealed)
        {
            revealed = show;
            SetCurrentValue(IsHitTestVisibleProperty, show);
            Move(this, OpacityProperty, show ? 1 : 0, animate ? 120 : 0);
        }
    }

    internal static bool IsTextInput(DependencyObject? node)
    {
        for (; node != null; node = ParentOf(node))
            if (node is TextBoxBase or PasswordBox or ComboBox { IsEditable: true }) return true;
        return false;
    }

    private void RowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None ||
            !IsEnabled || !IsVisible || IsTextInput(e.OriginalSource as DependencyObject) ||
            NearestRow(e.OriginalSource as DependencyObject) != row) return;
        e.Handled = true;
        if (!e.IsRepeat) OnClick();
    }

    private void OpeningMenu(object sender, ContextMenuEventArgs e)
    {
        if (row?.ContextMenu is not { } menu || IsTextInput(e.OriginalSource as DependencyObject) || !IsVisible) return;
        // A nested row/editor owns its own context menu.
        for (var node = e.OriginalSource as DependencyObject; node != null && node != row; node = ParentOf(node))
            if (node is FrameworkElement { ContextMenu: not null }) return;
        CloseMenu();
        menuItem = new MenuItem { Header = ToolTip, InputGestureText = "Delete", IsEnabled = IsEnabled };
        menuItem.Click += MenuClick;
        activeMenu = menu;
        menu.Items.Add(menuItem);
        menu.Closed += MenuClosed;
    }

    private void MenuClick(object sender, RoutedEventArgs e)
    {
        if (IsEnabled && IsVisible) OnClick();
    }
    private void MenuClosed(object? sender, RoutedEventArgs e) => CloseMenu();
    private void CloseMenu()
    {
        if (activeMenu is null || menuItem is null) return;
        activeMenu.Closed -= MenuClosed;
        menuItem.Click -= MenuClick;
        activeMenu.Items.Remove(menuItem);
        activeMenu = null;
        menuItem = null;
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); MoveLid(-1.5); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); MoveLid(0); }
    private void MoveLid(double y)
    {
        if (GetTemplateChild("Lid") is TranslateTransform lid)
            Move(lid, TranslateTransform.YProperty, y, 140);
    }
    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        if (GetTemplateChild("Press") is not ScaleTransform press) return;
        double scale = IsPressed ? 0.94 : 1;
        Move(press, ScaleTransform.ScaleXProperty, scale, 100);
        Move(press, ScaleTransform.ScaleYProperty, scale, 100);
    }

    private static void Move(DependencyObject target, DependencyProperty property, double value, int milliseconds)
    {
        var animation = (IAnimatable)target;
        double start = (double)target.GetValue(property);
        animation.BeginAnimation(property, null);
        target.SetCurrentValue(property, value);
        if (milliseconds == 0 || !UiMotion.Enabled || start == value) return;
        animation.BeginAnimation(property, new DoubleAnimation(start, value, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    internal static AsyncTask AnimateConfirmedRemovalAsync()
    {
        var invocation = CurrentAction.Value;
        return invocation?.Row is { IsLoaded: true } container && ReferenceEquals(container.DataContext, invocation.Item)
            ? AnimateRemovalAsync(container) : AsyncTask.CompletedTask;
    }

    private static async AsyncTask AnimateRemovalAsync(FrameworkElement row)
    {
        if (!row.IsLoaded || !row.IsVisible || !UiMotion.Enabled) return;
        var duration = TimeSpan.FromMilliseconds(160);
        var fade = new DoubleAnimation(row.Opacity, 0, TimeSpan.FromMilliseconds(100));
        var close = new DoubleAnimation(row.ActualHeight, 0, TimeSpan.FromMilliseconds(110))
        {
            BeginTime = TimeSpan.FromMilliseconds(50),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        var recycled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRecycled(object sender, DependencyPropertyChangedEventArgs args) => recycled.TrySetResult();
        row.DataContextChanged += OnRecycled;
        row.BeginAnimation(OpacityProperty, fade);
        row.BeginAnimation(MinHeightProperty, new DoubleAnimation(0, 0, duration));
        row.BeginAnimation(MaxHeightProperty, close);
        try { await AsyncTask.WhenAny(AsyncTask.Delay(duration), recycled.Task); }
        finally
        {
            row.DataContextChanged -= OnRecycled;
            row.BeginAnimation(OpacityProperty, null);
            row.BeginAnimation(MinHeightProperty, null);
            row.BeginAnimation(MaxHeightProperty, null);
        }
    }
}
