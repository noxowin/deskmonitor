using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        private BarDraft _baseline, _draft, _fontPreview;
        private bool _dirty, _restoring;
        private int _pressedSlot = -1, _dropSlot = -1;
        private Point _pressPoint;
        private bool _dropAfter;
        private (int Slot, Rect Rect)[] _dragCells;
        private TranslateTransform _dragOffset;
        private string _previousPreviewStatus;

        private BarDraft MakeDraft() => new BarDraft(_metricDisplay, _modules, CurrentItemOrder(), _keyFor,
            CompactSwitch.IsOn, ShowSeparatorsSwitch.IsOn, new GpuBarOptions(
                (GpuTaskbarContent)GpuContentCombo.SelectedIndex, PickedGpuTempIndex(), GpuTempUnitCombo.SelectedIndex == 1), _columns) { Profiles = _profiles };

        private void RefreshDraft()
        {
            if (_closed || _restoring || _baseline == null) return;
            if (ModulePreview.IsMouseCaptured) ModulePreview.ReleaseMouseCapture();
            _fontPreview = null;
            var next = MakeDraft();
            _history.Record(_draft, next, _sliderGesture);
            _draft = next;
            UndoStep.IsEnabled = _history.CanUndo;
            RedoStep.IsEnabled = _history.CanRedo;
            _dirty = !_draft.SameAs(_baseline);
            ApplyDraft.IsEnabled = DiscardDraft.IsEnabled = _dirty;
            if (EditedSlot >= 0 && _frame != null && !_frame.Items.Any(r => r.Slot == EditedSlot)) ColumnCard.IsEnabled = false;
            DraftStatus.Text = _dirty ? "尚未应用" : "已与状态栏同步";
            PublishDraftPreview();
            if (!PreviewPage.IsVisible)
            {
                _frame = null;
                ModulePreview.Source = null;
                SelectionLayer.Children.Clear();
            }
        }

        private void PublishDraftPreview()
        {
            if (_closed || _draft == null) return;
            _previewManager.SetPreview(PreviewPage.IsVisible ? new PreviewRequest(_fontPreview ?? _draft, QueueFrame) { Stress = StressMode.IsChecked == true } : null);
        }

        private void ApplyDraft_Click(object sender, RoutedEventArgs e)
        {
            if (!_dirty) return;
            var pending = MakeDraft();
            if (!_applyBar(pending))
            {
                DraftStatus.Text = "未应用，请检查显示项或配置写入权限";
                return;
            }
            _baseline = pending;
            ResetHistory();
            RefreshMetricDisplay();
            RefreshDraft();
        }

        private void DiscardDraft_Click(object sender, RoutedEventArgs e)
        {
            ResetHistory();
            RestoreDraft(_baseline);
        }

        private void RestoreDraft(BarDraft value)
        {
            _restoring = true;
            try
            {
                _profiles = value.Profiles;
                UpdateProfiles();
                _modules = ModuleLayout.CopyPreferences(value.Options);
                _columns = ColumnPreference.Copy(value.Columns);
                _metricDisplay = value.Display;
                CompactSwitch.IsOn = value.Compact;
                ShowSeparatorsSwitch.IsOn = value.Separators;
                GpuContentCombo.SelectedIndex = (int)value.Gpu.Content;
                GpuTempUnitCombo.SelectedIndex = value.Gpu.Fahrenheit ? 1 : 0;
                GpuTempPickCombo.SelectedItem = GpuTempPickCombo.Items.Cast<ComboBoxItem>()
                    .FirstOrDefault(item => (int)item.Tag == value.Gpu.Index) ?? GpuTempPickCombo.Items.Cast<ComboBoxItem>().FirstOrDefault();
                PopulateItemOrder(value.Order);
                RefreshMetricDisplay();
            }
            finally { _restoring = false; }
            RefreshDraft();
        }

        // Use actual rendered hit cells. Each independent item has its own editor slot.
        // A GPU pair or several grouped plugin readings
        // still move as one module. Freeze the frame until the pointer is released.
        private IEnumerable<(int Slot, Rect Rect)> PreviewCells()
        {
            if (_frame == null || ModulePreview.ActualWidth <= 0 || ModulePreview.ActualHeight <= 0) yield break;
            double sx = ModulePreview.ActualWidth * _frame.Dpi / (96d * _frame.Width);
            double sy = ModulePreview.ActualHeight * _frame.Dpi / (96d * _frame.Height);
            foreach (var item in _frame.Items)
            {
                var r = item.Bounds;
                if (r.right <= r.left || r.bottom <= r.top) continue;
                yield return (item.Slot, new Rect(r.left * sx, r.top * sy, (r.right - r.left) * sx, (r.bottom - r.top) * sy));
            }
        }

        private int DropTarget(Point point)
        {
            // Snap over separators and allow the border padding as a drop area.
            var bounds = new Rect(PreviewSurface.RenderSize);
            if (_dragCells.Length == 0 || !bounds.Contains(ModulePreview.TranslatePoint(point, PreviewSurface))) return -1;
            if (!_frame.Vertical && point.X >= ModulePreview.ActualWidth - 3) return _dragCells.Last().Slot;
            if (!_frame.Vertical && point.X < 0) return _dragCells.First().Slot;
            int nearest = -1;
            double distance = double.MaxValue;
            foreach (var cell in _dragCells)
            {
                var r = cell.Rect;
                double dx = Math.Max(0, Math.Max(r.Left - point.X, point.X - r.Right));
                double dy = Math.Max(0, Math.Max(r.Top - point.Y, point.Y - r.Bottom));
                double d = dx * dx + dy * dy;
                if (d >= distance) continue;
                distance = d;
                nearest = cell.Slot;
                if (d == 0) break;
            }
            return nearest;
        }

        private bool DropAfter(int target, Point point)
        {
            if (target < 0) return false;
            if (!_frame.Vertical && point.X >= ModulePreview.ActualWidth - 3) return true;
            if (!_frame.Vertical && point.X < 0) return false;
            var cells = _dragCells.Where(c => c.Slot == target);
            var bounds = Rect.Union(cells.First().Rect, cells.Last().Rect);
            return _frame.Vertical || bounds.Height < ModulePreview.ActualHeight * 0.75
                ? point.Y >= bounds.Top + bounds.Height / 2
                : point.X >= bounds.Left + bounds.Width / 2;
        }

        private void PaintSelection()
        {
            if (SelectionLayer == null) return;
            SelectionLayer.Children.Clear();
            foreach (var group in PreviewCells().Where(c => c.Slot == EditedSlot || _selected.Contains(c.Slot) || c.Slot == _dropSlot).GroupBy(c => c.Slot))
            {
                var rectangles = new List<Rect>();
                foreach (var cell in group)
                {
                    int i = rectangles.FindIndex(r => Math.Abs(r.Left - cell.Rect.Left) < 0.1 &&
                        Math.Abs(r.Bottom - cell.Rect.Top) < 0.1);
                    if (i < 0) rectangles.Add(cell.Rect);
                    else rectangles[i] = Rect.Union(rectangles[i], cell.Rect);
                }
                foreach (var rect in rectangles)
                {
                    bool target = group.Key == _dropSlot && _dropSlot != EditedSlot;
                    Color color = target ? Color.FromRgb(244, 157, 47) :
                        _frame.Light ? Color.FromRgb(0, 94, 190) : Color.FromRgb(92, 196, 255);
                    var box = new Border
                    {
                        BorderBrush = new SolidColorBrush(color), BorderThickness = new Thickness(1.5),
                        Background = new SolidColorBrush(Color.FromArgb(28, color.R, color.G, color.B)),
                        CornerRadius = new CornerRadius(5), Width = rect.Width, Height = rect.Height
                    };
                    Canvas.SetLeft(box, rect.Left);
                    Canvas.SetTop(box, rect.Top);
                    SelectionLayer.Children.Add(box);
                }
            }
        }

        private void Preview_SizeChanged(object sender, SizeChangedEventArgs e) => PaintSelection();

        private void Preview_Press(object sender, MouseButtonEventArgs e)
        {
            if (_frame == null || ModulePreview.IsMouseCaptured) return;
            _pressPoint = e.GetPosition(ModulePreview);
            _dragCells = PreviewCells().ToArray();
            int slot = DropTarget(_pressPoint);
            int index = _itemOrderItems.FindIndex(item => item.Slot == slot);
            if (index < 0) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (slot != EditedSlot && !_selected.Add(slot)) _selected.Remove(slot);
                UpdateSelection();
                e.Handled = true;
                return;
            }
            _selected.Clear();
            UpdateSelection();
            if (!ModulePreview.CaptureMouse()) return;
            _pressedSlot = slot;
            _previousPreviewStatus = PreviewStatus.Text;
            ModulePicker.SelectedIndex = index;
            FollowModuleColumn(slot);
            e.Handled = true;
        }

        // Borrow the frozen preview image. Motion only translates the cropped
        // cells on the WPF thread, without requesting a layout or GPU readback.
        private void StartPreviewDrag()
        {
            _dragOffset = new TranslateTransform();
            var ghost = new Canvas { RenderTransform = _dragOffset, Opacity = 0.78, Width = ModulePreview.ActualWidth, Height = ModulePreview.ActualHeight };
            double w = ModulePreview.ActualWidth, h = ModulePreview.ActualHeight;
            foreach (var cell in _dragCells)
            {
                if (cell.Slot != _pressedSlot) continue;
                Rect r = cell.Rect;
                var image = new ImageBrush(ModulePreview.Source)
                {
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewbox = new Rect(r.Left / w, r.Top / h, r.Width / w, r.Height / h),
                    Stretch = Stretch.Fill
                };
                var part = new Border
                {
                    Width = r.Width, Height = r.Height, Background = PreviewSurface.Background,
                    Child = new Border { Background = image, BorderThickness = new Thickness(1),
                        BorderBrush = _frame.Light ? Brushes.RoyalBlue : Brushes.DeepSkyBlue }
                };
                Canvas.SetLeft(part, r.Left);
                Canvas.SetTop(part, r.Top);
                ghost.Children.Add(part);
            }
            DragLayer.Children.Add(ghost);
            ModulePreview.Cursor = Cursors.SizeAll;
            ToolTipService.SetIsEnabled(ModulePreview, false);
        }

        private void Preview_Move(object sender, MouseEventArgs e)
        {
            if (_pressedSlot < 0 || !ModulePreview.IsMouseCaptured) return;
            var point = e.GetPosition(ModulePreview);
            var delta = point - _pressPoint;
            if (_dragOffset == null)
            {
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                StartPreviewDrag();
            }
            _dragOffset.X = delta.X;
            _dragOffset.Y = delta.Y;
            int target = DropTarget(point);
            bool after = DropAfter(target, point);
            if (target == _dropSlot && after == _dropAfter) return;
            _dropAfter = after;
            _dropSlot = target;
            if (DragLayer.Children.Count > 1) DragLayer.Children.RemoveAt(1);
            PaintSelection();
            if (target < 0 || target == _pressedSlot)
            {
                PreviewStatus.Text = target < 0 ? "松开取消" : "拖到目标模块";
                return;
            }
            PreviewStatus.Text = $"移到{ItemOrderName(target)}{(after ? "之后" : "之前")}";
            var targets = _dragCells.Where(c => c.Slot == target);
            Rect edge = (after ? targets.Last() : targets.First()).Rect;
            if (!_frame.Vertical && ((after && target == _dragCells.Last().Slot) ||
                (!after && target == _dragCells.First().Slot)))
                edge = new Rect(edge.Left, 0, edge.Width, ModulePreview.ActualHeight);
            bool horizontal = _frame.Vertical || edge.Height < ModulePreview.ActualHeight * 0.75;
            var mark = new Border { Background = Brushes.DarkOrange, CornerRadius = new CornerRadius(2),
                Width = horizontal ? edge.Width : 3, Height = horizontal ? 3 : edge.Height };
            Canvas.SetLeft(mark, horizontal ? edge.Left : (after ? edge.Right : edge.Left) - 1.5);
            Canvas.SetTop(mark, horizontal ? (after ? edge.Bottom : edge.Top) - 1.5 : edge.Top);
            DragLayer.Children.Add(mark);
        }

        private void Preview_Release(object sender, MouseButtonEventArgs e)
        {
            if (!ModulePreview.IsMouseCaptured) return;
            int source = _pressedSlot;
            var point = e.GetPosition(ModulePreview);
            int target = _dragOffset == null ? -1 : DropTarget(point);
            bool after = DropAfter(target, point);
            ModulePreview.ReleaseMouseCapture();
            e.Handled = true;
            var moved = BarDraft.MoveTo(CurrentItemOrder(), source, target, after);
            if (moved == null) return;
            MigratePairs();
            PopulateItemOrder(moved);
            RefreshDraft();
        }

        private void Preview_Cancel(object sender, MouseEventArgs e)
        {
            _pressedSlot = _dropSlot = -1;
            _dragCells = null;
            _dragOffset = null;
            DragLayer.Children.Clear();
            ModulePreview.Cursor = Cursors.Hand;
            ToolTipService.SetIsEnabled(ModulePreview, true);
            PreviewStatus.Text = _previousPreviewStatus;
            PaintSelection();
        }
    }
}
