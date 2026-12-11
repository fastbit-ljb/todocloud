using System.Windows;
using System.ComponentModel;

namespace TodoCloud.Desktop;

public partial class IdeaEditorWindow : Window
{
    private readonly CloudApi _api;
    private readonly InboxIdea _idea;
    private bool _saving;
    public string ContentText => ContentBox.Text.Trim();

    public IdeaEditorWindow(CloudApi api, InboxIdea idea)
    {
        InitializeComponent();
        _api = api;
        _idea = idea;
        ContentBox.Text = idea.Content;
        ContentBox.Focus();
        ContentBox.CaretIndex = ContentBox.Text.Length;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_saving) e.Cancel = true;
        base.OnClosing(e);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ContentText.Length == 0)
        {
            MessageBox.Show(this, "请输入想法内容。", "TodoCloud", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ContentText == _idea.Content)
        {
            DialogResult = false;
            return;
        }
        _saving = true;
        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        SaveError.Visibility = Visibility.Collapsed;
        try
        {
            await _api.UpdateIdeaAsync(_idea.Id, ContentText);
            _saving = false;
            DialogResult = true;
        }
        catch (CloudApiException ex)
        {
            SaveError.Text = ex.Message;
            SaveError.Visibility = Visibility.Visible;
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }
}
