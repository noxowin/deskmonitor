using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace deskmonitor
{
    public sealed class BatteryHistoryChart : FrameworkElement
    {
        private static readonly TimeSpan MaxGap = TimeSpan.FromHours(1);
        private BatteryPoint[] _points = Array.Empty<BatteryPoint>();
        private DateTime _from;
        private DateTime _to;

        internal void SetHistory(IEnumerable<BatteryPoint> points, DateTime to, TimeSpan duration)
        {
            _from = to - duration;
            _to = to;
            _points = points.Where(point => point.Utc >= _from && point.Utc <= to).ToArray();
            InvalidateVisual();
        }

        private Point Position(BatteryPoint point) => new Point(
            4 + Math.Max(0, ActualWidth - 8) * ((point.Utc - _from).TotalSeconds / (_to - _from).TotalSeconds),
            4 + Math.Max(0, ActualHeight - 8) * (1 - point.Percent / 100.0));

        internal int FindPoint(Point cursor)
        {
            double best = 10;
            int index = -1;
            for (int i = 0; i < _points.Length; i++)
            {
                double distance = Math.Abs(Position(_points[i]).X - cursor.X);
                if (distance <= best) { best = distance; index = i; }
            }
            return index;
        }

        internal string FormatPoint(int index) => index >= 0 && index < _points.Length
            ? $"{_points[index].Utc.ToLocalTime():M/d HH:mm} · {_points[index].Percent}%"
            : "";

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth, height = ActualHeight;
            if (width < 8 || height < 8) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
            var grid = new Pen(new SolidColorBrush(ChartPalette.Grid), 1);
            for (int i = 0; i <= 2; i++)
            {
                double y = 4 + (height - 8) * i / 2.0;
                dc.DrawLine(grid, new Point(4, y), new Point(width - 4, y));
            }

            var accent = new SolidColorBrush(ChartPalette.Accent);
            var line = new Pen(accent, 1.5);
            for (int i = 0; i < _points.Length; i++)
            {
                Point point = Position(_points[i]);
                bool continued = i > 0 && _points[i].Utc - _points[i - 1].Utc <= MaxGap;
                if (continued) dc.DrawLine(line, Position(_points[i - 1]), point);
                if (i == _points.Length - 1 || (!continued && _points[i + 1].Utc - _points[i].Utc > MaxGap))
                    dc.DrawEllipse(accent, null, point, 3, 3);
            }
        }
    }
}
