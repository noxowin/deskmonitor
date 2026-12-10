using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using MonitorPlugin;

namespace deskmonitor
{
    public sealed partial class PluginDevicePanel : UserControl
    {
        private static readonly HashSet<string> DeviceView = new HashSet<string>(StringComparer.Ordinal);
        private const int RadarPageSize = 6;
        private InstalledPlugin _plugin;
        private DevicePanelState _lastPanel;
        private DeviceItem[] _devices = Array.Empty<DeviceItem>();
        private DeviceItem _recipient;
        private string[] _files = Array.Empty<string>();
        private int _radarPage;
        private bool _starting;
        private bool _commandPending;
        private bool _animating;

        public PluginDevicePanel()
        {
            InitializeComponent();
            Sweep.RenderTransform = new ScaleTransform();
            Unloaded += (_, __) => UpdateRadar(false);
        }

        internal void Refresh(PluginSection section)
        {
            if (section?.Plugin.Manifest.DevicePanel != true)
            {
                Visibility = Visibility.Collapsed;
                UpdateRadar(false);
                return;
            }
            Visibility = Visibility.Visible;
            if (!ReferenceEquals(_plugin, section.Plugin) && (_plugin == null || !_plugin.SameFile(section.Plugin)))
            {
                _plugin = section.Plugin;
                _lastPanel = null;
                GridMode.IsChecked = DeviceView.Contains(section.Id);
                SignalMode.IsChecked = GridMode.IsChecked != true;
                StartPanel();
            }
            var panel = section.DevicePanel;
            if (!PluginSection.PanelsMatch(_lastPanel, panel))
            {
                _lastPanel = panel;
                string selectedId = _recipient?.Id;
                _devices = (panel?.Devices ?? Array.Empty<PanelDevice>()).Where(device => device != null
                    && !string.IsNullOrWhiteSpace(device.Id) && !string.IsNullOrWhiteSpace(device.Name))
                    .Select(device => new DeviceItem(device)).ToArray();
                Devices.ItemsSource = _devices;
                SelectRecipient(_devices.FirstOrDefault(device => device.Id == selectedId));
                UpdateRadarPage();
                EmptyText.Visibility = _devices.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Actions.ItemsSource = (panel?.Actions ?? Array.Empty<PanelAction>()).Where(action => action != null
                    && !string.IsNullOrWhiteSpace(action.Id) && !string.IsNullOrWhiteSpace(action.Label));
            }
            EmptyText.Text = panel?.Discovering == true ? "等待同一局域网内的设备出现。" : "暂无可选设备。";
            if (_starting) EmptyText.Text = "正在启动设备发现…";
            var row = section.Rows.FirstOrDefault(item => item.IconOnly);
            CurrentStatus.Text = row == null ? section.Status : string.Join("  ·  ",
                new[] { row.Value, row.Detail }.Where(text => !string.IsNullOrWhiteSpace(text)));
            CurrentStatus.Visibility = string.IsNullOrWhiteSpace(CurrentStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
            UpdateViews();
        }

        private async void StartPanel()
        {
            var plugin = _plugin;
            _starting = true;
            try
            {
                await PluginProbe.OpenPanelAsync(plugin);
                // Process creation and the first shared snapshot are separate.
                for (int i = 0; i < 12 && _lastPanel == null && IsLoaded; i++) await Task.Delay(250);
            }
            catch (Exception ex) { SetOperation("无法启动设备发现：" + ex.Message); }
            finally
            {
                _starting = false;
                if (_lastPanel == null) EmptyText.Text = "设备面板暂未就绪。关闭面板后可以重试。";
                UpdateViews();
            }
        }

        private void ViewMode_Click(object sender, RoutedEventArgs e)
        {
            if (_plugin == null) return;
            if (GridMode.IsChecked == true) DeviceView.Add(_plugin.Manifest.Id);
            else
            {
                DeviceView.Remove(_plugin.Manifest.Id);
                int selected = Array.IndexOf(_devices, _recipient);
                if (selected >= 0) _radarPage = selected / RadarPageSize;
                UpdateRadarPage();
            }
            UpdateViews();
        }

        private void UpdateViews() => UpdateRadar(_lastPanel?.Discovering == true || _starting);

        private void UpdateRadar(bool scan)
        {
            bool radar = SignalMode.IsChecked == true;
            Radar.Visibility = radar ? Visibility.Visible : Visibility.Collapsed;
            DeviceScroll.Visibility = !radar && _devices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool animate = scan && Radar.Visibility == Visibility.Visible && SystemParameters.ClientAreaAnimation;
            if (_animating == animate) return;
            _animating = animate;
            var scale = (ScaleTransform)Sweep.RenderTransform;
            var duration = new Duration(TimeSpan.FromSeconds(1.8));
            var motion = animate ? new DoubleAnimation(0.7, 2.65, duration) { RepeatBehavior = RepeatBehavior.Forever } : null;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
            Sweep.BeginAnimation(OpacityProperty,
                animate ? new DoubleAnimation(0.55, 0, duration) { RepeatBehavior = RepeatBehavior.Forever } : null);
        }

        private void Device_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is DeviceItem device && device.CanSend && !_commandPending)
                SelectRecipient(device);
        }

        private void ChooseFiles_Click(object sender, RoutedEventArgs e)
        {
            if (!(Window.GetWindow(this) is DetailWindow window)) return;
            var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true };
            if (!window.PickPluginFiles(picker)) return;
            _files = picker.FileNames;
            RefreshFiles();
        }

        private void ClearFiles_Click(object sender, RoutedEventArgs e)
        {
            _files = Array.Empty<string>();
            RefreshFiles();
        }

        private async void SendFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_recipient?.CanSend != true || _files.Length == 0 || _commandPending) return;
            await SendAsync(new PanelRequest { Action = "send", Device = _recipient.Id, Files = _files });
        }

        private void SelectRecipient(DeviceItem device)
        {
            if (_recipient != null) _recipient.IsSelected = false;
            _recipient = device;
            if (_recipient != null) _recipient.IsSelected = true;
            Recipient.Text = device == null ? "请选择接收设备" : "发送给 " + device.Name;
            Recipient.ToolTip = device?.Name;
            RefreshSendButton();
        }

        private void RefreshFiles()
        {
            string first = _files.Length == 0 ? "" : Path.GetFileName(_files[0]);
            FileSummary.Text = _files.Length == 0 ? "尚未选择文件"
                : _files.Length == 1 ? first : $"{first} 等 {_files.Length} 个文件";
            FileSummary.ToolTip = _files.Length == 0 ? null : string.Join(Environment.NewLine, _files.Select(Path.GetFileName));
            ClearFiles.Visibility = _files.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshSendButton();
        }

        private void RefreshSendButton() =>
            SendFiles.IsEnabled = !_commandPending && _recipient?.CanSend == true && _files.Length > 0;

        private void PreviousRadarPage_Click(object sender, RoutedEventArgs e)
        {
            _radarPage--;
            UpdateRadarPage();
        }

        private void NextRadarPage_Click(object sender, RoutedEventArgs e)
        {
            _radarPage++;
            UpdateRadarPage();
        }

        private void UpdateRadarPage()
        {
            int pages = Math.Max(1, (_devices.Length + RadarPageSize - 1) / RadarPageSize);
            _radarPage = Math.Max(0, Math.Min(_radarPage, pages - 1));
            var page = _devices.Skip(_radarPage * RadarPageSize).Take(RadarPageSize).ToArray();
            RadarNodes.ItemsSource = page.Select((device, index) => new RadarNode(device, index, page.Length)).ToArray();
            RadarPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            RadarPage.Text = $"{_radarPage + 1} / {pages}";
            PreviousRadarPage.IsEnabled = _radarPage > 0;
            NextRadarPage.IsEnabled = _radarPage + 1 < pages;
        }

        private async void Action_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is PanelAction action && !_commandPending)
                await SendAsync(new PanelRequest { Action = action.Id, Device = action.Target });
        }

        private async Task SendAsync(PanelRequest request)
        {
            _commandPending = true;
            RefreshSendButton();
            SetOperation(null);
            try { await PanelChannel.SendAsync(_plugin.Manifest.Id, request); }
            catch (Exception ex) { SetOperation("插件操作未送达：" + ex.Message); }
            finally { _commandPending = false; RefreshSendButton(); }
        }

        private void SetOperation(string value)
        {
            OperationStatus.Text = value ?? "";
            OperationStatus.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private sealed class DeviceItem : INotifyPropertyChanged
        {
            private bool _selected;
            public DeviceItem(PanelDevice device)
            {
                Id = device.Id;
                Name = PluginRow.SingleLine(device.Name, 90);
                Detail = PluginRow.SingleLine(device.Detail, 60);
                CanSend = device.CanSend;
                Glyph = device.Kind == "phone" ? "\uE8EA" : device.Kind == "tablet" ? "\uE70A" : "\uE7F4";
            }
            public string Id { get; }
            public string Name { get; }
            public string Detail { get; }
            public string Glyph { get; }
            public bool CanSend { get; }
            public bool IsSelected
            {
                get => _selected;
                set
                {
                    if (_selected == value) return;
                    _selected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        private sealed class RadarNode
        {
            public RadarNode(DeviceItem device, int index, int count)
            {
                Device = device;
                // Equal spacing shows who is discoverable without implying a measured distance.
                double angle = -Math.PI / 2d + index * 2d * Math.PI / count;
                Left = 90d + 62d * Math.Cos(angle);
                Top = 76d + 62d * Math.Sin(angle);
            }
            public DeviceItem Device { get; }
            public double Left { get; }
            public double Top { get; }
        }
    }
}
