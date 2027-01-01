using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadBlockRecord = ACadSharp.Tables.BlockRecord;
using CadColor = ACadSharp.Color;
using CadPoint = ACadSharp.Entities.Point;
using CadViewportEntity = ACadSharp.Entities.Viewport;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace DwgViewer;

public readonly record struct MeasurementResult(
    double DeltaX,
    double DeltaY,
    double Distance,
    double AngleDeg,
    bool IsFinal);

public sealed class CadLayoutInfo
{
    public string Name { get; init; } = "Model";
    public bool IsModelSpace { get; init; }
    public CadBlockRecord Block { get; init; } = null!;
    public int TabOrder { get; init; }
    public double PaperWidth { get; init; }
    public double PaperHeight { get; init; }

    public string DisplayName => IsModelSpace ? "Model" : Name;
}

public class CadViewport : FrameworkElement
{
    private enum VerticalAnchor
    {
        Baseline,
        Bottom,
        Middle,
        Top
    }

    private sealed class Bounds
    {
        public double MinX = double.PositiveInfinity;
        public double MinY = double.PositiveInfinity;
        public double MaxX = double.NegativeInfinity;
        public double MaxY = double.NegativeInfinity;

        public bool IsEmpty => double.IsInfinity(MinX) || double.IsInfinity(MaxX);

        public void Add(WpfPoint p)
        {
            if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y))
                return;
            if (p.X < MinX) MinX = p.X;
            if (p.X > MaxX) MaxX = p.X;
            if (p.Y < MinY) MinY = p.Y;
            if (p.Y > MaxY) MaxY = p.Y;
        }
    }

    private readonly record struct SnapCandidate(WpfPoint WorldPoint, string Layer);
    private readonly record struct PenKey(uint ColorRgb, int ThicknessTenth, string LineTypeName, int ScaleBucket);

    private CadDocument? _document;
    private readonly List<CadLayoutInfo> _layouts = new();
    private CadLayoutInfo? _activeLayout;
    private double _docLineTypeScale = 1.0;

    private readonly HashSet<string> _hiddenLayers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<PenKey, Pen> _penCache = new();
    private readonly Dictionary<uint, Brush> _solidBrushCache = new();
    private readonly Dictionary<uint, Brush> _hatchBrushCache = new();
    private readonly List<SnapCandidate> _snapPoints = new();

    private double _panX;
    private double _panY;
    private double _zoom = 1.0;

    private bool _isPanning;
    private bool _isRightPanning;
    private bool _rightDragged;
    private WpfPoint _rightDownPos;
    private WpfPoint _lastMousePos;
    private bool _darkBackground = true;
    private bool _showLineweights = true;
    private bool _showLinetypes = true;
    private bool _pendingZoomExtents;

    private bool _measureMode;
    private bool _snapEnabled = true;
    private WpfPoint? _measureStart;
    private WpfPoint? _measureEnd;
    private WpfPoint? _measurePreview;
    private WpfPoint? _snappedWorldPoint;

    public event Action<double, double, double>? CursorMoved;
    public event Action<MeasurementResult?>? MeasurementChanged;

    public IReadOnlyList<CadLayoutInfo> Layouts => _layouts;
    public CadLayoutInfo? ActiveLayout => _activeLayout;
    public bool HasMeasurement => _measureStart.HasValue;

    public bool DarkBackground
    {
        get => _darkBackground;
        set
        {
            _darkBackground = value;
            ClearRenderCaches();
            InvalidateVisual();
        }
    }

    public bool ShowLineweights
    {
        get => _showLineweights;
        set
        {
            if (_showLineweights == value) return;
            _showLineweights = value;
            _penCache.Clear();
            InvalidateVisual();
        }
    }

    public bool ShowLinetypes
    {
        get => _showLinetypes;
        set
        {
            if (_showLinetypes == value) return;
            _showLinetypes = value;
            _penCache.Clear();
            InvalidateVisual();
        }
    }

    public bool MeasureMode
    {
        get => _measureMode;
        set
        {
            _measureMode = value;
            if (!value)
            {
                _snappedWorldPoint = null;
                if (_measureStart.HasValue && !_measureEnd.HasValue)
                {
                    _measureStart = null;
                    _measurePreview = null;
                    MeasurementChanged?.Invoke(null);
                }
            }
            Cursor = value ? Cursors.Cross : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    public bool SnapEnabled
    {
        get => _snapEnabled;
        set
        {
            _snapEnabled = value;
            if (!value)
                _snappedWorldPoint = null;
            InvalidateVisual();
        }
    }

    public CadViewport()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) =>
        {
            if (_pendingZoomExtents && ActualWidth > 0 && ActualHeight > 0)
            {
                _pendingZoomExtents = false;
                ZoomExtents();
            }
        };
    }

    private void ClearRenderCaches()
    {
        _penCache.Clear();
        _solidBrushCache.Clear();
        _hatchBrushCache.Clear();
    }

    public void LoadDocument(CadDocument? document)
    {
        _document = document;
        _layouts.Clear();
        _activeLayout = null;
        _hiddenLayers.Clear();
        ClearRenderCaches();
        _snapPoints.Clear();
        ClearMeasurement();

        if (_document != null)
        {
            _docLineTypeScale = GetDoubleProp(_document.Header, 1.0, "LineTypeScale", "LtScale");
            if (_docLineTypeScale <= 1e-6)
                _docLineTypeScale = 1.0;

            foreach (var layer in _document.Layers)
            {
                bool isFrozen = ((int)layer.Flags & 1) != 0;
                if (!layer.IsOn || isFrozen)
                    _hiddenLayers.Add(layer.Name);
            }

            DiscoverLayouts(_document);

            var initial = _layouts.FirstOrDefault(l => l.IsModelSpace && l.Block.Entities.Count > 0)
                          ?? _layouts.FirstOrDefault(l => !l.IsModelSpace && l.Block.Entities.Count > 0)
                          ?? _layouts.FirstOrDefault();

            if (initial != null)
                SetActiveLayout(initial, triggerRender: false);
        }

        if (ActualWidth > 0 && ActualHeight > 0)
            ZoomExtents();
        else
            _pendingZoomExtents = true;

        InvalidateVisual();
    }

    private void DiscoverLayouts(CadDocument doc)
    {
        var seenBlocks = new HashSet<CadBlockRecord>();

        if (GetPropValue(doc, "Layouts") is IEnumerable layoutsObj)
        {
            foreach (var layoutObj in layoutsObj)
            {
                if (layoutObj == null) continue;
                var block = GetPropValue(layoutObj, "AssociatedBlock", "Block", "BlockRecord") as CadBlockRecord;
                if (block == null || !seenBlocks.Add(block))
                    continue;

                string name = GetStringProp(layoutObj, block.Name, "Name");
                bool isModel = string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase)
                               || string.Equals(block.Name, "*Model_Space", StringComparison.OrdinalIgnoreCase);

                int tabOrder = GetIntProp(layoutObj, isModel ? 0 : 100, "TabOrder");
                double paperW = GetDoubleProp(layoutObj, 0.0, "PaperWidth");
                double paperH = GetDoubleProp(layoutObj, 0.0, "PaperHeight");

                int plotRot = GetIntProp(layoutObj, 0, "PlotRotation");
                if ((plotRot == 1 || plotRot == 3) && paperW > 0 && paperH > 0)
                    (paperW, paperH) = (paperH, paperW);

                _layouts.Add(new CadLayoutInfo
                {
                    Name = isModel ? "Model" : name,
                    IsModelSpace = isModel,
                    Block = block,
                    TabOrder = isModel ? int.MinValue : tabOrder,
                    PaperWidth = paperW,
                    PaperHeight = paperH
                });
            }
        }

        if (!_layouts.Any(l => l.IsModelSpace))
        {
            var modelBlock = GetPropValue(doc, "ModelSpace") as CadBlockRecord
                             ?? doc.BlockRecords.FirstOrDefault(b => string.Equals(b.Name, "*Model_Space", StringComparison.OrdinalIgnoreCase));
            if (modelBlock != null)
            {
                seenBlocks.Add(modelBlock);
                _layouts.Add(new CadLayoutInfo
                {
                    Name = "Model",
                    IsModelSpace = true,
                    Block = modelBlock,
                    TabOrder = int.MinValue
                });
            }
        }

        int fallbackOrder = 1000;
        foreach (var br in doc.BlockRecords)
        {
            if (seenBlocks.Contains(br)) continue;
            if (br.Name.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase))
            {
                seenBlocks.Add(br);
                string suffix = br.Name.Length > 12 ? br.Name.Substring(12) : "";
                _layouts.Add(new CadLayoutInfo
                {
                    Name = string.IsNullOrEmpty(suffix) ? "Layout1" : $"Layout {suffix}",
                    IsModelSpace = false,
                    Block = br,
                    TabOrder = fallbackOrder++
                });
            }
        }

        _layouts.Sort((a, b) =>
        {
            int cmp = a.TabOrder.CompareTo(b.TabOrder);
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    public void SetActiveLayout(CadLayoutInfo layout) => SetActiveLayout(layout, triggerRender: true);

    private void SetActiveLayout(CadLayoutInfo layout, bool triggerRender)
    {
        _activeLayout = layout;
        _penCache.Clear();
        _snapPoints.Clear();
        ClearMeasurement();

        foreach (var entity in layout.Block.Entities)
            CollectSnapPoints(entity, Matrix.Identity, 0);

        if (triggerRender)
        {
            if (ActualWidth > 0 && ActualHeight > 0)
                ZoomExtents();
            else
                _pendingZoomExtents = true;

            InvalidateVisual();
        }
    }

    public void ClearMeasurement()
    {
        _measureStart = null;
        _measureEnd = null;
        _measurePreview = null;
        MeasurementChanged?.Invoke(null);
        InvalidateVisual();
    }

    public void SetLayerVisibility(string layerName, bool isVisible)
    {
        if (isVisible)
            _hiddenLayers.Remove(layerName);
        else
            _hiddenLayers.Add(layerName);

        InvalidateVisual();
    }

    public void ZoomExtents()
    {
        if (_activeLayout == null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var bounds = new Bounds();

        if (!_activeLayout.IsModelSpace && _activeLayout.PaperWidth > 1e-3 && _activeLayout.PaperHeight > 1e-3)
        {
            bounds.Add(new WpfPoint(0, 0));
            bounds.Add(new WpfPoint(_activeLayout.PaperWidth, _activeLayout.PaperHeight));
        }

        foreach (var entity in _activeLayout.Block.Entities)
            ExpandBounds(entity, Matrix.Identity, bounds, 0);

        if (bounds.IsEmpty)
        {
            _panX = 0;
            _panY = 0;
            _zoom = 1.0;
        }
        else
        {
            double width = Math.Max(bounds.MaxX - bounds.MinX, 1e-6);
            double height = Math.Max(bounds.MaxY - bounds.MinY, 1e-6);
            _panX = (bounds.MinX + bounds.MaxX) / 2.0;
            _panY = (bounds.MinY + bounds.MaxY) / 2.0;
            _zoom = Math.Min(ActualWidth / width, ActualHeight / height) * 0.9;
        }

        InvalidateVisual();
        CursorMoved?.Invoke(_panX, _panY, _zoom);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var mouse = e.GetPosition(this);
        var worldBefore = ScreenToWorld(mouse);

        double factor = e.Delta > 0 ? 1.2 : 1.0 / 1.2;
        _zoom = Math.Clamp(_zoom * factor, 1e-6, 1e7);

        var worldAfter = ScreenToWorld(mouse);
        _panX += worldBefore.X - worldAfter.X;
        _panY += worldBefore.Y - worldAfter.Y;

        InvalidateVisual();
        CursorMoved?.Invoke(worldBefore.X, worldBefore.Y, _zoom);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        var pos = e.GetPosition(this);

        if (e.ChangedButton == MouseButton.Middle)
        {
            if (e.ClickCount == 2)
            {
                ZoomExtents();
                return;
            }
            _isPanning = true;
            _lastMousePos = pos;
            CaptureMouse();
            Cursor = Cursors.Hand;
            return;
        }

        if (_measureMode)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                var wp = GetEffectiveWorldPoint(pos);
                if (!_measureStart.HasValue || _measureEnd.HasValue)
                {
                    _measureStart = wp;
                    _measureEnd = null;
                    _measurePreview = wp;
                    EmitMeasurement(isFinal: false);
                }
                else
                {
                    _measureEnd = wp;
                    _measurePreview = wp;
                    EmitMeasurement(isFinal: true);
                }
                InvalidateVisual();
            }
            else if (e.ChangedButton == MouseButton.Right)
            {
                _isRightPanning = true;
                _rightDragged = false;
                _rightDownPos = pos;
                _lastMousePos = pos;
                CaptureMouse();
            }
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            if (e.ClickCount == 2)
            {
                ZoomExtents();
                return;
            }
            _isPanning = true;
            _lastMousePos = pos;
            CaptureMouse();
            Cursor = Cursors.Hand;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        if (_isRightPanning)
        {
            if (!_rightDragged && (pos - _rightDownPos).Length > 4.0)
            {
                _rightDragged = true;
                Cursor = Cursors.Hand;
            }

            if (_rightDragged)
            {
                var delta = pos - _lastMousePos;
                _panX -= delta.X / _zoom;
                _panY += delta.Y / _zoom;
                _lastMousePos = pos;
                InvalidateVisual();
            }
        }
        else if (_isPanning)
        {
            var delta = pos - _lastMousePos;
            _panX -= delta.X / _zoom;
            _panY += delta.Y / _zoom;
            _lastMousePos = pos;
            InvalidateVisual();
        }

        if (_measureMode && !_isPanning && !_rightDragged)
        {
            _snappedWorldPoint = _snapEnabled ? FindSnapPoint(pos) : null;
            var effective = GetEffectiveWorldPoint(pos);

            if (_measureStart.HasValue && !_measureEnd.HasValue)
            {
                _measurePreview = effective;
                EmitMeasurement(isFinal: false);
            }

            InvalidateVisual();
            CursorMoved?.Invoke(effective.X, effective.Y, _zoom);
            return;
        }

        var world = ScreenToWorld(pos);
        CursorMoved?.Invoke(world.X, world.Y, _zoom);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);

        if (_isRightPanning && e.ChangedButton == MouseButton.Right)
        {
            bool wasDrag = _rightDragged;
            _isRightPanning = false;
            _rightDragged = false;
            ReleaseMouseCapture();
            Cursor = _measureMode ? Cursors.Cross : Cursors.Arrow;

            if (!wasDrag)
                ClearMeasurement();
            return;
        }

        if (_isPanning && (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Middle))
        {
            _isPanning = false;
            ReleaseMouseCapture();
            Cursor = _measureMode ? Cursors.Cross : Cursors.Arrow;
        }
    }

    private WpfPoint GetEffectiveWorldPoint(WpfPoint screenPos)
    {
        if (_snapEnabled && _snappedWorldPoint.HasValue)
            return _snappedWorldPoint.Value;
        return ScreenToWorld(screenPos);
    }

    private void EmitMeasurement(bool isFinal)
    {
        if (!_measureStart.HasValue)
        {
            MeasurementChanged?.Invoke(null);
            return;
        }

        var p2 = _measureEnd ?? _measurePreview;
        if (!p2.HasValue)
        {
            MeasurementChanged?.Invoke(null);
            return;
        }

        double dx = p2.Value.X - _measureStart.Value.X;
        double dy = p2.Value.Y - _measureStart.Value.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;

        MeasurementChanged?.Invoke(new MeasurementResult(dx, dy, dist, angle, isFinal));
    }

    private WpfPoint? FindSnapPoint(WpfPoint mouseScreen)
    {
        if (_snapPoints.Count == 0)
            return null;

        const double snapRadiusPx = 12.0;
        double bestDistSq = snapRadiusPx * snapRadiusPx;
        WpfPoint? best = null;

        double halfW = ActualWidth / 2.0;
        double halfH = ActualHeight / 2.0;
        bool hasHidden = _hiddenLayers.Count > 0;

        for (int i = 0; i < _snapPoints.Count; i++)
        {
            var c = _snapPoints[i];
            if (hasHidden && _hiddenLayers.Contains(c.Layer))
                continue;

            double sx = (c.WorldPoint.X - _panX) * _zoom + halfW;
            double sy = -(c.WorldPoint.Y - _panY) * _zoom + halfH;
            double dx = sx - mouseScreen.X;
            double dy = sy - mouseScreen.Y;
            double distSq = dx * dx + dy * dy;

            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = c.WorldPoint;
            }
        }

        return best;
    }

    private void CollectSnapPoints(Entity entity, Matrix transform, int depth)
    {
        if (depth > 10 || entity.IsInvisible || _snapPoints.Count >= 250000)
            return;

        string layer = entity.Layer?.Name ?? "0";
        void Add(double x, double y)
        {
            if (_snapPoints.Count < 250000)
                _snapPoints.Add(new SnapCandidate(transform.Transform(new WpfPoint(x, y)), layer));
        }

        switch (entity)
        {
            case Line l:
                Add(l.StartPoint.X, l.StartPoint.Y);
                Add(l.EndPoint.X, l.EndPoint.Y);
                break;

            case Arc a:
                Add(a.Center.X, a.Center.Y);
                Add(a.Center.X + a.Radius * Math.Cos(a.StartAngle), a.Center.Y + a.Radius * Math.Sin(a.StartAngle));
                Add(a.Center.X + a.Radius * Math.Cos(a.EndAngle), a.Center.Y + a.Radius * Math.Sin(a.EndAngle));
                break;

            case Circle c:
                Add(c.Center.X, c.Center.Y);
                Add(c.Center.X + c.Radius, c.Center.Y);
                Add(c.Center.X - c.Radius, c.Center.Y);
                Add(c.Center.X, c.Center.Y + c.Radius);
                Add(c.Center.X, c.Center.Y - c.Radius);
                break;

            case LwPolyline lw:
                foreach (var v in lw.Vertices) Add(v.Location.X, v.Location.Y);
                break;

            case Polyline2D p2:
                foreach (var v in p2.Vertices) Add(v.Location.X, v.Location.Y);
                break;

            case Polyline3D p3:
                foreach (var v in p3.Vertices) Add(v.Location.X, v.Location.Y);
                break;

            case Solid s:
                Add(s.FirstCorner.X, s.FirstCorner.Y);
                Add(s.SecondCorner.X, s.SecondCorner.Y);
                Add(s.ThirdCorner.X, s.ThirdCorner.Y);
                Add(s.FourthCorner.X, s.FourthCorner.Y);
                break;

            case CadPoint pt:
                Add(pt.Location.X, pt.Location.Y);
                break;

            case CadViewportEntity vp when _activeLayout != null && !_activeLayout.IsModelSpace && depth == 0:
                if (TryBuildViewportTransform(vp, out var vpMatrix, out var vpBoundsMin, out var vpBoundsMax))
                {
                    Add(vpBoundsMin.X, vpBoundsMin.Y);
                    Add(vpBoundsMax.X, vpBoundsMin.Y);
                    Add(vpBoundsMax.X, vpBoundsMax.Y);
                    Add(vpBoundsMin.X, vpBoundsMax.Y);

                    if (_document != null)
                    {
                        foreach (var child in _document.Entities)
                            CollectSnapPointsInViewport(child, vpMatrix, vpBoundsMin, vpBoundsMax, depth + 1);
                    }
                }
                break;

            case Insert ins when ins.Block != null:
                var local = Matrix.Identity;
                local.Scale(ins.XScale, ins.YScale);
                local.Rotate(ins.Rotation * 180.0 / Math.PI);
                local.Translate(ins.InsertPoint.X, ins.InsertPoint.Y);
                var combined = Matrix.Multiply(local, transform);
                foreach (var child in ins.Block.Entities)
                    CollectSnapPoints(child, combined, depth + 1);
                break;

            case Dimension dim when dim.Block != null:
                foreach (var child in dim.Block.Entities)
                    CollectSnapPoints(child, transform, depth + 1);
                break;
        }
    }

    private void CollectSnapPointsInViewport(Entity entity, Matrix transform, WpfPoint clipMin, WpfPoint clipMax, int depth)
    {
        if (depth > 8 || entity.IsInvisible || _snapPoints.Count >= 250000)
            return;

        string layer = entity.Layer?.Name ?? "0";
        void AddClipped(double x, double y)
        {
            if (_snapPoints.Count >= 250000) return;
            var p = transform.Transform(new WpfPoint(x, y));
            if (p.X >= clipMin.X && p.X <= clipMax.X && p.Y >= clipMin.Y && p.Y <= clipMax.Y)
                _snapPoints.Add(new SnapCandidate(p, layer));
        }

        switch (entity)
        {
            case Line l:
                AddClipped(l.StartPoint.X, l.StartPoint.Y);
                AddClipped(l.EndPoint.X, l.EndPoint.Y);
                break;
            case Arc a:
                AddClipped(a.Center.X, a.Center.Y);
                break;
            case Circle c:
                AddClipped(c.Center.X, c.Center.Y);
                break;
            case LwPolyline lw:
                foreach (var v in lw.Vertices) AddClipped(v.Location.X, v.Location.Y);
                break;
            case Polyline2D p2:
                foreach (var v in p2.Vertices) AddClipped(v.Location.X, v.Location.Y);
                break;
            case Insert ins when ins.Block != null:
                var local = Matrix.Identity;
                local.Scale(ins.XScale, ins.YScale);
                local.Rotate(ins.Rotation * 180.0 / Math.PI);
                local.Translate(ins.InsertPoint.X, ins.InsertPoint.Y);
                var combined = Matrix.Multiply(local, transform);
                foreach (var child in ins.Block.Entities)
                    CollectSnapPointsInViewport(child, combined, clipMin, clipMax, depth + 1);
                break;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        bool isPaper = _activeLayout != null && !_activeLayout.IsModelSpace;

        WpfColor canvasBg = isPaper
            ? (_darkBackground ? WpfColor.FromRgb(42, 42, 46) : WpfColor.FromRgb(215, 215, 220))
            : (_darkBackground ? WpfColor.FromRgb(30, 30, 30) : Colors.White);

        var bgBrush = new SolidColorBrush(canvasBg);
        bgBrush.Freeze();
        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (_activeLayout != null)
        {
            if (isPaper && _activeLayout.PaperWidth > 1e-3 && _activeLayout.PaperHeight > 1e-3)
                DrawPaperSheet(dc, _activeLayout.PaperWidth, _activeLayout.PaperHeight);

            foreach (var entity in _activeLayout.Block.Entities)
                DrawEntity(dc, entity, Matrix.Identity, null, null, null, null, dpi, 0);
        }

        DrawMeasurementOverlay(dc, dpi);
    }

    private void DrawPaperSheet(DrawingContext dc, double width, double height)
    {
        var pBottomLeft = WorldToScreen(0, 0, Matrix.Identity);
        var pTopRight = WorldToScreen(width, height, Matrix.Identity);

        var paperRect = new Rect(
            Math.Min(pBottomLeft.X, pTopRight.X),
            Math.Min(pBottomLeft.Y, pTopRight.Y),
            Math.Abs(pTopRight.X - pBottomLeft.X),
            Math.Abs(pBottomLeft.Y - pTopRight.Y));

        var shadowBrush = new SolidColorBrush(WpfColor.FromArgb(65, 0, 0, 0));
        shadowBrush.Freeze();
        dc.DrawRectangle(shadowBrush, null, new Rect(paperRect.X + 4, paperRect.Y + 4, paperRect.Width, paperRect.Height));

        var sheetBrush = _darkBackground
            ? new SolidColorBrush(WpfColor.FromRgb(24, 24, 24))
            : Brushes.White;
        if (sheetBrush.CanFreeze) sheetBrush.Freeze();

        var borderBrush = new SolidColorBrush(_darkBackground ? WpfColor.FromRgb(95, 95, 105) : WpfColor.FromRgb(140, 140, 150));
        borderBrush.Freeze();
        var borderPen = new Pen(borderBrush, 1.0);
        borderPen.Freeze();

        dc.DrawRectangle(sheetBrush, borderPen, paperRect);
    }

    private void DrawMeasurementOverlay(DrawingContext dc, double dpi)
    {
        if (_measureMode && _snappedWorldPoint.HasValue)
        {
            var snapScreen = WorldToScreen(_snappedWorldPoint.Value.X, _snappedWorldPoint.Value.Y, Matrix.Identity);
            var snapPen = new Pen(new SolidColorBrush(WpfColor.FromRgb(0, 230, 118)), 2.0);
            snapPen.Freeze();
            dc.DrawRectangle(null, snapPen, new Rect(snapScreen.X - 5, snapScreen.Y - 5, 10, 10));
        }

        if (!_measureStart.HasValue)
            return;

        var p1 = _measureStart.Value;
        var p2Opt = _measureEnd ?? _measurePreview;
        var s1 = WorldToScreen(p1.X, p1.Y, Matrix.Identity);

        var pointColor = _darkBackground ? WpfColor.FromRgb(255, 215, 64) : WpfColor.FromRgb(230, 81, 0);
        var pointBrush = new SolidColorBrush(pointColor);
        pointBrush.Freeze();
        dc.DrawEllipse(pointBrush, null, s1, 4, 4);

        if (!p2Opt.HasValue)
            return;

        var p2 = p2Opt.Value;
        var s2 = WorldToScreen(p2.X, p2.Y, Matrix.Identity);
        var sCorner = WorldToScreen(p2.X, p1.Y, Matrix.Identity);

        var xColor = _darkBackground ? WpfColor.FromRgb(255, 90, 90) : WpfColor.FromRgb(211, 47, 47);
        var yColor = _darkBackground ? WpfColor.FromRgb(90, 235, 130) : WpfColor.FromRgb(46, 125, 50);

        var xBrush = new SolidColorBrush(xColor);
        xBrush.Freeze();
        var yBrush = new SolidColorBrush(yColor);
        yBrush.Freeze();

        var xPen = new Pen(xBrush, 1.8);
        xPen.Freeze();
        var yPen = new Pen(yBrush, 1.8);
        yPen.Freeze();
        var dPen = new Pen(pointBrush, 1.5) { DashStyle = DashStyles.Dash };
        dPen.Freeze();

        dc.DrawLine(xPen, s1, sCorner);
        dc.DrawLine(yPen, sCorner, s2);
        dc.DrawLine(dPen, s1, s2);
        dc.DrawEllipse(pointBrush, null, s2, 4, 4);

        double dx = Math.Abs(p2.X - p1.X);
        double dy = Math.Abs(p2.Y - p1.Y);
        double dist = Math.Sqrt(dx * dx + dy * dy);

        if (Math.Abs(sCorner.X - s1.X) > 12)
        {
            double offsetY = s2.Y > s1.Y ? -18 : 18;
            DrawLabelBox(dc, $"ΔX: {dx:F2}", new WpfPoint((s1.X + sCorner.X) / 2.0, s1.Y + offsetY), xColor, dpi);
        }

        if (Math.Abs(s2.Y - sCorner.Y) > 12)
        {
            double offsetX = s2.X >= s1.X ? 46 : -46;
            DrawLabelBox(dc, $"ΔY: {dy:F2}", new WpfPoint(sCorner.X + offsetX, (sCorner.Y + s2.Y) / 2.0), yColor, dpi);
        }

        if ((s2 - s1).Length > 24)
        {
            DrawLabelBox(dc, $"D: {dist:F2}", new WpfPoint((s1.X + s2.X) / 2.0, (s1.Y + s2.Y) / 2.0), pointColor, dpi);
        }
    }

    private void DrawLabelBox(DrawingContext dc, string text, WpfPoint center, WpfColor accentColor, double dpi)
    {
        var textBrush = _darkBackground ? Brushes.White : Brushes.Black;
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            12.0,
            textBrush,
            dpi);

        double padX = 5.0;
        double padY = 2.5;
        double w = ft.Width + padX * 2;
        double h = ft.Height + padY * 2;
        var rect = new Rect(center.X - w / 2.0, center.Y - h / 2.0, w, h);

        var bgColor = _darkBackground
            ? WpfColor.FromArgb(220, 24, 24, 24)
            : WpfColor.FromArgb(235, 255, 255, 255);
        var bgBrush = new SolidColorBrush(bgColor);
        bgBrush.Freeze();

        var borderBrush = new SolidColorBrush(accentColor);
        borderBrush.Freeze();
        var borderPen = new Pen(borderBrush, 1.2);
        borderPen.Freeze();

        dc.DrawRoundedRectangle(bgBrush, borderPen, rect, 3, 3);
        dc.DrawText(ft, new WpfPoint(rect.X + padX, rect.Y + padY));
    }

    private void DrawEntity(
        DrawingContext dc,
        Entity entity,
        Matrix transform,
        CadColor? parentColor,
        int? parentLineWeight,
        object? parentLineType,
        HashSet<string>? vpFrozenLayers,
        double dpi,
        int depth)
    {
        if (depth > 10 || entity.IsInvisible)
            return;

        string layerName = entity.Layer?.Name ?? "0";
        if (_hiddenLayers.Contains(layerName))
            return;
        if (vpFrozenLayers != null && vpFrozenLayers.Contains(layerName))
            return;

        var resolvedColor = ResolveColor(entity, parentColor);
        int resolvedLw = ResolveLineWeight(entity, parentLineWeight);
        var resolvedLt = ResolveLineType(entity, parentLineType);

        double blockScale = Math.Sqrt(transform.M11 * transform.M11 + transform.M12 * transform.M12);
        if (blockScale < 1e-6) blockScale = 1.0;

        double entityLtScale = GetDoubleProp(entity, 1.0, "LineTypeScale");
        if (entityLtScale <= 1e-6) entityLtScale = 1.0;

        var pen = GetPen(resolvedColor, resolvedLw, resolvedLt, entityLtScale * blockScale);
        var solidBrush = GetSolidBrush(resolvedColor);

        switch (entity)
        {
            case Line line:
                dc.DrawLine(pen,
                    WorldToScreen(line.StartPoint.X, line.StartPoint.Y, transform),
                    WorldToScreen(line.EndPoint.X, line.EndPoint.Y, transform));
                break;

            case Arc arc:
                double sweep = arc.EndAngle - arc.StartAngle;
                if (sweep <= 0) sweep += Math.PI * 2;
                DrawSampledArc(dc, pen, arc.Center.X, arc.Center.Y, arc.Radius, arc.Radius, 0, arc.StartAngle, sweep, transform);
                break;

            case Circle circle:
                DrawSampledArc(dc, pen, circle.Center.X, circle.Center.Y, circle.Radius, circle.Radius, 0, 0, Math.PI * 2, transform);
                break;

            case Ellipse ellipse:
                try
                {
                    var verts = ellipse.PolygonalVertexes(48);
                    if (verts.Count >= 2)
                        DrawSimplePolyline(dc, pen, verts, p => (p.X, p.Y), false, transform);
                }
                catch { }
                break;

            case LwPolyline lwPoly when lwPoly.Vertices.Count >= 2:
                DrawLwPolyline(dc, pen, lwPoly, transform);
                break;

            case Polyline2D poly2D when poly2D.Vertices.Count >= 2:
                DrawSimplePolyline(dc, pen, poly2D.Vertices, v => (v.Location.X, v.Location.Y), poly2D.IsClosed, transform);
                break;

            case Polyline3D poly3D when poly3D.Vertices.Count >= 2:
                DrawSimplePolyline(dc, pen, poly3D.Vertices, v => (v.Location.X, v.Location.Y), poly3D.IsClosed, transform);
                break;

            case Spline spline:
                try
                {
                    var pts = spline.PolygonalVertexes(48);
                    if (pts.Count >= 2)
                        DrawSimplePolyline(dc, pen, pts, p => (p.X, p.Y), spline.IsClosed, transform);
                }
                catch
                {
                    var fallback = spline.FitPoints.Count >= 2 ? spline.FitPoints : spline.ControlPoints;
                    if (fallback.Count >= 2)
                        DrawSimplePolyline(dc, pen, fallback, p => (p.X, p.Y), spline.IsClosed, transform);
                }
                break;

            case Solid solid:
                DrawSolid(dc, solidBrush, solid, transform);
                break;

            case Hatch hatch:
                DrawHatch(dc, hatch, resolvedColor, solidBrush, transform);
                break;

            case CadPoint pt:
                if (!string.Equals(layerName, "Defpoints", StringComparison.OrdinalIgnoreCase))
                {
                    var sp = WorldToScreen(pt.Location.X, pt.Location.Y, transform);
                    dc.DrawRectangle(solidBrush, null, new Rect(sp.X - 0.5, sp.Y - 0.5, 1.0, 1.0));
                }
                break;

            case CadViewportEntity vp when _activeLayout != null && !_activeLayout.IsModelSpace && depth == 0:
                DrawPaperSpaceViewport(dc, vp, pen, layerName, dpi);
                break;

            case AttributeDefinition attDef:
                if (depth == 0 && ((int)attDef.Flags & 1) == 0)
                {
                    string display = !string.IsNullOrWhiteSpace(attDef.Value) ? attDef.Value : attDef.Tag;
                    if (!string.IsNullOrWhiteSpace(display))
                        DrawCadText(dc, attDef, CleanSpecialChars(display), solidBrush, transform, dpi);
                }
                break;

            case AttributeEntity attEnt:
                if (((int)attEnt.Flags & 1) == 0 && !string.IsNullOrWhiteSpace(attEnt.Value))
                    DrawCadText(dc, attEnt, CleanSpecialChars(attEnt.Value), solidBrush, transform, dpi);
                break;

            case TextEntity text when !string.IsNullOrWhiteSpace(text.Value):
                DrawCadText(dc, text, CleanSpecialChars(text.Value), solidBrush, transform, dpi);
                break;

            case MText mtext when !string.IsNullOrWhiteSpace(mtext.Value):
                DrawCadMText(dc, mtext, solidBrush, transform, dpi);
                break;

            case Insert insert when insert.Block != null:
                var local = Matrix.Identity;
                local.Scale(insert.XScale, insert.YScale);
                local.Rotate(insert.Rotation * 180.0 / Math.PI);
                local.Translate(insert.InsertPoint.X, insert.InsertPoint.Y);
                var combined = Matrix.Multiply(local, transform);

                foreach (var child in insert.Block.Entities)
                    DrawEntity(dc, child, combined, resolvedColor, resolvedLw, resolvedLt, vpFrozenLayers, dpi, depth + 1);

                foreach (var attr in insert.Attributes)
                    DrawEntity(dc, attr, transform, resolvedColor, resolvedLw, resolvedLt, vpFrozenLayers, dpi, depth + 1);
                break;

            case Dimension dim when dim.Block != null:
                foreach (var child in dim.Block.Entities)
                    DrawEntity(dc, child, transform, resolvedColor, resolvedLw, resolvedLt, vpFrozenLayers, dpi, depth + 1);
                break;
        }
    }

    private void DrawPaperSpaceViewport(DrawingContext dc, CadViewportEntity vp, Pen borderPen, string layerName, double dpi)
    {
        if (!TryBuildViewportTransform(vp, out var modelToPaper, out var minPaper, out var maxPaper))
            return;

        var sMin = WorldToScreen(minPaper.X, minPaper.Y, Matrix.Identity);
        var sMax = WorldToScreen(maxPaper.X, maxPaper.Y, Matrix.Identity);
        var clipRect = new Rect(
            Math.Min(sMin.X, sMax.X),
            Math.Min(sMin.Y, sMax.Y),
            Math.Abs(sMax.X - sMin.X),
            Math.Abs(sMax.Y - sMin.Y));

        if (clipRect.Width < 1.0 || clipRect.Height < 1.0)
            return;

        HashSet<string>? vpFrozen = null;
        if (GetPropValue(vp, "FrozenLayers") is IEnumerable frozenObj)
        {
            foreach (var item in frozenObj)
            {
                string? fn = item is Layer l ? l.Name : GetStringProp(item, "", "Name");
                if (!string.IsNullOrEmpty(fn))
                {
                    vpFrozen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    vpFrozen.Add(fn);
                }
            }
        }

        if (_document != null)
        {
            dc.PushClip(new RectangleGeometry(clipRect));
            foreach (var modelEntity in _document.Entities)
                DrawEntity(dc, modelEntity, modelToPaper, null, null, null, vpFrozen, dpi, depth: 1);
            dc.Pop();
        }

        if (!string.Equals(layerName, "Defpoints", StringComparison.OrdinalIgnoreCase))
            dc.DrawRectangle(null, borderPen, clipRect);
    }

    private static bool TryBuildViewportTransform(
        CadViewportEntity vp,
        out Matrix modelToPaper,
        out WpfPoint minPaper,
        out WpfPoint maxPaper)
    {
        modelToPaper = Matrix.Identity;
        minPaper = default;
        maxPaper = default;

        int id = GetIntProp(vp, -1, "Id", "Number");
        if (id == 1)
            return false;

        int status = GetIntProp(vp, 1, "Status");
        if (status <= 0)
            return false;

        double width = GetDoubleProp(vp, 0.0, "Width");
        double height = GetDoubleProp(vp, 0.0, "Height");
        double viewHeight = GetDoubleProp(vp, 0.0, "ViewHeight");
        if (width <= 1e-6 || height <= 1e-6 || viewHeight <= 1e-6)
            return false;

        var center = GetXYProp(vp, "Center");
        var viewCenter = GetXYProp(vp, "ViewCenter");
        var viewTarget = GetXYProp(vp, "ViewTarget");
        double twistAngle = GetDoubleProp(vp, 0.0, "TwistAngle");

        minPaper = new WpfPoint(center.X - width / 2.0, center.Y - height / 2.0);
        maxPaper = new WpfPoint(center.X + width / 2.0, center.Y + height / 2.0);

        double vpScale = height / viewHeight;
        double modelCenterX = viewTarget.X + viewCenter.X;
        double modelCenterY = viewTarget.Y + viewCenter.Y;

        var m = Matrix.Identity;
        m.Translate(-modelCenterX, -modelCenterY);
        if (Math.Abs(twistAngle) > 1e-6)
            m.Rotate(twistAngle * 180.0 / Math.PI);
        m.Scale(vpScale, vpScale);
        m.Translate(center.X, center.Y);

        modelToPaper = m;
        return true;
    }

    private void DrawCadText(DrawingContext dc, TextEntity text, string content, Brush brush, Matrix transform, double dpi)
    {
        int hAlign = (int)text.HorizontalAlignment;
        int vAlign = (int)text.VerticalAlignment;

        bool useAlignmentPoint = hAlign != 0 || vAlign != 0;
        double x = text.InsertPoint.X;
        double y = text.InsertPoint.Y;
        double rot = text.Rotation;

        if (hAlign == 3 || hAlign == 5)
        {
            double dx = text.AlignmentPoint.X - text.InsertPoint.X;
            double dy = text.AlignmentPoint.Y - text.InsertPoint.Y;
            if (dx * dx + dy * dy > 1e-8)
            {
                x = (text.InsertPoint.X + text.AlignmentPoint.X) / 2.0;
                y = (text.InsertPoint.Y + text.AlignmentPoint.Y) / 2.0;
                if (hAlign == 3)
                    rot = Math.Atan2(dy, dx);
            }
        }
        else if (useAlignmentPoint)
        {
            bool alignIsOrigin = Math.Abs(text.AlignmentPoint.X) < 1e-9 && Math.Abs(text.AlignmentPoint.Y) < 1e-9;
            bool insertIsOrigin = Math.Abs(text.InsertPoint.X) < 1e-9 && Math.Abs(text.InsertPoint.Y) < 1e-9;
            if (!alignIsOrigin || insertIsOrigin)
            {
                x = text.AlignmentPoint.X;
                y = text.AlignmentPoint.Y;
            }
        }

        var textAlign = hAlign switch
        {
            1 or 3 or 4 or 5 => TextAlignment.Center,
            2 => TextAlignment.Right,
            _ => TextAlignment.Left
        };

        var vAnchor = hAlign == 4
            ? VerticalAnchor.Middle
            : vAlign switch
            {
                1 => VerticalAnchor.Bottom,
                2 => VerticalAnchor.Middle,
                3 => VerticalAnchor.Top,
                _ => VerticalAnchor.Baseline
            };

        DrawText(dc, content, x, y, text.Height, brush, transform, dpi, textAlign, vAnchor, maxWidthWorld: 0, rotationRad: rot);
    }

    private void DrawCadMText(DrawingContext dc, MText mtext, Brush brush, Matrix transform, double dpi)
    {
        string clean = CleanMText(mtext.Value);
        if (string.IsNullOrWhiteSpace(clean))
            return;

        double mRot = (Math.Abs(mtext.AlignmentPoint.X) > 1e-6 || Math.Abs(mtext.AlignmentPoint.Y) > 1e-6)
            ? Math.Atan2(mtext.AlignmentPoint.Y, mtext.AlignmentPoint.X)
            : 0.0;

        int attach = (int)mtext.AttachmentPoint;
        var textAlign = attach switch
        {
            2 or 5 or 8 => TextAlignment.Center,
            3 or 6 or 9 => TextAlignment.Right,
            _ => TextAlignment.Left
        };

        var vAnchor = attach switch
        {
            4 or 5 or 6 => VerticalAnchor.Middle,
            7 or 8 or 9 => VerticalAnchor.Bottom,
            _ => VerticalAnchor.Top
        };

        DrawText(dc, clean, mtext.InsertPoint.X, mtext.InsertPoint.Y,
            mtext.Height, brush, transform, dpi, textAlign, vAnchor, maxWidthWorld: mtext.RectangleWidth, rotationRad: mRot);
    }

    private void DrawHatch(DrawingContext dc, Hatch hatch, CadColor cadColor, Brush solidBrush, Matrix transform)
    {
        if (hatch.Paths == null || hatch.Paths.Count == 0)
            return;

        var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
        bool hasAnyLoop = false;

        using (var ctx = geo.Open())
        {
            foreach (var path in hatch.Paths)
            {
                if (path.Edges == null || path.Edges.Count == 0)
                    continue;

                var loop = BuildHatchPathPoints(path);
                if (loop.Count < 3)
                    continue;

                ctx.BeginFigure(WorldToScreen(loop[0].X, loop[0].Y, transform), isFilled: true, isClosed: true);
                for (int i = 1; i < loop.Count; i++)
                    ctx.LineTo(WorldToScreen(loop[i].X, loop[i].Y, transform), isStroked: false, isSmoothJoin: false);
                hasAnyLoop = true;
            }
        }

        if (!hasAnyLoop)
            return;

        geo.Freeze();
        var fillBrush = hatch.IsSolid ? solidBrush : GetHatchPatternBrush(cadColor);
        dc.DrawGeometry(fillBrush, null, geo);
    }

    private static List<WpfPoint> BuildHatchPathPoints(Hatch.BoundaryPath path)
    {
        var pts = new List<WpfPoint>();

        void AppendPoint(double x, double y)
        {
            var p = new WpfPoint(x, y);
            if (pts.Count == 0 || (pts[^1] - p).LengthSquared > 1e-10)
                pts.Add(p);
        }

        for (int eIdx = 0; eIdx < path.Edges.Count; eIdx++)
        {
            var edge = path.Edges[eIdx];
            switch (edge)
            {
                case Hatch.BoundaryPath.Polyline poly when poly.Vertices.Count >= 2:
                {
                    int segCount = poly.IsClosed ? poly.Vertices.Count : poly.Vertices.Count - 1;
                    for (int i = 0; i < segCount; i++)
                    {
                        var v1 = poly.Vertices[i];
                        var v2 = poly.Vertices[(i + 1) % poly.Vertices.Count];
                        AppendPoint(v1.X, v1.Y);
                        if (Math.Abs(v1.Z) > 1e-6)
                            AppendBulgeArcPoints(pts, v1.X, v1.Y, v2.X, v2.Y, v1.Z);
                    }
                    if (!poly.IsClosed)
                    {
                        var last = poly.Vertices[^1];
                        AppendPoint(last.X, last.Y);
                    }
                    break;
                }

                case Hatch.BoundaryPath.Line line:
                    AppendPoint(line.Start.X, line.Start.Y);
                    AppendPoint(line.End.X, line.End.Y);
                    break;

                case Hatch.BoundaryPath.Arc arc:
                    AppendHatchArcPoints(pts, arc, path.Edges, eIdx);
                    break;

                case Hatch.BoundaryPath.Ellipse ell:
                    AppendHatchEllipsePoints(pts, ell);
                    break;

                case Hatch.BoundaryPath.Spline spl:
                    if (spl.FitPoints.Count >= 2)
                    {
                        foreach (var fp in spl.FitPoints)
                            AppendPoint(fp.X, fp.Y);
                    }
                    else if (spl.ControlPoints.Count >= 2)
                    {
                        foreach (var cp in spl.ControlPoints)
                            AppendPoint(cp.X, cp.Y);
                    }
                    break;
            }
        }

        return pts;
    }

    private static void AppendBulgeArcPoints(List<WpfPoint> pts, double x1, double y1, double x2, double y2, double bulge)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double chord = Math.Sqrt(dx * dx + dy * dy);
        if (chord < 1e-9)
            return;

        double sweep = 4.0 * Math.Atan(bulge);
        double h = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
        double mx = (x1 + x2) / 2.0;
        double my = (y1 + y2) / 2.0;
        double nx = -dy / chord;
        double ny = dx / chord;
        double cx = mx + h * nx;
        double cy = my + h * ny;
        double r = Math.Sqrt((x1 - cx) * (x1 - cx) + (y1 - cy) * (y1 - cy));
        double startAngle = Math.Atan2(y1 - cy, x1 - cx);

        int segments = Math.Clamp((int)(Math.Abs(sweep) * 14), 6, 48);
        for (int i = 1; i < segments; i++)
        {
            double t = startAngle + sweep * i / segments;
            pts.Add(new WpfPoint(cx + r * Math.Cos(t), cy + r * Math.Sin(t)));
        }
    }

    private static void AppendHatchArcPoints(List<WpfPoint> pts, Hatch.BoundaryPath.Arc arc, IList<Hatch.BoundaryPath.Edge> edges, int index)
    {
        double cx = arc.Center.X;
        double cy = arc.Center.Y;
        double r = arc.Radius;

        double startAngle;
        double sweep;

        if (Math.Abs(arc.EndAngle - arc.StartAngle) >= Math.PI * 2 - 1e-4)
        {
            startAngle = 0.0;
            sweep = arc.CounterClockWise ? Math.PI * 2 : -Math.PI * 2;
        }
        else if (arc.CounterClockWise)
        {
            startAngle = arc.StartAngle;
            sweep = arc.EndAngle - arc.StartAngle;
            while (sweep <= 0) sweep += Math.PI * 2;
        }
        else
        {
            double aStart1 = arc.StartAngle;
            double aSweep1 = arc.EndAngle - arc.StartAngle;
            while (aSweep1 >= 0) aSweep1 -= Math.PI * 2;

            double aStart2 = -arc.StartAngle;
            double aSweep2 = -arc.EndAngle - aStart2;
            while (aSweep2 >= 0) aSweep2 -= Math.PI * 2;

            bool useMirrored = false;
            if (pts.Count > 0)
            {
                var prev = pts[^1];
                var p1 = new WpfPoint(cx + r * Math.Cos(aStart1), cy + r * Math.Sin(aStart1));
                var p2 = new WpfPoint(cx + r * Math.Cos(aStart2), cy + r * Math.Sin(aStart2));
                useMirrored = (p2 - prev).LengthSquared < (p1 - prev).LengthSquared;
            }
            else if (edges.Count > 1)
            {
                var nextStart = TryGetEdgeReferencePoint(edges[(index + 1) % edges.Count]);
                if (nextStart.HasValue)
                {
                    var e1 = new WpfPoint(cx + r * Math.Cos(aStart1 + aSweep1), cy + r * Math.Sin(aStart1 + aSweep1));
                    var e2 = new WpfPoint(cx + r * Math.Cos(aStart2 + aSweep2), cy + r * Math.Sin(aStart2 + aSweep2));
                    useMirrored = (e2 - nextStart.Value).LengthSquared < (e1 - nextStart.Value).LengthSquared;
                }
            }

            startAngle = useMirrored ? aStart2 : aStart1;
            sweep = useMirrored ? aSweep2 : aSweep1;
        }

        int segments = Math.Clamp((int)(Math.Abs(sweep) * 16), 8, 64);
        for (int i = 0; i <= segments; i++)
        {
            double t = startAngle + sweep * i / segments;
            var p = new WpfPoint(cx + r * Math.Cos(t), cy + r * Math.Sin(t));
            if (pts.Count == 0 || (pts[^1] - p).LengthSquared > 1e-10)
                pts.Add(p);
        }
    }

    private static WpfPoint? TryGetEdgeReferencePoint(Hatch.BoundaryPath.Edge edge)
    {
        return edge switch
        {
            Hatch.BoundaryPath.Line l => new WpfPoint(l.Start.X, l.Start.Y),
            Hatch.BoundaryPath.Polyline p when p.Vertices.Count > 0 => new WpfPoint(p.Vertices[0].X, p.Vertices[0].Y),
            Hatch.BoundaryPath.Arc a => new WpfPoint(a.Center.X + a.Radius * Math.Cos(a.StartAngle), a.Center.Y + a.Radius * Math.Sin(a.StartAngle)),
            _ => null
        };
    }

    private static readonly PropertyInfo? HatchEllipseRatioProperty =
        typeof(Hatch.BoundaryPath.Ellipse).GetProperty("MinorToMajorRatio")
        ?? typeof(Hatch.BoundaryPath.Ellipse).GetProperty("RadiusRatio")
        ?? typeof(Hatch.BoundaryPath.Ellipse).GetProperty("MinorAxisRatio")
        ?? typeof(Hatch.BoundaryPath.Ellipse).GetProperty("MinorAxisPercentage")
        ?? Array.Find(
            typeof(Hatch.BoundaryPath.Ellipse).GetProperties(),
            p => p.PropertyType == typeof(double)
                 && !string.Equals(p.Name, "StartAngle", StringComparison.OrdinalIgnoreCase)
                 && !string.Equals(p.Name, "EndAngle", StringComparison.OrdinalIgnoreCase));

    private static double GetHatchEllipseRatio(Hatch.BoundaryPath.Ellipse ell)
    {
        if (HatchEllipseRatioProperty?.GetValue(ell) is double ratio && ratio > 0)
            return ratio;
        return 1.0;
    }

    private static void AppendHatchEllipsePoints(List<WpfPoint> pts, Hatch.BoundaryPath.Ellipse ell)
    {
        double rx = Math.Sqrt(ell.MajorAxisEndPoint.X * ell.MajorAxisEndPoint.X + ell.MajorAxisEndPoint.Y * ell.MajorAxisEndPoint.Y);
        double ry = rx * GetHatchEllipseRatio(ell);
        double rot = Math.Atan2(ell.MajorAxisEndPoint.Y, ell.MajorAxisEndPoint.X);
        double cosRot = Math.Cos(rot);
        double sinRot = Math.Sin(rot);

        double start = ell.StartAngle;
        double sweep = ell.EndAngle - ell.StartAngle;
        if (Math.Abs(sweep) >= Math.PI * 2 - 1e-4)
        {
            sweep = ell.CounterClockWise ? Math.PI * 2 : -Math.PI * 2;
        }
        else if (ell.CounterClockWise)
        {
            while (sweep <= 0) sweep += Math.PI * 2;
        }
        else
        {
            while (sweep >= 0) sweep -= Math.PI * 2;
        }

        int segments = Math.Clamp((int)(Math.Abs(sweep) * 16), 12, 64);
        for (int i = 0; i <= segments; i++)
        {
            double t = start + sweep * i / segments;
            double lx = rx * Math.Cos(t);
            double ly = ry * Math.Sin(t);
            double wx = ell.Center.X + lx * cosRot - ly * sinRot;
            double wy = ell.Center.Y + lx * sinRot + ly * cosRot;
            var p = new WpfPoint(wx, wy);
            if (pts.Count == 0 || (pts[^1] - p).LengthSquared > 1e-10)
                pts.Add(p);
        }
    }

    private void DrawSolid(DrawingContext dc, Brush brush, Solid solid, Matrix transform)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(WorldToScreen(solid.FirstCorner.X, solid.FirstCorner.Y, transform), true, true);
            ctx.LineTo(WorldToScreen(solid.SecondCorner.X, solid.SecondCorner.Y, transform), false, false);
            ctx.LineTo(WorldToScreen(solid.FourthCorner.X, solid.FourthCorner.Y, transform), false, false);
            ctx.LineTo(WorldToScreen(solid.ThirdCorner.X, solid.ThirdCorner.Y, transform), false, false);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }

    private void DrawLwPolyline(DrawingContext dc, Pen pen, LwPolyline poly, Matrix transform)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var first = poly.Vertices[0];
            ctx.BeginFigure(WorldToScreen(first.Location.X, first.Location.Y, transform), false, poly.IsClosed);

            int count = poly.IsClosed ? poly.Vertices.Count : poly.Vertices.Count - 1;
            for (int i = 0; i < count; i++)
            {
                var v1 = poly.Vertices[i];
                var v2 = poly.Vertices[(i + 1) % poly.Vertices.Count];

                if (Math.Abs(v1.Bulge) < 1e-6)
                {
                    ctx.LineTo(WorldToScreen(v2.Location.X, v2.Location.Y, transform), true, false);
                }
                else
                {
                    var arcPts = new List<WpfPoint>();
                    AppendBulgeArcPoints(arcPts, v1.Location.X, v1.Location.Y, v2.Location.X, v2.Location.Y, v1.Bulge);
                    foreach (var ap in arcPts)
                        ctx.LineTo(WorldToScreen(ap.X, ap.Y, transform), true, false);
                    ctx.LineTo(WorldToScreen(v2.Location.X, v2.Location.Y, transform), true, false);
                }
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private void DrawSimplePolyline<T>(DrawingContext dc, Pen pen, IEnumerable<T> vertices, Func<T, (double X, double Y)> selector, bool isClosed, Matrix transform)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool started = false;
            foreach (var v in vertices)
            {
                var (x, y) = selector(v);
                var sp = WorldToScreen(x, y, transform);
                if (!started)
                {
                    ctx.BeginFigure(sp, false, isClosed);
                    started = true;
                }
                else
                {
                    ctx.LineTo(sp, true, false);
                }
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private void DrawSampledArc(DrawingContext dc, Pen pen, double cx, double cy, double rx, double ry, double rot, double startAngle, double sweep, Matrix transform)
    {
        int segments = Math.Clamp((int)(Math.Abs(sweep) * 16), 12, 96);
        double cosRot = Math.Cos(rot);
        double sinRot = Math.Sin(rot);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i <= segments; i++)
            {
                double t = startAngle + sweep * i / segments;
                double lx = rx * Math.Cos(t);
                double ly = ry * Math.Sin(t);
                double wx = cx + lx * cosRot - ly * sinRot;
                double wy = cy + lx * sinRot + ly * cosRot;

                var sp = WorldToScreen(wx, wy, transform);
                if (i == 0)
                    ctx.BeginFigure(sp, false, Math.Abs(sweep - Math.PI * 2) < 1e-4);
                else
                    ctx.LineTo(sp, true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private void DrawText(
        DrawingContext dc,
        string text,
        double x,
        double y,
        double height,
        Brush brush,
        Matrix transform,
        double dpi,
        TextAlignment textAlign,
        VerticalAnchor vAnchor,
        double maxWidthWorld,
        double rotationRad)
    {
        double blockScale = Math.Sqrt(transform.M11 * transform.M11 + transform.M12 * transform.M12);
        if (blockScale < 1e-6) blockScale = 1.0;

        double fontSize = height * blockScale * _zoom;
        if (fontSize < 1.0) return;
        fontSize = Math.Min(fontSize, 250.0);

        var ft = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            fontSize,
            brush,
            dpi)
        {
            TextAlignment = textAlign,
            LineHeight = fontSize * 1.15
        };

        bool hasMaxWidth = false;
        double maxW = 0;
        if (maxWidthWorld > 1e-6)
        {
            maxW = maxWidthWorld * blockScale * _zoom;
            if (maxW > 1.0)
            {
                ft.MaxTextWidth = maxW;
                hasMaxWidth = true;
            }
        }

        double xOffset = 0;
        if (hasMaxWidth)
        {
            xOffset = textAlign switch
            {
                TextAlignment.Center => -maxW / 2.0,
                TextAlignment.Right => -maxW,
                _ => 0
            };
        }

        double capHeight = fontSize * 0.72;
        double topPadding = Math.Max(0, ft.Baseline - capHeight);

        double yOffset = vAnchor switch
        {
            VerticalAnchor.Top => -topPadding,
            VerticalAnchor.Middle => -(ft.Height + topPadding) / 2.0,
            VerticalAnchor.Bottom => -ft.Height,
            _ => -ft.Baseline
        };

        var pos = WorldToScreen(x, y, transform);
        var drawOrigin = new WpfPoint(pos.X + xOffset, pos.Y + yOffset);

        double blockRot = Math.Atan2(transform.M12, transform.M11);
        double totalRot = rotationRad + blockRot;

        if (Math.Abs(totalRot) > 1e-4)
        {
            dc.PushTransform(new RotateTransform(-totalRot * 180.0 / Math.PI, pos.X, pos.Y));
            dc.DrawText(ft, drawOrigin);
            dc.Pop();
        }
        else
        {
            dc.DrawText(ft, drawOrigin);
        }
    }

    private static string CleanSpecialChars(string raw)
    {
        return raw
            .Replace("%%d", "°", StringComparison.OrdinalIgnoreCase)
            .Replace("%%c", "Ø", StringComparison.OrdinalIgnoreCase)
            .Replace("%%p", "±", StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanMText(string raw)
    {
        string s = raw
            .Replace(@"\P", "\n")
            .Replace(@"\~", " ")
            .Replace("{", "")
            .Replace("}", "");
        s = Regex.Replace(s, @"\\S([^;^/#]+)[/^#]([^;]+);", "$1/$2");
        s = Regex.Replace(s, @"\\S([^;^/#]+)[/^#];", "$1");
        s = Regex.Replace(s, @"\\[A-Za-z][^;]*;", "");
        s = Regex.Replace(s, @"\\[LlOoKk]", "");
        return CleanSpecialChars(s).TrimEnd('\r', '\n');
    }

    private WpfPoint WorldToScreen(double x, double y, Matrix transform)
    {
        var p = transform.Transform(new WpfPoint(x, y));
        double sx = (p.X - _panX) * _zoom + ActualWidth / 2.0;
        double sy = -(p.Y - _panY) * _zoom + ActualHeight / 2.0;
        return new WpfPoint(sx, sy);
    }

    private WpfPoint ScreenToWorld(WpfPoint screen)
    {
        double wx = (screen.X - ActualWidth / 2.0) / _zoom + _panX;
        double wy = -(screen.Y - ActualHeight / 2.0) / _zoom + _panY;
        return new WpfPoint(wx, wy);
    }

    private void ExpandBounds(Entity entity, Matrix transform, Bounds bounds, int depth)
    {
        if (depth > 10 || entity.IsInvisible) return;
        if (_hiddenLayers.Contains(entity.Layer?.Name ?? "0")) return;

        void Add(double x, double y) => bounds.Add(transform.Transform(new WpfPoint(x, y)));

        switch (entity)
        {
            case Line l:
                Add(l.StartPoint.X, l.StartPoint.Y);
                Add(l.EndPoint.X, l.EndPoint.Y);
                break;
            case Arc a:
                Add(a.Center.X - a.Radius, a.Center.Y - a.Radius);
                Add(a.Center.X + a.Radius, a.Center.Y + a.Radius);
                break;
            case Circle c:
                Add(c.Center.X - c.Radius, c.Center.Y - c.Radius);
                Add(c.Center.X + c.Radius, c.Center.Y + c.Radius);
                break;
            case Ellipse el:
                try
                {
                    foreach (var v in el.PolygonalVertexes(16)) Add(v.X, v.Y);
                }
                catch { }
                break;
            case LwPolyline lw:
                foreach (var v in lw.Vertices) Add(v.Location.X, v.Location.Y);
                break;
            case Polyline2D p2:
                foreach (var v in p2.Vertices) Add(v.Location.X, v.Location.Y);
                break;
            case Polyline3D p3:
                foreach (var v in p3.Vertices) Add(v.Location.X, v.Location.Y);
                break;
            case Solid s:
                Add(s.FirstCorner.X, s.FirstCorner.Y);
                Add(s.SecondCorner.X, s.SecondCorner.Y);
                Add(s.ThirdCorner.X, s.ThirdCorner.Y);
                Add(s.FourthCorner.X, s.FourthCorner.Y);
                break;
            case Hatch h when h.Paths != null:
                foreach (var path in h.Paths)
                {
                    foreach (var pt in BuildHatchPathPoints(path))
                        Add(pt.X, pt.Y);
                }
                break;
            case CadViewportEntity vp when _activeLayout != null && !_activeLayout.IsModelSpace:
                if (TryBuildViewportTransform(vp, out _, out var minP, out var maxP))
                {
                    Add(minP.X, minP.Y);
                    Add(maxP.X, maxP.Y);
                }
                break;
            case Insert ins when ins.Block != null:
                var local = Matrix.Identity;
                local.Scale(ins.XScale, ins.YScale);
                local.Rotate(ins.Rotation * 180.0 / Math.PI);
                local.Translate(ins.InsertPoint.X, ins.InsertPoint.Y);
                var combined = Matrix.Multiply(local, transform);
                foreach (var child in ins.Block.Entities)
                    ExpandBounds(child, combined, bounds, depth + 1);
                break;
            case Dimension dim when dim.Block != null:
                foreach (var child in dim.Block.Entities)
                    ExpandBounds(child, transform, bounds, depth + 1);
                break;
        }
    }

    private static CadColor ResolveColor(Entity entity, CadColor? parentColor)
    {
        if (entity.Color.IsByBlock && parentColor.HasValue)
            return parentColor.Value;
        if (entity.Color.IsByLayer && entity.Layer != null)
            return entity.Layer.Color;
        return entity.Color;
    }

    // DXF/ACadSharp LineWeight: -1 = ByLayer, -2 = ByBlock, -3 = Default, >= 0 = setiny mm (např. 25 = 0.25 mm)
    private static int ResolveLineWeight(Entity entity, int? parentLineWeight)
    {
        int lw = GetIntProp(entity, -1, "LineWeight", "Lineweight");
        if (lw == -2 && parentLineWeight.HasValue)
            return parentLineWeight.Value;
        if (lw == -1 && entity.Layer != null)
            return GetIntProp(entity.Layer, -3, "LineWeight", "Lineweight");
        return lw;
    }

    private static object? ResolveLineType(Entity entity, object? parentLineType)
    {
        var lt = GetPropValue(entity, "LineType", "Linetype");
        string name = GetStringProp(lt, "", "Name");

        if (string.Equals(name, "ByBlock", StringComparison.OrdinalIgnoreCase) && parentLineType != null)
            return parentLineType;

        if ((lt == null || string.Equals(name, "ByLayer", StringComparison.OrdinalIgnoreCase)) && entity.Layer != null)
            return GetPropValue(entity.Layer, "LineType", "Linetype");

        return lt;
    }

    private Brush GetSolidBrush(CadColor cadColor)
    {
        var wpfColor = ToWpfColor(cadColor, _darkBackground);
        uint key = (uint)((wpfColor.R << 16) | (wpfColor.G << 8) | wpfColor.B);
        if (!_solidBrushCache.TryGetValue(key, out var brush))
        {
            var sb = new SolidColorBrush(wpfColor);
            sb.Freeze();
            brush = sb;
            _solidBrushCache[key] = brush;
        }
        return brush;
    }

    private Pen GetPen(CadColor cadColor, int lineWeightHundredthsMm, object? lineType, double entityAndBlockScale)
    {
        var wpfColor = ToWpfColor(cadColor, _darkBackground);
        uint colorKey = (uint)((wpfColor.R << 16) | (wpfColor.G << 8) | wpfColor.B);

        double thickness = 1.0;
        if (_showLineweights)
        {
            // Default (-3) => 0.25 mm, W0 (0) => 1 px hairline
            double mm = lineWeightHundredthsMm switch
            {
                0 => 0.0,
                < 0 => 0.25,
                _ => lineWeightHundredthsMm / 100.0
            };

            bool isPaper = _activeLayout != null && !_activeLayout.IsModelSpace;
            thickness = isPaper
                ? Math.Clamp(mm * _zoom, 0.85, 24.0)
                : Math.Clamp(mm * 3.78, 1.0, 14.0);
        }

        int thicknessTenth = Math.Max(1, (int)Math.Round(thickness * 10.0));
        double quantizedThickness = thicknessTenth / 10.0;

        string ltName = "";
        int scaleBucket = 0;
        IEnumerable? segments = null;
        string rawLtName = GetStringProp(lineType, "", "Name");
        bool hasPattern = _showLinetypes
                          && lineType != null
                          && !string.IsNullOrEmpty(rawLtName)
                          && !string.Equals(rawLtName, "Continuous", StringComparison.OrdinalIgnoreCase)
                          && !string.Equals(rawLtName, "ByLayer", StringComparison.OrdinalIgnoreCase)
                          && !string.Equals(rawLtName, "ByBlock", StringComparison.OrdinalIgnoreCase);

        if (hasPattern)
        {
            segments = GetPropValue(lineType, "Segments") as IEnumerable;
            hasPattern = segments != null;
        }

        double pxPerCadUnit = 1.0;
        if (hasPattern)
        {
            pxPerCadUnit = Math.Max(1e-6, _docLineTypeScale * entityAndBlockScale * _zoom);
            ltName = rawLtName;
            scaleBucket = (int)Math.Round(Math.Log(pxPerCadUnit) * 8.0);
        }

        var key = new PenKey(colorKey, thicknessTenth, ltName, scaleBucket);
        if (_penCache.TryGetValue(key, out var pen))
            return pen;

        if (_penCache.Count > 4096)
            _penCache.Clear();

        var brush = GetSolidBrush(cadColor);
        pen = new Pen(brush, quantizedThickness);

        if (quantizedThickness > 1.2)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
        }

        if (hasPattern && segments != null)
        {
            var dashStyle = BuildDashStyle(segments, pxPerCadUnit, quantizedThickness);
            if (dashStyle != null)
            {
                pen.DashStyle = dashStyle;
                pen.DashCap = PenLineCap.Flat;
            }
        }

        pen.Freeze();
        _penCache[key] = pen;
        return pen;
    }

    private static DashStyle? BuildDashStyle(IEnumerable segments, double pxPerCadUnit, double penThickness)
    {
        var raw = new List<double>();
        double totalCyclePx = 0.0;

        foreach (var seg in segments)
        {
            double len = GetDoubleProp(seg, 0.0, "Length");
            if (Math.Abs(len) < 1e-9)
            {
                double dotPx = Math.Max(1.0, penThickness * 1.1);
                raw.Add(dotPx);
                totalCyclePx += dotPx;
            }
            else
            {
                double px = len * pxPerCadUnit;
                raw.Add(px);
                totalCyclePx += Math.Abs(px);
            }
        }

        if (raw.Count < 2 || totalCyclePx < 3.5)
            return null;

        var dashes = new List<double>();
        bool expectDash = true;

        int startIdx = 0;
        while (startIdx < raw.Count && raw[startIdx] < 0)
            startIdx++;

        if (startIdx >= raw.Count)
            return null;

        for (int i = 0; i < raw.Count; i++)
        {
            double val = raw[(startIdx + i) % raw.Count];
            bool isDash = val >= 0;
            double absInPenUnits = Math.Max(0.25, Math.Abs(val) / Math.Max(0.5, penThickness));

            if (isDash == expectDash)
            {
                dashes.Add(absInPenUnits);
                expectDash = !expectDash;
            }
            else if (dashes.Count > 0)
            {
                dashes[^1] += absInPenUnits;
            }
        }

        if (dashes.Count % 2 == 1)
            dashes.Add(1.5);

        if (dashes.Count < 2)
            return null;

        var ds = new DashStyle(dashes, 0.0);
        ds.Freeze();
        return ds;
    }

    private Brush GetHatchPatternBrush(CadColor cadColor)
    {
        var wpfColor = ToWpfColor(cadColor, _darkBackground);
        uint key = (uint)((wpfColor.R << 16) | (wpfColor.G << 8) | wpfColor.B);
        if (!_hatchBrushCache.TryGetValue(key, out var brush))
        {
            var lineColor = WpfColor.FromArgb(165, wpfColor.R, wpfColor.G, wpfColor.B);
            var lineBrush = new SolidColorBrush(lineColor);
            lineBrush.Freeze();
            var linePen = new Pen(lineBrush, 0.9);
            linePen.Freeze();

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new WpfPoint(0, 8), new WpfPoint(8, 0))));
            group.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new WpfPoint(-4, 4), new WpfPoint(4, -4))));
            group.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new WpfPoint(4, 12), new WpfPoint(12, 4))));
            group.Freeze();

            var db = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 8, 8),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 8, 8),
                ViewboxUnits = BrushMappingMode.Absolute
            };
            db.Freeze();
            brush = db;
            _hatchBrushCache[key] = brush;
        }
        return brush;
    }

    public static WpfColor ToWpfColor(CadColor c, bool darkBackground)
    {
        if (c.IsTrueColor)
            return WpfColor.FromRgb(c.R, c.G, c.B);

        return c.Index switch
        {
            1 => WpfColor.FromRgb(255, 60, 60),
            2 => darkBackground ? WpfColor.FromRgb(255, 235, 60) : WpfColor.FromRgb(190, 150, 0),
            3 => darkBackground ? WpfColor.FromRgb(60, 220, 60) : WpfColor.FromRgb(0, 175, 0),
            4 => darkBackground ? WpfColor.FromRgb(60, 220, 255) : WpfColor.FromRgb(0, 170, 210),
            5 => WpfColor.FromRgb(70, 120, 255),
            6 => WpfColor.FromRgb(255, 80, 255),
            7 or <= 0 or 256 => darkBackground ? Colors.White : Colors.Black,
            8 => WpfColor.FromRgb(130, 130, 130),
            9 => WpfColor.FromRgb(190, 190, 190),
            _ => (c.R == 0 && c.G == 0 && c.B == 0)
                ? (darkBackground ? Colors.White : Colors.Black)
                : WpfColor.FromRgb(c.R, c.G, c.B)
        };
    }

    private static readonly Dictionary<(Type, string), PropertyInfo?> PropCache = new();

    private static object? GetPropValue(object? obj, params string[] names)
    {
        if (obj == null) return null;
        var type = obj.GetType();
        foreach (var name in names)
        {
            var key = (type, name);
            if (!PropCache.TryGetValue(key, out var prop))
            {
                prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                PropCache[key] = prop;
            }
            if (prop != null)
                return prop.GetValue(obj);
        }
        return null;
    }

    private static double GetDoubleProp(object? obj, double fallback, params string[] names)
    {
        var val = GetPropValue(obj, names);
        if (val == null) return fallback;
        try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
        catch { return fallback; }
    }

    private static int GetIntProp(object? obj, int fallback, params string[] names)
    {
        var val = GetPropValue(obj, names);
        if (val == null) return fallback;
        try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
        catch { return fallback; }
    }

    private static string GetStringProp(object? obj, string fallback, params string[] names)
    {
        return GetPropValue(obj, names) as string ?? fallback;
    }

    private static WpfPoint GetXYProp(object? obj, params string[] names)
    {
        var val = GetPropValue(obj, names);
        if (val == null) return new WpfPoint(0, 0);
        double x = GetDoubleProp(val, 0.0, "X");
        double y = GetDoubleProp(val, 0.0, "Y");
        return new WpfPoint(x, y);
    }
}
