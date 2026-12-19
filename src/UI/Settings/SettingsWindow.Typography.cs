using System;
using System.Linq;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        // Only the picker uses the localized family name. DirectWrite and YAML keep the source name.
        private sealed class FontChoice
        {
            private static readonly XmlLanguage Chinese = XmlLanguage.GetLanguage("zh-CN");
            private static readonly XmlLanguage Simplified = XmlLanguage.GetLanguage("zh-Hans");

            public string Name { get; }
            public string DisplayName { get; }
            public FontFamily Face { get; }
            public string FullName => DisplayName == Name ? Name : $"{DisplayName} ({Name})";

            public FontChoice(string name, FontFamily face)
            {
                Name = DisplayName = name;
                Face = face;
                if (face.Source != name) return;
                var names = face.FamilyNames;
                if (names.TryGetValue(Chinese, out var local) || names.TryGetValue(Simplified, out local))
                    DisplayName = local;
            }
        }

        private void ConfigureTypography()
        {
            // Delay font enumeration until the picker is used.
            ModuleFont.DropDownOpened += (_, __) =>
            {
                if (ModuleFont.ItemsSource != null) return;
                var current = (ModuleFont.SelectedItem as FontChoice)?.Name ?? "Segoe UI";
                _loadingModule = true;
                try
                {
                    var fonts = Fonts.SystemFontFamilies.Select(font => new FontChoice(font.Source, font))
                        .GroupBy(font => font.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.First()).OrderBy(font => font.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                    ModuleFont.Items.Clear();
                    ModuleFont.ItemsSource = fonts;
                    SelectFont(current);
                }
                finally { _loadingModule = false; }
            };
            ModuleFont.DropDownClosed += (_, __) =>
            {
                if (_fontPreview == null) return;
                _fontPreview = null;
                PublishDraftPreview();
            };
            ModuleFont.SelectionChanged += (_, __) => StoreTypography();
            MeterMode.SelectionChanged += (_, __) => StoreTypography();
            ReadingSize.ValueChanged += (_, __) => StoreTypography();
            CaptionSize.ValueChanged += (_, __) => StoreTypography();
            MarkSize.ValueChanged += (_, __) => StoreTypography(iconChanged: true);
            ResetFont.Click += (_, __) =>
            {
                _loadingModule = true;
                try
                {
                    SelectFont("Segoe UI");
                    ReadingSize.Value = CaptionSize.Value = 13;
                    MarkSize.Value = ModuleStyle.DefaultFor(EditedSlot).IconSize;
                }
                finally { _loadingModule = false; }
                StoreTypography(resetIcon: true);
            };
        }

        private void PreviewFont_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_closed || _loadingModule || !ModuleFont.IsDropDownOpen || _draft == null || EditedSlot < 0 ||
                !(sender is FrameworkElement row) || !(row.DataContext is FontChoice font)) return;
            _fontPreview = _draft.PreviewFont(EditedSlot, font.Name, _keyFor);
            PublishDraftPreview();
        }

        private void SelectFont(string name)
        {
            var choice = ModuleFont.Items.Cast<FontChoice>().FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(item.Name, name));
            if (choice == null)
            {
                // Before the first dropdown, resolve only the selected font. Once
                // enumerated, keep missing names selectable without loading font URLs.
                var face = name.IndexOfAny(new[] { ':', '/', '\\', '#' }) >= 0 ? SystemFonts.MessageFontFamily : new FontFamily(name);
                choice = new FontChoice(name, face);
                if (ModuleFont.ItemsSource == null) ModuleFont.Items.Add(choice);
                else
                {
                    var fonts = ModuleFont.Items.Cast<FontChoice>().ToList();
                    fonts.Add(choice);
                    ModuleFont.ItemsSource = fonts;
                }
            }
            ModuleFont.SelectedItem = choice;
        }

        private void LoadTypography(int slot, ModulePreference preference)
        {
            var style = new ModuleStyle(preference, slot >= TaskbarWindow.FirstPluginSlot);
            SelectFont(style.Font);
            ReadingSize.Value = style.ReadingSize;
            CaptionSize.Value = style.CaptionSize;
            MarkSize.Maximum = slot >= TaskbarWindow.FirstPluginSlot ? ModuleStyle.PluginIconMaximum : 28;
            MarkSize.Value = style.IconSize;
            MeterCard.Description = slot == 3 ? "进度环表示 GPU 使用率。" : null;
            MeterMode.SelectedIndex = style.Meter == "Ring" ? 1 : style.Meter == "RingValue" ? 2 : 0;
        }

        private void UpdateEditorOptions()
        {
            int slot = EditedSlot;
            if (slot < 0 || _keyFor == null) return;
            var option = ReadModule(slot);
            bool plugin = slot >= 5;
            GpuOptions.Visibility = slot == 3 ? Visibility.Visible : Visibility.Collapsed;
            GpuTemperatureCard.Visibility = GpuContentCombo.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (slot == 3) LoadPlacement(slot);
            bool tempOnly = slot == 3 && GpuContentCombo.SelectedIndex == 1;
            bool ring = slot < 4 && !tempOnly && MeterMode.SelectedIndex > 0;
            bool value = plugin ? option.PluginStyle is not ("Icon" or "ColorRing" or "SegmentedRing")
                : !ring || MeterMode.SelectedIndex == 2 || (slot == 3 && GpuContentCombo.SelectedIndex == 2);
            bool label = !plugin && !ring && _metricDisplay.Style(slot) != MetricLabelStyle.Icon
                && (option.Mark == null || (slot == 4 && option.DownloadMark == null));
            bool icon = plugin ? option.PluginStyle != "Value"
                : ring || !label || option.Mark != null || option.DownloadMark != null;
            if (!plugin && option.IconOnly == true) { value = label = false; icon = true; }
            RuleRow.IsEnabled = HeatRow.IsEnabled = option.IconOnly != true && option.PluginStyle != "Icon";
            MeterCard.Visibility = slot < 4 && option.IconOnly != true && !tempOnly ? Visibility.Visible : Visibility.Collapsed;
            ModuleLabelCard.Header = ring ? "在状态栏显示" : "标签样式";
            ModuleLabel.Visibility = ring ? Visibility.Collapsed : Visibility.Visible;
            bool custom = !plugin && !ring && _metricDisplay.Style(slot) == MetricLabelStyle.Custom;
            ModuleText.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            ModuleDownText.Visibility = custom && slot == 4 ? Visibility.Visible : Visibility.Collapsed;
            ValueSizing.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            LabelSizing.Visibility = label ? Visibility.Visible : Visibility.Collapsed;
            IconSizing.Visibility = icon ? Visibility.Visible : Visibility.Collapsed;
            ModuleFont.Visibility = value || label ? Visibility.Visible : Visibility.Collapsed;
            TypographyCard.Header = value || label ? "字体与大小" : "图标尺寸";
            CustomMarkCard.Visibility = plugin && !icon ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StoreTypography(bool iconChanged = false, bool resetIcon = false)
        {
            if (_loadingModule || EditedSlot < 0) return;
            var p = ReadModule(EditedSlot);
            string font = (ModuleFont.SelectedItem as FontChoice)?.Name;
            p.Font = font == "Segoe UI" ? null : font;
            p.ReadingSize = ReadingSize.Value == 13 ? null : (int?)ReadingSize.Value;
            p.CaptionSize = CaptionSize.Value == 13 ? null : (int?)CaptionSize.Value;
            if (resetIcon) p.IconSize = null;
            else if (iconChanged)
                p.IconSize = MarkSize.Value == ModuleStyle.DefaultFor(EditedSlot).IconSize ? null : (int?)MarkSize.Value;
            p.Meter = EditedSlot >= 4 ? null : MeterMode.SelectedIndex switch { 1 => "Ring", 2 => "RingValue", _ => null };
            StoreModule(EditedSlot, p);
        }
    }
}
