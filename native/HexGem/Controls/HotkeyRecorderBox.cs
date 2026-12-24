using System.Text;
using System.Windows;
using System.Windows.Input;

namespace HexGem.Controls;

/// <summary>
/// Interactive hotkey recorder input box supporting single keys and modifier combinations.
/// </summary>
public sealed class HotkeyRecorderBox : System.Windows.Controls.TextBox
{
    public static readonly DependencyProperty HotkeyTextProperty =
        DependencyProperty.Register(
            nameof(HotkeyText),
            typeof(string),
            typeof(HotkeyRecorderBox),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnHotkeyTextChanged));

    public string HotkeyText
    {
        get => (string)GetValue(HotkeyTextProperty);
        set => SetValue(HotkeyTextProperty, value);
    }

    private bool _updatingFromInput;
    private string _previousValue = string.Empty;

    public HotkeyRecorderBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = System.Windows.Input.Cursors.Hand;
        Focusable = true;
        TextAlignment = TextAlignment.Center;
        VerticalContentAlignment = System.Windows.VerticalAlignment.Center;
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center;
        ToolTip = "点击此处后直接按下新的快捷键（Esc 取消，Backspace 清空）";

        PreviewKeyDown += OnPreviewKeyDown;
        GotKeyboardFocus += (_, _) =>
        {
            _previousValue = HotkeyText ?? string.Empty;
            Text = "请按下新快捷键...";
        };
        LostKeyboardFocus += (_, _) =>
        {
            if (!_updatingFromInput)
                Text = HotkeyText ?? string.Empty;
        };
    }

    private static void OnHotkeyTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyRecorderBox box && !box._updatingFromInput)
        {
            box.Text = (e.NewValue as string) ?? string.Empty;
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Commit(_previousValue);
            Keyboard.ClearFocus();
            return;
        }

        if (key == Key.Back &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) == 0)
        {
            Commit(string.Empty);
            Keyboard.ClearFocus();
            return;
        }

        if (IsModifierKey(key) || key == Key.None || key == Key.DeadCharProcessed || key == Key.ImeProcessed)
            return;

        var sb = new StringBuilder();
        ModifierKeys mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
        if ((mods & ModifierKeys.Alt) != 0) sb.Append("Alt+");
        if ((mods & ModifierKeys.Shift) != 0) sb.Append("Shift+");

        string keyName = FormatKey(key);
        if (string.IsNullOrEmpty(keyName)) return;

        sb.Append(keyName);
        Commit(sb.ToString());
        Keyboard.ClearFocus();
    }

    private void Commit(string value)
    {
        _updatingFromInput = true;
        try
        {
            HotkeyText = value;
            Text = value;
        }
        finally
        {
            _updatingFromInput = false;
        }
    }

    private static bool IsModifierKey(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System => true,
        _ => false
    };

    private static string FormatKey(Key key) => key switch
    {
        >= Key.F1 and <= Key.F24 => key.ToString(),
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (key - Key.NumPad0),
        Key.Tab => "Tab",
        Key.Space => "Space",
        Key.Enter => "Enter",
        Key.Oem3 => "Oem3",
        Key.OemMinus => "OemMinus",
        Key.OemPlus => "OemPlus",
        Key.OemOpenBrackets => "OemOpenBrackets",
        Key.OemCloseBrackets => "OemCloseBrackets",
        Key.OemPipe => "OemPipe",
        Key.OemSemicolon => "OemSemicolon",
        Key.OemQuotes => "OemQuotes",
        Key.OemComma => "OemComma",
        Key.OemPeriod => "OemPeriod",
        Key.OemQuestion => "OemQuestion",
        Key.Insert => "Insert",
        Key.Delete => "Delete",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        Key.Back => "Back",
        _ => string.Empty
    };
}
