using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AndroidImageCamera.ViewModels;

namespace AndroidImageCamera;

public partial class MainWindow : Window
{
    private Point lastImagePointer;

    public MainWindow()
    {
        InitializeComponent();
        // Open at the full usable height of the primary screen, above the taskbar.
        var workArea = SystemParameters.WorkArea;
        Height = workArea.Height;
        Top = workArea.Top;
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        var model = new MainViewModel(Dispatcher, () =>
        {
            var dialog = new BootOptionsWindow { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Mode : null;
        });
        DataContext = model;
        Loaded += async (_, _) => await model.InitializeAsync();
        Deactivated += (_, _) => model.HideRecentPreview();
        model.Entries.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Add && args.NewItems is { Count: > 0 } added)
            {
                var entry = added[0];
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (ActivityList.IsLoaded && ActivityList.Items.Contains(entry))
                        ActivityList.ScrollIntoView(entry);
                });
            }
        };
    }

    private async void ShowRecentHoverPreview(object sender, MouseEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: RecentImage item })
        {
            PositionRecentHoverPreview(sender, args);
            await ((MainViewModel)DataContext).ShowRecentPreviewAsync(item);
        }
    }

    private void PositionRecentHoverPreview(object sender, MouseEventArgs args) =>
        RecentHoverPopup.PlacementRectangle = new Rect(args.GetPosition(RecentList), new Size());

    private void HideRecentHoverPreview(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: RecentImage item })
            ((MainViewModel)DataContext).HideRecentPreview(item);
    }

    private void BeginImageDrag(object sender, MouseButtonEventArgs args)
    {
        FramingPreview.Focus();
        lastImagePointer = args.GetPosition(FramingPreview);
        args.Handled = FramingPreview.CaptureMouse();
    }

    private void EndImageDrag(object sender, MouseButtonEventArgs args)
    {
        if (FramingPreview.IsMouseCaptured)
        {
            FramingPreview.ReleaseMouseCapture();
            args.Handled = true;
        }
    }

    private void MoveImageDrag(object sender, MouseEventArgs args)
    {
        if (!FramingPreview.IsMouseCaptured)
            return;
        if (args.LeftButton != MouseButtonState.Pressed)
        {
            FramingPreview.ReleaseMouseCapture();
            return;
        }
        var position = args.GetPosition(FramingPreview);
        var delta = position - lastImagePointer;
        lastImagePointer = position;
        if (FramingPreview.ActualWidth > 0 && FramingPreview.ActualHeight > 0)
            ((MainViewModel)DataContext).MoveImage(delta.X / FramingPreview.ActualWidth, delta.Y / FramingPreview.ActualHeight);
        args.Handled = true;
    }

    private void MoveImageWithKeyboard(object sender, KeyEventArgs args)
    {
        var movement = args.Key switch
        {
            Key.Left => new Vector(-0.04, 0),
            Key.Right => new Vector(0.04, 0),
            Key.Up => new Vector(0, -0.04),
            Key.Down => new Vector(0, 0.04),
            _ => default
        };
        if (movement != default)
        {
            ((MainViewModel)DataContext).MoveImage(movement.X, movement.Y);
            args.Handled = true;
        }
    }
}
