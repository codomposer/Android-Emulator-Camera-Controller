using System.Windows;
using AndroidImageCamera.Models;

namespace AndroidImageCamera;

public partial class BootOptionsWindow : Window
{
    internal BootMode Mode { get; private set; }

    public BootOptionsWindow() => InitializeComponent();

    private void ChooseNormalBoot(object sender, RoutedEventArgs args) => Complete(BootMode.Normal);

    private void ChooseColdBoot(object sender, RoutedEventArgs args) => Complete(BootMode.Cold);

    private void Complete(BootMode mode)
    {
        Mode = mode;
        DialogResult = true;
    }
}
