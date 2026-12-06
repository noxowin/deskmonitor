using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace deskmonitor
{
    internal sealed class BatteryNotices
    {
        private readonly Popup _popup;
        private readonly TextBlock _message;
        private readonly DispatcherTimer _timer;

        public BatteryNotices()
        {
            _message = new TextBlock { TextWrapping = TextWrapping.Wrap };
            _message.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var card = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Width = 320,
                BorderThickness = new Thickness(1), Child = _message };
            card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);
            _popup = new Popup { Child = card, AllowsTransparency = true, IsHitTestVisible = false, Placement = PlacementMode.AbsolutePoint };
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _timer.Tick += (_, _) => { _timer.Stop(); _popup.IsOpen = false; };
        }

        public void Show(IReadOnlyList<string> notices)
        {
            _message.Text = string.Join(Environment.NewLine, notices.Take(3))
                + (notices.Count > 3 ? $"\n另有 {notices.Count - 3} 条电量提醒" : "");
            var work = SystemParameters.WorkArea;
            _popup.HorizontalOffset = Math.Max(work.Left, work.Right - 336);
            _popup.VerticalOffset = Math.Max(work.Top, work.Bottom - 132);
            _popup.IsOpen = true;
            _timer.Stop();
            _timer.Start();
        }
    }
}
