using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Elynt.App.Theme;

namespace Elynt.App;

/// <summary>
/// The app's own dialog, in place of Windows' message boxes: a question whose title asks it and whose buttons say
/// what they do, drawn in the app's look. The safe choice is the default button and has the keyboard focus; Escape or
/// closing the dialog answers it too. Shown modally over its owner, centred on it, with no taskbar entry of its own.
/// </summary>
public partial class ConfirmDialog : Window
{
    private readonly Confirmation _confirmation;

    /// <param name="owner">The window it is shown over, or null when there is none yet (it is then centred on the screen).</param>
    public ConfirmDialog(Window? owner, Question question)
        : this(owner, question.Title, question.Message, new Confirmation(question))
    {
    }

    private ConfirmDialog(Window? owner, string title, string message, Confirmation confirmation)
    {
        _confirmation = confirmation;
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        // A question the title says all of has no message to show.
        MessageArea.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // A long message scrolls rather than pushing the buttons off the screen.
        MaxHeight = SystemParameters.WorkArea.Height * 0.8;
        // Windows 11's rounded corners, which a window without Windows' own frame doesn't get by itself.
        SourceInitialized += (_, _) => TitleBar.RoundCorners(this);
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            // Nothing to sit over (before the window opens, or while it is in the tray): findable on the taskbar.
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
        }

        Button? safe = null;
        foreach (var choice in _confirmation.Choices)
        {
            var button = new Button
            {
                Content = choice.Text,
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = choice.IsSafe,
            };
            if (choice.Look == ChoiceLook.Plain)
                button.Padding = new Thickness(18, 7, 18, 7); // as tall as the primary button next to it, with its edge
            else
                button.Style = (Style)FindResource(choice.Look == ChoiceLook.Destructive ? "Button.Destructive" : "Button.Primary");
            button.Click += (_, _) =>
            {
                _confirmation.Press(choice);
                Close();
            };
            Buttons.Children.Add(button);
            if (choice.IsSafe)
                safe = button;
        }
        Loaded += (_, _) => safe?.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };
        // No title bar, so the dialog moves by dragging anywhere that isn't a button.
        MouseLeftButtonDown += (_, _) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed)
                DragMove();
        };
    }

    /// <summary>Whether the go-ahead button was pressed; false when the safe one was, or the dialog was closed any other way.</summary>
    public bool GoesAhead => _confirmation.GoesAhead;

    /// <summary>Shows the dialog modally and returns whether the user went ahead.</summary>
    public bool Ask()
    {
        ShowDialog();
        return GoesAhead;
    }

    /// <summary>Asks a question over <paramref name="owner"/> and returns whether the user went ahead.</summary>
    public static bool Ask(Window? owner, Question question) => new ConfirmDialog(owner, question).Ask();

    /// <summary>Shows a note with a single OK over <paramref name="owner"/>.</summary>
    public static void Tell(Window? owner, string message, string title) =>
        new ConfirmDialog(owner, title, message, Confirmation.Note()).Ask();
}
