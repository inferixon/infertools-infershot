using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Infershot;

internal sealed partial class Program
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromDays(1);
    private DispatcherTimer? updateTimer;
    private CancellationTokenSource? updateCancellation;
    private ReleaseUpdates.AvailableUpdate? pendingUpdate;
    private Version? announcedUpdate;

    private void StartUpdateChecks()
    {
        if (!ReleaseUpdates.IsUnpackaged()) return;
        updateCancellation = new CancellationTokenSource();
        updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        updateTimer.Tick += CheckForUpdate;
        updateTimer.Start();
    }

    private void StopUpdateChecks()
    {
        if (updateTimer is null) return;
        updateTimer.Stop();
        updateTimer.Tick -= CheckForUpdate;
        updateTimer = null;
        updateCancellation?.Cancel();
        updateCancellation?.Dispose();
    }

    private async void CheckForUpdate(object? sender, EventArgs e)
    {
        if (updateTimer is not { } timer) return;
        timer.Stop();
        if (exiting) return;
        try
        {
            if (pendingUpdate is null)
            {
                var installed = typeof(Program).Assembly.GetName().Version!;
                var update = await ReleaseUpdates.CheckAsync(installed, updateCancellation!.Token);
                if (updateTimer is null || exiting) return;
                if (update is not null && (announcedUpdate is null || update.Version > announcedUpdate))
                    pendingUpdate = update;
            }

            if (pendingUpdate is { } next && !opening && !switchingToHelp && overlay?.IsRunning != true &&
                Windows.Count == 0)
            {
                ShowUpdate(next);
                pendingUpdate = null;
                announcedUpdate = next.Version;
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            if (!exiting) Trace($"update check unavailable: {error.GetType().Name}");
        }
        finally
        {
            if (updateTimer is not null && !exiting)
            {
                timer.Interval = pendingUpdate is null ? UpdateInterval : TimeSpan.FromSeconds(5);
                timer.Start();
            }
        }
    }

    private void ShowUpdate(ReleaseUpdates.AvailableUpdate update)
    {
        var dialog = new Window
        {
            Title = "InferShot • Update", SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, UseLayoutRounding = true,
            FontFamily = UiTypography.Font, FontSize = 13,
            Background = new SolidColorBrush(Color.FromRgb(23, 26, 33)),
            Foreground = new SolidColorBrush(Color.FromRgb(238, 242, 247))
        };
        var chrome = new SolidColorBrush(Color.FromRgb(80, 89, 103));
        var header = new DockPanel { Background = chrome, LastChildFill = true };
        var close = WindowBrand.CreateCloseButton(dialog);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var heading = new Border
        {
            Child = WindowBrand.Header(dialog.Title, dialog.Foreground), Margin = new Thickness(8, 0, 0, 0),
            Background = Brushes.Transparent
        };
        heading.MouseLeftButtonDown += (_, _) => dialog.DragMove();
        header.Children.Add(heading);

        var content = new StackPanel { Margin = new Thickness(0, 16, 0, 12) };
        content.Children.Add(new TextBlock
        {
            Text = $"InferShot {update.Version} is available",
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16, 0, 16, 0)
        });
        const int actionPadding = 6;
        var actions = new Grid
        {
            Margin = new Thickness(actionPadding, 12, actionPadding, 0),
            ColumnDefinitions =
            {
                new() { MinWidth = 12 },
                new() { Width = GridLength.Auto },
                new() { MinWidth = 12 },
                new() { Width = GridLength.Auto },
                new() { MinWidth = 12 }
            }
        };
        var later = CreateUpdateAction("Later", actionPadding);
        var open = CreateUpdateAction("Open on GitHub", actionPadding);
        Grid.SetColumn(later, 1);
        Grid.SetColumn(open, 3);
        later.Click += (_, _) => dialog.Close();
        open.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(update.Page.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                dialog.Close();
            }
            catch (Win32Exception)
            {
                MessageBox.Show(dialog, "Could not open the GitHub release in your browser.", dialog.Title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        actions.Children.Add(later);
        actions.Children.Add(open);
        content.Children.Add(actions);
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(content);
        dialog.Content = new Border { BorderBrush = chrome, BorderThickness = new Thickness(1), Child = layout };
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        dialog.Show();
        Trace($"update available {update.Version}");
    }

    private static Button CreateUpdateAction(string label, int horizontalPadding)
    {
        var button = new Button
        {
            MinHeight = 32,
            Content = new TextBlock { Text = label, Margin = new Thickness(horizontalPadding, 5, horizontalPadding, 5) }
        };
        if (SystemParameters.HighContrast) return button;

        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.ForegroundProperty, GalleryButton.Brush("#9CBAD4")));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.ForegroundProperty, GalleryButton.Brush("#EEF4FB")));
        hover.Setters.Add(new Setter(UIElement.EffectProperty, GalleryButton.Glow));
        style.Triggers.Add(hover);

        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.Cursor = Cursors.Hand;
        button.Template = GalleryButton.ButtonSkin();
        button.Style = style;
        return button;
    }
}
