using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using iNKORE.UI.WPF.Modern.Helpers;

namespace deskmonitor
{
    public partial class AccentColorPicker : UserControl
    {
        public static readonly DependencyProperty DraftColorProperty = DependencyProperty.Register(nameof(DraftColor),
            typeof(Color), typeof(AccentColorPicker), new PropertyMetadata(Colors.Gray, OnDraftColorChanged));

        public Color DraftColor
        {
            get => (Color)GetValue(DraftColorProperty);
            set => SetValue(DraftColorProperty, value);
        }

        internal event Action<string> AccentChanged;
        private readonly Swatch[] _colors = AccentPalette.GridColors()
            .Select(item => new Swatch(item.Name, item.Color)).ToArray();
        private readonly SolidColorBrush _appliedBrush = new SolidColorBrush();
        private readonly SolidColorBrush _draftBrush = new SolidColorBrush();
        private readonly SolidColorBrush _systemBrush = new SolidColorBrush();
        private string _appliedId;
        private bool _ready;
        private bool _settingHex;
        private bool _settingSelection;

        public AccentColorPicker()
        {
            InitializeComponent();
            PivotNavButtonFix.Apply(PickerTabs);
            Swatches.ItemsSource = _colors;
            AppliedChip.Background = _appliedBrush;
            DraftChip.Background = _draftBrush;
            SystemChip.Background = _systemBrush;
            Loaded += (s, e) =>
            {
                ColorsHelper.Current.SystemAccentColorChanged += SystemAccent_Changed;
                UpdateSystemAccent();
            };
            Unloaded += (s, e) => ColorsHelper.Current.SystemAccentColorChanged -= SystemAccent_Changed;
        }

        internal void LoadColor(string id)
        {
            _ready = true;
            _appliedId = AccentPalette.ResolveColor(id).HasValue ? id : null;
            UpdateSystemAccent();
            UpdateApplied();
            SetDraft(_appliedBrush.Color);
        }

        internal void ApplyTheme() => PivotNavButtonFix.Reapply(PickerTabs);

        private void SystemAccent_Changed(object sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess()) UpdateSystemAccent();
            else Dispatcher.BeginInvoke(new Action(() => { if (IsLoaded) UpdateSystemAccent(); }));
        }

        private void UpdateSystemAccent()
        {
            if (!_ready) return;
            _systemBrush.Color = ColorsHelper.Current.SystemAccentColor;
            SystemButton.ToolTip = $"Windows 强调色  {AccentPalette.ToHex(_systemBrush.Color)}";
            if (_appliedId != null) return;
            bool trackDraft = DraftColor == _appliedBrush.Color && AccentPalette.TryParseHex(HexBox.Text, out _);
            UpdateApplied();
            if (trackDraft) SetDraft(_appliedBrush.Color);
            else UpdateButtons();
        }

        private void UpdateApplied()
        {
            _appliedBrush.Color = AccentPalette.ResolveColor(_appliedId) ?? _systemBrush.Color;
            string hex = AccentPalette.ToHex(_appliedBrush.Color);
            AppliedColorText.Text = _appliedId == null ? $"Windows 强调色  {hex}" : $"当前强调色  {hex}";
        }

        private static void OnDraftColorChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
        {
            var picker = (AccentColorPicker)owner;
            if (picker._ready) picker.UpdateDraft();
        }

        private void SetDraft(Color color)
        {
            if (DraftColor == color) UpdateDraft();
            else SetCurrentValue(DraftColorProperty, color);
        }

        private void UpdateDraft()
        {
            var color = DraftColor;
            _draftBrush.Color = Color.FromRgb(color.R, color.G, color.B);
            if (!_settingHex)
            {
                _settingHex = true;
                try { HexBox.Text = AccentPalette.ToHex(color); }
                finally { _settingHex = false; }
            }
            _settingSelection = true;
            try { Swatches.SelectedItem = _appliedId == null ? null : _colors.FirstOrDefault(swatch => swatch.Color == _appliedBrush.Color); }
            finally { _settingSelection = false; }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool valid = AccentPalette.TryParseHex(HexBox.Text, out var color);
            HexError.Visibility = !valid && HexBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplyButton.IsEnabled = valid && (_appliedId == null || _appliedBrush.Color != color);
            SystemButton.IsEnabled = _appliedId != null || !valid || _appliedBrush.Color != color;
        }

        private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_ready || _settingHex) return;
            _settingHex = true;
            try
            {
                if (AccentPalette.TryParseHex(HexBox.Text, out var color)) SetCurrentValue(DraftColorProperty, color);
                UpdateButtons();
            }
            finally { _settingHex = false; }
        }

        private void HexBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            ApplyCustomColor();
            e.Handled = true;
        }

        private void Swatches_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_ready && !_settingSelection && Swatches.SelectedItem is Swatch swatch)
                ApplyColor(AccentPalette.ToHex(swatch.Color));
        }

        private void Apply_Click(object sender, RoutedEventArgs e) => ApplyCustomColor();
        private void UseSystem_Click(object sender, RoutedEventArgs e) => ApplyColor(null);

        private void ApplyCustomColor()
        {
            if (AccentPalette.TryParseHex(HexBox.Text, out var color)) ApplyColor(AccentPalette.ToHex(color));
        }

        private void ApplyColor(string id)
        {
            bool changed = _appliedId != id;
            _appliedId = id;
            UpdateApplied();
            SetDraft(_appliedBrush.Color);
            if (changed) AccentChanged?.Invoke(id);
        }

        private sealed class Swatch
        {
            internal Swatch(string name, Color color)
            {
                Color = color;
                Label = $"{name}  {AccentPalette.ToHex(color)}";
                Brush = new SolidColorBrush(color);
                Brush.Freeze();
            }

            public Color Color { get; }
            public string Label { get; }
            public SolidColorBrush Brush { get; }
        }
    }
}
