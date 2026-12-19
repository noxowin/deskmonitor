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
        private readonly PluginPanelLoad _load;
        private bool _commandPending;
        private bool _animating;

        public PluginDevicePanel()
        {
            InitializeComponent();
            Sweep.RenderTransform = new ScaleTransform();
            _load = new PluginPanelLoad((text, retry) =>
            {
                LoadStatus.Text = text ?? "";
                LoadStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
                RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
                UpdateViews();
            });
            Loaded += (_, __) => UpdateViews();
            Unloaded += (_, __) => UpdateRadar(false);
        }

        internal void Refresh(PluginSection section)
        {
            if (section?.Plugin.Manifest.DevicePanel != true)
            {
                if (_plugin != null)
                {
                    _plugin = null;
                    _lastPanel = null;
                    _devices = Array.Empty<DeviceItem>();
                    SetFiles(Array.Empty<string>());
                    _load.Reset();
                }
                Visibility = Visibility.Collapsed;
                UpdateRadar(false);
                return;
            }
            Visibility = Visibility.Visible;
            bool pluginChanged = !ReferenceEquals(_plugin, section.Plugin) && (_plugin == null || !_plugin.SameFile(section.Plugin));
            if (pluginChanged)
            {
                _plugin = section.Plugin;
                _lastPanel = null;
                _load.Reset();
                SetFiles(Array.Empty<string>());
                SetOperation(null);
                GridMode.IsChecked = DeviceView.Contains(section.Id);
                SignalMode.IsChecked = GridMode.IsChecked != true;
                MoveViewThumb(animate: false);
            }
            var panel = section.DevicePanel;
            if (pluginChanged || !PluginSection.PanelsMatch(_lastPanel, panel))
            {
                _lastPanel = panel;
                string selectedId = _recipient?.Id;
                var phone = PluginSymbol.ParseShape(panel?.Symbols?.Phone);
                var tablet = PluginSymbol.ParseShape(panel?.Symbols?.Tablet);
                var computer = PluginSymbol.ParseShape(panel?.Symbols?.Computer);
                LocalDeviceIcon.Data = computer;
                LocalDeviceFallback.Visibility = computer == null ? Visibility.Visible : Visibility.Collapsed;
                _devices = (panel?.Devices ?? Array.Empty<PanelDevice>()).Where(device => device != null
                    && !string.IsNullOrWhiteSpace(device.Id) && !string.IsNullOrWhiteSpace(device.Name))
                    .Select(device => new DeviceItem(device, device.Kind == "phone" ? phone : device.Kind == "tablet" ? tablet : computer)).ToArray();
                Devices.ItemsSource = _devices;
                UpdateFileControls();
                SelectRecipient(_devices.FirstOrDefault(device => device.Id == selectedId));
                UpdateRadarPage();
                Actions.ItemsSource = (panel?.Actions ?? Array.Empty<PanelAction>()).Where(action => action != null
                    && !string.IsNullOrWhiteSpace(action.Id) && !string.IsNullOrWhiteSpace(action.Label));
            }
            EmptyText.Text = panel?.Discovering == true ? "等待同一局域网内的设备出现。" : "暂无可选设备。";
            _load.Observe(panel != null);
            if (pluginChanged) StartPanel();
            var row = section.Rows.FirstOrDefault(item => item.IconOnly);
            CurrentStatus.Text = row == null ? section.Status : string.Join("  ·  ",
                new[] { row.Value, row.Detail }.Where(text => !string.IsNullOrWhiteSpace(text)));
            CurrentStatus.Visibility = string.IsNullOrWhiteSpace(CurrentStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
            UpdateViews();
        }

        private void Retry_Click(object sender, RoutedEventArgs e) => StartPanel();

        private async void StartPanel() => await _load.StartAsync(() => PluginProbe.OpenPanelAsync(_plugin),
            "正在启动设备发现…", "无法启动设备发现：");

        private void ViewMode_Click(object sender, RoutedEventArgs e)
        {
            if (_plugin == null) return;
            MoveViewThumb(animate: true);
            if (GridMode.IsChecked == true) DeviceView.Add(_plugin.Manifest.Id);
            else
            {
                DeviceView.Remove(_plugin.Manifest.Id);
                int selected = Array.IndexOf(_devices, _recipient);
                if (selected >= 0 && selected / RadarPageSize != _radarPage)
                {
                    _radarPage = selected / RadarPageSize;
                    UpdateRadarPage();
                }
            }
            UpdateViews();
        }

        private void MoveViewThumb(bool animate)
        {
            double target = SignalMode.IsChecked == true ? GridMode.Width : 0d;
            double current = ViewThumb.X;
            ViewThumb.BeginAnimation(TranslateTransform.XProperty, null);
            ViewThumb.X = target;
            if (animate && SystemParameters.ClientAreaAnimation && Math.Abs(target - current) > 0.1)
                ViewThumb.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(165))
                    {
                        FillBehavior = FillBehavior.Stop,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    });
        }

        private void UpdateViews() => UpdateRadar(_lastPanel?.Discovering == true || _load.Pending);

        private void UpdateRadar(bool scan)
        {
            bool radar = SignalMode.IsChecked == true;
            Radar.Visibility = radar ? Visibility.Visible : Visibility.Collapsed;
            DeviceScroll.Visibility = !radar && _devices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Visibility = _devices.Length == 0 && LoadStatus.Visibility != Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
            bool animate = IsLoaded && scan && Radar.Visibility == Visibility.Visible && SystemParameters.ClientAreaAnimation;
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

        private async void Device_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is DeviceItem device) || !device.CanSend || _commandPending) return;
            SelectRecipient(device);
            if (!_external) await SendFilesAsync();
        }

        private void ChooseFiles_Click(object sender, RoutedEventArgs e) => ChooseFiles();

        // Legacy panels can still offer manual sends to devices that explicitly advertise canSend.
        private bool CanPickFiles => _plugin?.SupportsFileShare == true || _devices.Any(device => device.CanSend);

        private void UpdateFileControls() => FileControls.Visibility =
            CanPickFiles || _files.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        internal void ChooseFiles()
        {
            var plugin = _plugin;
            if (plugin == null || !CanPickFiles) return;
            var window = Window.GetWindow(this);
            if (window == null) return;
            var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true };
            if (window is DetailWindow detail ? !detail.PickPluginFiles(picker) : picker.ShowDialog(window) != true) return;
            if (plugin.SameFile(_plugin) && CanPickFiles) SetFiles(picker.FileNames);
        }

        private bool _external;
        internal void SetFiles(string[] files, bool external = false)
        {
            if (external && _plugin?.SupportsFileShare != true) return;
            _external = external;
            _files = files;
            SelectRecipient(null);
            UpdateFileControls();
            RefreshFiles();
        }

        internal void ClearExternalFiles()
        {
            if (_external) SetFiles(Array.Empty<string>());
        }

        private void ClearFiles_Click(object sender, RoutedEventArgs e) => SetFiles(Array.Empty<string>());

        private async void SendFiles_Click(object sender, RoutedEventArgs e) => await SendFilesAsync();

        private async Task SendFilesAsync()
        {
            if (_recipient?.CanSend != true || _files.Length == 0 || _commandPending) return;
            if (_external && _plugin?.SupportsFileShare != true) return;
            await SendAsync(new PanelRequest { Action = "send", Device = _recipient.Id, Files = _files });
        }

        private void SelectRecipient(DeviceItem device)
        {
            if (_recipient != null) _recipient.IsSelected = false;
            _recipient = device;
            if (_recipient != null) _recipient.IsSelected = true;
            RefreshSendButton();
        }

        private void RefreshFiles()
        {
            string first = _files.Length == 0 ? "" : Path.GetFileName(_files[0]);
            FileSummary.Text = _files.Length == 0 ? "尚未选择文件"
                : _files.Length == 1 ? first : $"{first} 等 {_files.Length} 个文件";
            FileSummary.ToolTip = _files.Length == 0 ? null : string.Join(Environment.NewLine, _files.Take(20));
            ClearFiles.Visibility = _files.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshSendButton();
        }

        private void RefreshSendButton()
        {
            SendFiles.IsEnabled = !_commandPending && _recipient?.CanSend == true && _files.Length > 0;
            Recipient.Text = _files.Length == 0
                ? (_recipient == null ? "先选择要发送的文件" : "发送给 " + _recipient.Name)
                : (_recipient?.CanSend == true ? "发送给 " + _recipient.Name : _external ? "选择设备后点击发送" : "点击设备头像发送");
            Recipient.ToolTip = _recipient?.Name;
        }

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
            RadarPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Hidden;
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
            var plugin = _plugin;
            _commandPending = true;
            RefreshSendButton();
            SetOperation(null);
            try { await PanelChannel.SendAsync(plugin.Manifest.Id, request); }
            catch (Exception ex)
            {
                if (ReferenceEquals(_plugin, plugin)) SetOperation("插件操作未送达：" + ex.Message);
            }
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
            public DeviceItem(PanelDevice device, Geometry icon)
            {
                Id = device.Id;
                Name = PluginRow.SingleLine(device.Name, 90);
                Detail = PluginRow.SingleLine(device.Detail, 60);
                CanSend = device.CanSend;
                Icon = icon;
                Glyph = device.Kind == "phone" ? "\uE8EA" : device.Kind == "tablet" ? "\uE70A" : "\uE7F4";
            }
            public string Id { get; }
            public string Name { get; }
            public string Detail { get; }
            public string Glyph { get; }
            public Geometry Icon { get; }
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
                // Direction and radius spread out the labels. LAN discovery has no distance reading.
                double angle = -Math.PI / 4d + index * 2d * Math.PI / count;
                double radius = 84d + (index % 3) * 9d;
                Left = 110d + radius * Math.Cos(angle);
                Top = 128d + radius * Math.Sin(angle);
            }
            public DeviceItem Device { get; }
            public double Left { get; }
            public double Top { get; }
        }
    }
}
