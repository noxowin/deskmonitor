using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using iNKORE.UI.WPF.Modern.Controls;
using MonitorPlugin;

namespace deskmonitor
{
    public sealed partial class PluginPanelSettingsView : UserControl
    {
        private InstalledPlugin _plugin;
        private PanelSetting[] _settings;
        private readonly PluginPanelLoad _load;

        public PluginPanelSettingsView()
        {
            InitializeComponent();
            _load = new PluginPanelLoad((text, retry) =>
            {
                SetStatus(text);
                RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
            });
            Loaded += (_, __) => StartIfNeeded();
            IsVisibleChanged += (_, __) => StartIfNeeded();
        }

        internal void Refresh(InstalledPlugin plugin, PanelSetting[] settings)
        {
            if (plugin?.Manifest.PanelSettings != true) plugin = null;
            if (!ReferenceEquals(_plugin, plugin))
            {
                _plugin = plugin;
                _settings = null;
                _load.Reset();
                Cards.Children.Clear();
            }
            if (plugin == null)
            {
                Visibility = Visibility.Collapsed;
                return;
            }

            if (!PluginSection.SettingsMatch(_settings, settings))
            {
                _settings = settings;
                Cards.Children.Clear();
                foreach (var setting in settings ?? Array.Empty<PanelSetting>())
                    if (!string.IsNullOrWhiteSpace(setting?.Title)) AddCard(setting);
                _load.Observe(settings != null);
            }
            Visibility = Visibility.Visible;
            StartIfNeeded();
        }

        private async void StartIfNeeded()
        {
            if (_plugin == null || _load.Started || !IsLoaded || !IsVisible) return;
            await LoadSettingsAsync();
        }

        private async void Retry_Click(object sender, RoutedEventArgs e) => await LoadSettingsAsync();

        private Task LoadSettingsAsync() => _load.StartAsync(() => PluginProbe.OpenSettingsPanelAsync(_plugin),
            "正在读取插件设置…", "无法读取插件设置：");

        private void AddCard(PanelSetting setting)
        {
            var card = new SettingsCard { Header = setting.Title, Description = setting.Description,
                Margin = new Thickness(0, 0, 0, 4) };
            var choices = (setting.Choices ?? Array.Empty<PanelSettingChoice>())
                .Where(choice => !string.IsNullOrWhiteSpace(choice?.Id) && !string.IsNullOrWhiteSpace(choice.Label)).ToArray();
            if (!string.IsNullOrWhiteSpace(setting.Id) && choices.Length != 0)
            {
                var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(PanelSettingChoice.Label),
                    SelectedValuePath = nameof(PanelSettingChoice.Id), SelectedValue = setting.Selected,
                    MinWidth = 150, MaxWidth = 300, IsEnabled = !setting.Locked };
                AutomationProperties.SetName(combo, setting.Title);
                combo.SelectionChanged += async (_, __) =>
                {
                    if (combo.SelectedValue is string value) await SendAsync(setting.Id, value);
                };
                card.Content = combo;
            }
            else if (setting.Actions != null)
            {
                var buttons = new WrapPanel { IsEnabled = !setting.Locked };
                foreach (var action in setting.Actions)
                {
                    if (string.IsNullOrWhiteSpace(action?.Id) || string.IsNullOrWhiteSpace(action.Label)) continue;
                    var button = new Button { Content = action.Label, Margin = new Thickness(6, 0, 0, 0) };
                    button.Click += async (_, __) => await SendAsync(action.Id, action.Target);
                    buttons.Children.Add(button);
                }
                card.Content = buttons;
            }
            Cards.Children.Add(card);
        }

        private async Task SendAsync(string action, string target)
        {
            var plugin = _plugin;
            if (plugin == null) return;
            SetStatus(null);
            var window = Window.GetWindow(this);
            try
            {
                await PanelChannel.SendAsync(plugin.Manifest.Id, new PanelRequest { Action = action, Device = target,
                    OwnerWindow = window == null ? 0 : new WindowInteropHelper(window).Handle.ToInt64() });
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_plugin, plugin)) SetStatus("无法修改插件设置：" + ex.Message);
            }
        }

        private void SetStatus(string text)
        {
            StatusText.Text = text ?? "";
            StatusText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
