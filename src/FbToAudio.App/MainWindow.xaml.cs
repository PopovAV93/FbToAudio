using System.ComponentModel;
using System.Windows;
using FbToAudio.App.ViewModels;

namespace FbToAudio.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel.IsIdle && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            ViewModel.LoadBook(files[0]);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        ViewModel.SaveSettings();
        ViewModel.StopPlayback();
        Task.Run(() => ViewModel.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));
        base.OnClosing(e);
    }
}
