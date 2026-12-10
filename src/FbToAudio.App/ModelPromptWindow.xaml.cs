using System.Windows;

namespace FbToAudio.App;

public enum ModelPromptChoice
{
    Download,
    Browse,
    Cancel,
}

public partial class ModelPromptWindow : Window
{
    public ModelPromptWindow() => InitializeComponent();

    public ModelPromptChoice Choice { get; private set; } = ModelPromptChoice.Cancel;

    public static ModelPromptChoice Ask(Window? owner, string title, string message, string browseLabel)
    {
        var window = new ModelPromptWindow { Title = title };
        window.MessageText.Text = message;
        window.BrowseButton.Content = browseLabel;
        if (owner is { IsVisible: true })
            window.Owner = owner;
        window.ShowDialog();
        return window.Choice;
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        Choice = ModelPromptChoice.Download;
        DialogResult = true;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        Choice = ModelPromptChoice.Browse;
        DialogResult = true;
    }
}
