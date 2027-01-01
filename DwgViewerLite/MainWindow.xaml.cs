using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.IO;
using Microsoft.Win32;
using CadColor = ACadSharp.Color;

namespace DwgViewer;

public class LayerItem
{
    public string Name { get; set; } = "";
    public bool IsFrozen { get; set; }
    public string DisplayName { get; set; } = "";
    public bool IsVisible { get; set; } = true;
    public CadColor CadColor { get; set; }
    public Brush ColorBrush { get; set; } = Brushes.White;
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<LayerItem> _layers = new();
    private CadDocument? _loadedDocument;
    private string _currentFileName = "";
    private string _currentVersion = "";
    private bool _suppressLayoutSelection;
    private bool _suppressLanguageSelection;
    private bool _startupArgsHandled;

    private MeasurementResult? _lastMeasurement;
    private double _lastCursorX;
    private double _lastCursorY;
    private double _lastCursorZoom = 1.0;

    public MainWindow()
    {
        InitializeComponent();
        LayersList.ItemsSource = _layers;

        _suppressLanguageSelection = true;
        LanguageCombo.ItemsSource = Localization.SupportedLanguages;
        LanguageCombo.SelectedValue = Localization.CurrentLanguage;
        _suppressLanguageSelection = false;

        ApplyLocalization();

        Viewport.CursorMoved += (x, y, zoom) =>
        {
            _lastCursorX = x;
            _lastCursorY = y;
            _lastCursorZoom = zoom;
            UpdateCoordsText();
        };

        Viewport.MeasurementChanged += result =>
        {
            _lastMeasurement = result;
            UpdateMeasureText();
        };

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupArgsHandled)
            return;
        _startupArgsHandled = true;

        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            string candidate = args[i].Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            try
            {
                string fullPath = Path.GetFullPath(candidate);
                if (File.Exists(fullPath))
                {
                    await LoadCadFileAsync(fullPath);
                    break;
                }
            }
            catch { }
        }
    }

    private void ApplyLocalization()
    {
        Title = string.IsNullOrEmpty(_currentFileName)
            ? Localization.Get("AppTitle")
            : $"{Localization.Get("AppTitle")} – {_currentFileName}";

        OpenButton.Content = Localization.Get("BtnOpen");
        ZoomExtentsButton.Content = Localization.Get("BtnZoomExtents");
        ThemeToggle.Content = Localization.Get("BtnLightBg");
        LineweightCheck.Content = Localization.Get("ChkLineweights");
        LinetypeCheck.Content = Localization.Get("ChkLinetypes");
        MeasureToggle.Content = Localization.Get("BtnMeasure");
        SnapCheck.Content = Localization.Get("ChkSnap");
        ClearMeasureButton.Content = Localization.Get("BtnClearMeasure");
        LanguageCombo.ToolTip = Localization.Get("LanguageTooltip");

        LayersTab.Header = Localization.Get("TabLayers");
        ExplorerTab.Header = Localization.Get("TabExplorer");

        string frozenSuffix = Localization.Get("LayerFrozenSuffix");
        foreach (var item in _layers)
            item.DisplayName = item.IsFrozen ? $"{item.Name}{frozenSuffix}" : item.Name;
        LayersList.Items.Refresh();

        if (_loadedDocument != null)
        {
            PopulateExplorer(_loadedDocument);
            UpdateStatusBar();
        }
        else
        {
            StatusText.Text = Localization.Get("StatusInitial");
        }

        UpdateMeasureText();
        UpdateCoordsText();
    }

    private void UpdateCoordsText()
    {
        CoordsText.Text = $"X: {_lastCursorX:F2}   Y: {_lastCursorY:F2}   |   {Localization.Get("ZoomLabel")}: {_lastCursorZoom:P0}";
    }

    private void UpdateMeasureText()
    {
        if (_lastMeasurement is null)
        {
            MeasureText.Text = Viewport.MeasureMode
                ? Localization.Get("MeasureHint")
                : "";
            return;
        }

        var r = _lastMeasurement.Value;
        string prefix = r.IsFinal ? Localization.Get("MeasureFinal") : Localization.Get("MeasureLive");
        MeasureText.Text = $"{prefix}:  ΔX = {Math.Abs(r.DeltaX):F2}  |  ΔY = {Math.Abs(r.DeltaY):F2}  |  D = {r.Distance:F2}  |  ∠ {r.AngleDeg:F1}°";
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageSelection)
            return;

        if (LanguageCombo.SelectedValue is string code)
        {
            Localization.SetLanguage(code);
            ApplyLocalization();
        }
    }

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = Localization.Get("FileFilter")
        };

        if (dialog.ShowDialog() == true)
            await LoadCadFileAsync(dialog.FileName);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files.Length > 0)
                await LoadCadFileAsync(files[0]);
        }
    }

    private async Task LoadCadFileAsync(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext != ".dwg" && ext != ".dxf")
        {
            MessageBox.Show(Localization.Get("UnsupportedMsg"), Localization.Get("UnsupportedTitle"));
            return;
        }

        StatusText.Text = Localization.Format("StatusLoading", Path.GetFileName(path));

        try
        {
            var doc = await Task.Run(() =>
            {
                if (ext == ".dwg")
                {
                    using var reader = new DwgReader(path);
                    return reader.Read();
                }
                else
                {
                    using var reader = new DxfReader(path);
                    return reader.Read();
                }
            });

            _loadedDocument = doc;
            _currentFileName = Path.GetFileName(path);
            _currentVersion = doc.Header.Version.ToString();

            Title = $"{Localization.Get("AppTitle")} – {_currentFileName}";
            Viewport.ShowLineweights = LineweightCheck.IsChecked == true;
            Viewport.ShowLinetypes = LinetypeCheck.IsChecked == true;
            Viewport.LoadDocument(doc);

            PopulateLayers(doc);
            PopulateLayouts();
            PopulateExplorer(doc);
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            StatusText.Text = Localization.Get("StatusLoadError");
            MessageBox.Show(
                Localization.Format("ErrorOpenMsg", ex.Message),
                Localization.Get("ErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void PopulateLayouts()
    {
        _suppressLayoutSelection = true;
        LayoutTabs.ItemsSource = Viewport.Layouts;
        LayoutTabs.SelectedItem = Viewport.ActiveLayout;
        _suppressLayoutSelection = false;
    }

    private void UpdateStatusBar()
    {
        var active = Viewport.ActiveLayout;
        if (active == null)
            return;

        string spaceType = active.IsModelSpace ? "ModelSpace" : "PaperSpace";
        string paperInfo = !active.IsModelSpace && active.PaperWidth > 0 && active.PaperHeight > 0
            ? Localization.Format("StatusPaper", active.PaperWidth, active.PaperHeight)
            : "";

        StatusText.Text = Localization.Format(
            "StatusLoaded",
            _currentFileName,
            _currentVersion,
            spaceType,
            active.Name,
            active.Block.Entities.Count,
            paperInfo);
    }

    private void PopulateLayers(CadDocument doc)
    {
        _layers.Clear();
        string frozenSuffix = Localization.Get("LayerFrozenSuffix");

        foreach (var layer in doc.Layers.OrderBy(l => l.Name))
        {
            bool isFrozen = ((int)layer.Flags & 1) != 0;
            bool isVisible = layer.IsOn && !isFrozen;
            var color = CadViewport.ToWpfColor(layer.Color, Viewport.DarkBackground);
            var item = new LayerItem
            {
                Name = layer.Name,
                IsFrozen = isFrozen,
                DisplayName = isFrozen ? $"{layer.Name}{frozenSuffix}" : layer.Name,
                IsVisible = isVisible,
                CadColor = layer.Color,
                ColorBrush = new SolidColorBrush(color)
            };
            _layers.Add(item);

            if (!isVisible)
                Viewport.SetLayerVisibility(layer.Name, false);
        }
    }

    private void PopulateExplorer(CadDocument doc)
    {
        ExplorerTree.Items.Clear();

        var headerNode = new TreeViewItem { Header = Localization.Get("TreeHeader"), IsExpanded = true };
        headerNode.Items.Add(Localization.Format("TreeDwgVersion", doc.Header.Version));
        headerNode.Items.Add(Localization.Format("TreeUnits", doc.Header.InsUnits));
        ExplorerTree.Items.Add(headerNode);

        var layoutsNode = new TreeViewItem
        {
            Header = Localization.Format("TreeLayouts", Viewport.Layouts.Count),
            IsExpanded = true
        };
        foreach (var l in Viewport.Layouts)
        {
            string kind = l.IsModelSpace ? "Model" : "PaperSpace";
            layoutsNode.Items.Add(Localization.Format("TreeLayoutItem", l.Name, kind, l.Block.Entities.Count));
        }
        ExplorerTree.Items.Add(layoutsNode);

        var entitiesNode = new TreeViewItem { Header = Localization.Format("TreeModelSpace", doc.Entities.Count) };
        foreach (var group in doc.Entities.GroupBy(e => e.ObjectName).OrderByDescending(g => g.Count()))
            entitiesNode.Items.Add($"{group.Key}: {group.Count()}");
        ExplorerTree.Items.Add(entitiesNode);

        var blocksNode = new TreeViewItem { Header = Localization.Format("TreeBlocks", doc.BlockRecords.Count) };
        foreach (var block in doc.BlockRecords.OrderBy(b => b.Name))
            blocksNode.Items.Add(Localization.Format("TreeBlockItem", block.Name, block.Entities.Count));
        ExplorerTree.Items.Add(blocksNode);
    }

    private void LayoutTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLayoutSelection)
            return;

        if (LayoutTabs.SelectedItem is CadLayoutInfo layout)
        {
            Viewport.SetActiveLayout(layout);
            UpdateStatusBar();
        }
    }

    private void LayerCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.DataContext is LayerItem item)
            Viewport.SetLayerVisibility(item.Name, item.IsVisible);
    }

    private void ZoomExtents_Click(object sender, RoutedEventArgs e) => Viewport.ZoomExtents();

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        Viewport.DarkBackground = ThemeToggle.IsChecked != true;
        foreach (var item in _layers)
        {
            var c = CadViewport.ToWpfColor(item.CadColor, Viewport.DarkBackground);
            item.ColorBrush = new SolidColorBrush(c);
        }
        LayersList.Items.Refresh();
    }

    private void LineweightCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Viewport == null) return;
        Viewport.ShowLineweights = LineweightCheck.IsChecked == true;
    }

    private void LinetypeCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Viewport == null) return;
        Viewport.ShowLinetypes = LinetypeCheck.IsChecked == true;
    }

    private void MeasureToggle_Click(object sender, RoutedEventArgs e)
    {
        bool active = MeasureToggle.IsChecked == true;
        Viewport.MeasureMode = active;
        UpdateMeasureText();
    }

    private void SnapCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Viewport == null) return;
        Viewport.SnapEnabled = SnapCheck.IsChecked == true;
    }

    private void ClearMeasure_Click(object sender, RoutedEventArgs e)
    {
        Viewport.ClearMeasurement();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (Viewport.MeasureMode || Viewport.HasMeasurement))
        {
            if (Viewport.HasMeasurement)
            {
                Viewport.ClearMeasurement();
            }
            else
            {
                MeasureToggle.IsChecked = false;
                Viewport.MeasureMode = false;
                UpdateMeasureText();
            }
            e.Handled = true;
        }
    }
}
