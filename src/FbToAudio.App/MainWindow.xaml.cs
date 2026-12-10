using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using FbToAudio.App.Services;
using FbToAudio.App.ViewModels;

namespace FbToAudio.App;

public partial class MainWindow : Window
{
    private bool _shutdownStarted;
    private bool _shutdownFinished;

    private bool _modelCheckStarted;

    public MainWindow() => InitializeComponent();

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_modelCheckStarted)
            return;
        _modelCheckStarted = true;
        Dispatcher.BeginInvoke(StartModelCheckAsync);
    }

    private async void StartModelCheckAsync()
    {
        try
        {
            var hadModel = AppPaths.ExistingModel is not null;
            if (!hadModel && !await ViewModel.EnsureModelAsync())
                return;
            ViewModel.RefreshModelLabel();
            if (hadModel)
                await ViewModel.LookForNewerModelAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel.IsIdle && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            ViewModel.LoadBook(files[0]);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_shutdownFinished)
        {
            base.OnClosing(e);
            return;
        }

        // Closing is cancelled until the worker is stopped. Task.Run would copy the WPF
        // synchronization context onto a pool thread, and cancelling playback from there
        // touches MediaPlayer and bindings on the wrong thread.
        e.Cancel = true;
        if (_shutdownStarted)
            return;

        _shutdownStarted = true;
        IsEnabled = false;
        try
        {
            ViewModel.SaveSettings();
            ViewModel.StopPlayback();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        Dispatcher.BeginInvoke(ShutdownAsync);
    }

    private async void ShutdownAsync()
    {
        try
        {
            await ViewModel.DisposeAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        _shutdownFinished = true;
        Close();
    }
}
