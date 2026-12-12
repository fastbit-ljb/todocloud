using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TodoCloud.Desktop;

public partial class MainWindow : Window
{
    private readonly CloudApi _api = new(store: WindowsSessionStore.ForCurrentUser());
    private IReadOnlyList<InboxIdea> _ideas = [];
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += Window_Loaded;
        Closed += (_, _) => _api.Dispose();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        try
        {
            if (_api.RestoreSession())
            {
                await OpenInboxAsync();
                return;
            }
        }
        catch (CloudApiException ex)
        {
            LoginError.Text = ex.Message;
            LoginError.Visibility = Visibility.Visible;
        }
        LoginView.Visibility = Visibility.Visible;
        EmailBox.Focus();
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = LoginAsync();
    }

    private void LoginButton_Click(object sender, RoutedEventArgs e) => _ = LoginAsync();

    private async Task LoginAsync()
    {
        if (_busy) return;
        var email = EmailBox.Text.Trim();
        if (email.Length == 0 || PasswordBox.Password.Length == 0)
        {
            LoginError.Text = "请输入邮箱和密码。";
            LoginError.Visibility = Visibility.Visible;
            return;
        }

        _busy = true;
        LoginButton.IsEnabled = false;
        LoginButton.Content = "登录中…";
        LoginError.Visibility = Visibility.Collapsed;
        try
        {
            await _api.LoginAsync(email, PasswordBox.Password);
            PasswordBox.Clear();
        }
        catch (CloudApiException ex)
        {
            LoginError.Text = ex.Message;
            LoginError.Visibility = Visibility.Visible;
            return;
        }
        finally
        {
            LoginButton.Content = "登录";
            LoginButton.IsEnabled = true;
            _busy = false;
        }
        await OpenInboxAsync();
    }

    private Task OpenInboxAsync()
    {
        if (!string.Equals(AccountText.Text, _api.Email, StringComparison.OrdinalIgnoreCase))
            ClearInbox();
        AccountText.Text = _api.Email;
        LoginView.Visibility = Visibility.Collapsed;
        InboxView.Visibility = Visibility.Visible;
        return RunBusyAsync(LoadIdeasAsync);
    }

    private void QuickIdeaBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = AddIdeaAsync();
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => _ = AddIdeaAsync();

    private async Task AddIdeaAsync()
    {
        var content = QuickIdeaBox.Text.Trim();
        if (content.Length == 0)
        {
            StatusText.Text = "先写下一个想法。";
            QuickIdeaBox.Focus();
            return;
        }
        await RunBusyAsync(async () =>
        {
            await _api.CreateIdeaAsync(content);
            QuickIdeaBox.Clear();
            try
            {
                await LoadIdeasAsync();
                StatusText.Text = "已保存并同步到云端。";
            }
            catch (CloudApiException) when (_api.IsSignedIn)
            {
                StatusText.Text = "已保存到云端，但列表刷新失败，请点“刷新”。";
            }
        });
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = RunBusyAsync(LoadIdeasAsync);

    private async Task LoadIdeasAsync()
    {
        StatusText.Text = "正在同步收件匣…";
        _ideas = await _api.ListIdeasAsync();
        RenderIdeas();
        StatusText.Text = $"已同步 · 共 {_ideas.Count} 条想法";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IdeaList is not null) RenderIdeas();
    }

    private void RenderIdeas()
    {
        IdeaList.Children.Clear();
        var query = SearchBox.Text.Trim();
        var filtered = _ideas.Where(idea => idea.Content.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || idea.Items.Any(item => item.Content.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToList();
        CountText.Text = query.Length == 0 ? $"想法  ·  {_ideas.Count}" : $"想法  ·  {filtered.Count} / {_ideas.Count}";
        if (filtered.Count == 0)
        {
            var empty = new Border
            {
                Background = Brushes.White,
                BorderBrush = Brush("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(24),
            };
            empty.Child = new TextBlock
            {
                Text = query.Length == 0 ? "这里还没有想法。上方写下第一条吧。" : "没有找到匹配的想法。",
                Foreground = Brush("Muted"),
                FontSize = 14,
            };
            IdeaList.Children.Add(empty);
            return;
        }

        foreach (var idea in filtered) IdeaList.Children.Add(BuildIdeaCard(idea));
    }

    private Border BuildIdeaCard(InboxIdea idea)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brush("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(18, 16, 15, 15),
            Margin = new Thickness(0, 0, 0, 10),
        };
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = idea.Content,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 15,
            FontWeight = FontWeights.Medium,
        });

        var details = new List<string>();
        if (idea.DurationMinutes is int duration) details.Add($"持续 {duration} 分钟");
        if (FormatDate(idea.StartAt) is string start) details.Add($"最早 {start}");
        if (FormatDate(idea.DueAt) is string due) details.Add($"最晚 {due}");
        if (details.Count > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", details),
                Foreground = Brush("Muted"),
                FontSize = 12,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        foreach (var item in idea.Items.Take(4))
        {
            text.Children.Add(new TextBlock
            {
                Text = $"•  {item.Content}",
                Foreground = Brush("Muted"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0),
            });
        }
        if (idea.Items.Count > 4)
        {
            text.Children.Add(new TextBlock
            {
                Text = $"还有 {idea.Items.Count - 4} 项细节",
                Foreground = Brush("Muted"),
                FontSize = 12,
                Margin = new Thickness(0, 5, 0, 0),
            });
        }
        layout.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var edit = new Button { Content = "编辑", Style = (Style)FindResource("TextButton") };
        edit.Click += async (_, _) => await EditIdeaAsync(idea);
        var delete = new Button { Content = "删除", Style = (Style)FindResource("TextButton"), Foreground = new SolidColorBrush(Color.FromRgb(161, 69, 62)) };
        delete.Click += async (_, _) => await DeleteIdeaAsync(idea);
        actions.Children.Add(edit);
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 1);
        layout.Children.Add(actions);
        card.Child = layout;
        return card;
    }

    private async Task EditIdeaAsync(InboxIdea idea)
    {
        if (_busy) return;
        var editor = new IdeaEditorWindow(_api, idea) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            if (!_api.IsSignedIn) ShowExpiredLogin();
            return;
        }
        await RunBusyAsync(async () =>
        {
            try
            {
                await LoadIdeasAsync();
                StatusText.Text = "修改已同步到云端。";
            }
            catch (CloudApiException) when (_api.IsSignedIn)
            {
                StatusText.Text = "修改已保存到云端，但列表刷新失败，请点“刷新”。";
            }
        });
    }

    private async Task DeleteIdeaAsync(InboxIdea idea)
    {
        if (_busy) return;
        var answer = MessageBox.Show(this, "删除这条想法？删除后无法恢复。", "确认删除",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await RunBusyAsync(async () =>
        {
            await _api.DeleteIdeaAsync(idea.Id);
            try
            {
                await LoadIdeasAsync();
                StatusText.Text = "想法已删除。";
            }
            catch (CloudApiException) when (_api.IsSignedIn)
            {
                StatusText.Text = "已从云端删除，但列表刷新失败，请点“刷新”。";
            }
        });
    }

    private async void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        InboxView.IsEnabled = false;
        try
        {
            await _api.LogoutAsync();
            ClearInbox();
            AccountText.Text = "";
            EmailBox.Clear();
            LoginError.Text = _api.SessionWarning;
            LoginError.Visibility = _api.SessionWarning is null ? Visibility.Collapsed : Visibility.Visible;
            InboxView.Visibility = Visibility.Collapsed;
            LoginView.Visibility = Visibility.Visible;
            EmailBox.Focus();
        }
        finally
        {
            InboxView.IsEnabled = true;
            _busy = false;
        }
    }

    private void ClearInbox()
    {
        _ideas = [];
        QuickIdeaBox.Clear();
        SearchBox.Clear();
        CountText.Text = "想法";
        IdeaList.Children.Clear();
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        InboxView.IsEnabled = false;
        try
        {
            await action();
        }
        catch (CloudApiException ex)
        {
            StatusText.Text = ex.Message;
            if (!_api.IsSignedIn)
                ShowExpiredLogin(ex.Message);
        }
        finally
        {
            SessionWarning.Text = _api.SessionWarning;
            SessionWarning.Visibility = _api.SessionWarning is null ? Visibility.Collapsed : Visibility.Visible;
            InboxView.IsEnabled = true;
            _busy = false;
        }
    }

    private SolidColorBrush Brush(string key) => (SolidColorBrush)FindResource(key);

    private void ShowExpiredLogin(string message = "登录已过期，请重新登录。")
    {
        InboxView.Visibility = Visibility.Collapsed;
        LoginView.Visibility = Visibility.Visible;
        LoginError.Text = _api.SessionWarning is null ? message : $"{message} {_api.SessionWarning}";
        LoginError.Visibility = Visibility.Visible;
        EmailBox.Text = AccountText.Text;
        PasswordBox.Focus();
    }

    private static string? FormatDate(string? raw)
        => DateTimeOffset.TryParse(raw, out var date) ? date.ToLocalTime().ToString("M月d日 HH:mm") : null;
}
