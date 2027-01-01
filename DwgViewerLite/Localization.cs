using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DwgViewer;

public sealed record LanguageOption(string Code, string DisplayName);

public static class Localization
{
    public const string DefaultLanguageCode = "en";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } = new[]
    {
        new LanguageOption("en", "English"),
        new LanguageOption("cs", "Čeština"),
        new LanguageOption("de", "Deutsch"),
        new LanguageOption("nl", "Nederlands"),
        new LanguageOption("es", "Español")
    };

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DwgViewer",
        "language.txt");

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            ["AppTitle"] = "DWG Viewer v5",
            ["BtnOpen"] = "📂 Open DWG / DXF",
            ["BtnZoomExtents"] = "🔍 Zoom Extents",
            ["BtnLightBg"] = "🌓 Light Background",
            ["ChkLineweights"] = "🖊 Lineweights (LWT)",
            ["ChkLinetypes"] = "┄ Linetypes",
            ["BtnMeasure"] = "📏 Measure (X / Y)",
            ["ChkSnap"] = "🧲 Snap",
            ["BtnClearMeasure"] = "✖ Clear Measurement",
            ["LanguageTooltip"] = "Interface Language",
            ["TabLayers"] = "Layers",
            ["TabExplorer"] = "Explorer",
            ["StatusInitial"] = "Drag & drop a .dwg / .dxf file into the window or click Open.",
            ["StatusLoading"] = "Loading {0}...",
            ["StatusLoaded"] = "Loaded: {0} | Version: {1} | {2}: {3} ({4} entities){5}",
            ["StatusPaper"] = " | Paper: {0:F0}×{1:F0}",
            ["StatusLoadError"] = "Error loading file.",
            ["FileFilter"] = "CAD Drawings (*.dwg;*.dxf)|*.dwg;*.dxf|All Files (*.*)|*.*",
            ["UnsupportedTitle"] = "Unsupported Format",
            ["UnsupportedMsg"] = "Only .dwg and .dxf files are supported.",
            ["ErrorTitle"] = "Error",
            ["ErrorOpenMsg"] = "Failed to open file:\n{0}",
            ["LayerFrozenSuffix"] = " (frozen)",
            ["TreeHeader"] = "Drawing Header",
            ["TreeDwgVersion"] = "DWG Version: {0}",
            ["TreeUnits"] = "Units: {0}",
            ["TreeLayouts"] = "Layouts ({0})",
            ["TreeLayoutItem"] = "{0} [{1}] – {2} entities",
            ["TreeModelSpace"] = "ModelSpace ({0} entities)",
            ["TreeBlocks"] = "Blocks ({0})",
            ["TreeBlockItem"] = "{0} ({1} entities)",
            ["MeasureHint"] = "Measure: click 1st point (right-click = pan / cancel)",
            ["MeasureFinal"] = "Measured",
            ["MeasureLive"] = "Measuring",
            ["ZoomLabel"] = "Zoom"
        },
        ["cs"] = new()
        {
            ["AppTitle"] = "DWG Prohlížeč v5",
            ["BtnOpen"] = "📂 Otevřít DWG / DXF",
            ["BtnZoomExtents"] = "🔍 Zobrazit vše (Zoom Extents)",
            ["BtnLightBg"] = "🌓 Světlé pozadí",
            ["ChkLineweights"] = "🖊 Tloušťky čar (LWT)",
            ["ChkLinetypes"] = "┄ Typy čar",
            ["BtnMeasure"] = "📏 Měřit (X / Y)",
            ["ChkSnap"] = "🧲 Uchopení (Snap)",
            ["BtnClearMeasure"] = "✖ Smazat měření",
            ["LanguageTooltip"] = "Jazyk rozhraní",
            ["TabLayers"] = "Vrstvy",
            ["TabExplorer"] = "Průzkumník",
            ["StatusInitial"] = "Přetáhněte soubor .dwg / .dxf do okna nebo klikněte na Otevřít.",
            ["StatusLoading"] = "Načítám {0}...",
            ["StatusLoaded"] = "Načteno: {0} | Verze: {1} | {2}: {3} ({4} entit){5}",
            ["StatusPaper"] = " | Papír: {0:F0}×{1:F0}",
            ["StatusLoadError"] = "Chyba při načítání souboru.",
            ["FileFilter"] = "CAD výkresy (*.dwg;*.dxf)|*.dwg;*.dxf|Všechny soubory (*.*)|*.*",
            ["UnsupportedTitle"] = "Nepodporovaný formát",
            ["UnsupportedMsg"] = "Podporovány jsou pouze soubory .dwg a .dxf.",
            ["ErrorTitle"] = "Chyba",
            ["ErrorOpenMsg"] = "Nepodařilo se otevřít soubor:\n{0}",
            ["LayerFrozenSuffix"] = " (zmrazená)",
            ["TreeHeader"] = "Hlavička výkresu",
            ["TreeDwgVersion"] = "Verze DWG: {0}",
            ["TreeUnits"] = "Jednotky: {0}",
            ["TreeLayouts"] = "Rozvržení / Layouty ({0})",
            ["TreeLayoutItem"] = "{0} [{1}] – {2} entit",
            ["TreeModelSpace"] = "ModelSpace ({0} entit)",
            ["TreeBlocks"] = "Bloky ({0})",
            ["TreeBlockItem"] = "{0} ({1} entit)",
            ["MeasureHint"] = "Měření: klikněte na 1. bod (pravé tlačítko = posun / zrušit)",
            ["MeasureFinal"] = "Změřeno",
            ["MeasureLive"] = "Měření",
            ["ZoomLabel"] = "Zoom"
        },
        ["de"] = new()
        {
            ["AppTitle"] = "DWG-Viewer v5",
            ["BtnOpen"] = "📂 DWG / DXF öffnen",
            ["BtnZoomExtents"] = "🔍 Alles anzeigen (Zoom Grenzen)",
            ["BtnLightBg"] = "🌓 Heller Hintergrund",
            ["ChkLineweights"] = "🖊 Linienstärken (LWT)",
            ["ChkLinetypes"] = "┄ Linientypen",
            ["BtnMeasure"] = "📏 Messen (X / Y)",
            ["ChkSnap"] = "🧲 Objektfang (Snap)",
            ["BtnClearMeasure"] = "✖ Messung löschen",
            ["LanguageTooltip"] = "Sprache der Benutzeroberfläche",
            ["TabLayers"] = "Layer",
            ["TabExplorer"] = "Explorer",
            ["StatusInitial"] = "Ziehen Sie eine .dwg- / .dxf-Datei in das Fenster oder klicken Sie auf Öffnen.",
            ["StatusLoading"] = "Lade {0}...",
            ["StatusLoaded"] = "Geladen: {0} | Version: {1} | {2}: {3} ({4} Objekte){5}",
            ["StatusPaper"] = " | Papier: {0:F0}×{1:F0}",
            ["StatusLoadError"] = "Fehler beim Laden der Datei.",
            ["FileFilter"] = "CAD-Zeichnungen (*.dwg;*.dxf)|*.dwg;*.dxf|Alle Dateien (*.*)|*.*",
            ["UnsupportedTitle"] = "Nicht unterstütztes Format",
            ["UnsupportedMsg"] = "Es werden nur .dwg- und .dxf-Dateien unterstützt.",
            ["ErrorTitle"] = "Fehler",
            ["ErrorOpenMsg"] = "Datei konnte nicht geöffnet werden:\n{0}",
            ["LayerFrozenSuffix"] = " (gefroren)",
            ["TreeHeader"] = "Zeichnungskopf",
            ["TreeDwgVersion"] = "DWG-Version: {0}",
            ["TreeUnits"] = "Einheiten: {0}",
            ["TreeLayouts"] = "Layouts ({0})",
            ["TreeLayoutItem"] = "{0} [{1}] – {2} Objekte",
            ["TreeModelSpace"] = "ModelSpace ({0} Objekte)",
            ["TreeBlocks"] = "Blöcke ({0})",
            ["TreeBlockItem"] = "{0} ({1} Objekte)",
            ["MeasureHint"] = "Messen: 1. Punkt anklicken (Rechtsklick = Verschieben / Abbrechen)",
            ["MeasureFinal"] = "Gemessen",
            ["MeasureLive"] = "Messen",
            ["ZoomLabel"] = "Zoom"
        },
        ["nl"] = new()
        {
            ["AppTitle"] = "DWG Viewer v5",
            ["BtnOpen"] = "📂 DWG / DXF openen",
            ["BtnZoomExtents"] = "🔍 Alles tonen (Zoom Extents)",
            ["BtnLightBg"] = "🌓 Lichte achtergrond",
            ["ChkLineweights"] = "🖊 Lijndiktes (LWT)",
            ["ChkLinetypes"] = "┄ Lijntypes",
            ["BtnMeasure"] = "📏 Meten (X / Y)",
            ["ChkSnap"] = "🧲 Snap",
            ["BtnClearMeasure"] = "✖ Meting wissen",
            ["LanguageTooltip"] = "Interfacetaal",
            ["TabLayers"] = "Lagen",
            ["TabExplorer"] = "Verkenner",
            ["StatusInitial"] = "Sleep een .dwg- / .dxf-bestand naar het venster of klik op Openen.",
            ["StatusLoading"] = "{0} laden...",
            ["StatusLoaded"] = "Geladen: {0} | Versie: {1} | {2}: {3} ({4} objecten){5}",
            ["StatusPaper"] = " | Papier: {0:F0}×{1:F0}",
            ["StatusLoadError"] = "Fout bij laden van bestand.",
            ["FileFilter"] = "CAD-tekeningen (*.dwg;*.dxf)|*.dwg;*.dxf|Alle bestanden (*.*)|*.*",
            ["UnsupportedTitle"] = "Niet-ondersteund formaat",
            ["UnsupportedMsg"] = "Alleen .dwg- en .dxf-bestanden worden ondersteund.",
            ["ErrorTitle"] = "Fout",
            ["ErrorOpenMsg"] = "Kan bestand niet openen:\n{0}",
            ["LayerFrozenSuffix"] = " (bevroren)",
            ["TreeHeader"] = "Tekeningkop",
            ["TreeDwgVersion"] = "DWG-versie: {0}",
            ["TreeUnits"] = "Eenheden: {0}",
            ["TreeLayouts"] = "Lay-outs ({0})",
            ["TreeLayoutItem"] = "{0} [{1}] – {2} objecten",
            ["TreeModelSpace"] = "ModelSpace ({0} objecten)",
            ["TreeBlocks"] = "Blokken ({0})",
            ["TreeBlockItem"] = "{0} ({1} objecten)",
            ["MeasureHint"] = "Meten: klik op 1e punt (rechtsklik = verschuiven / annuleren)",
            ["MeasureFinal"] = "Gemeten",
            ["MeasureLive"] = "Meten",
            ["ZoomLabel"] = "Zoom"
        },
        ["es"] = new()
        {
            ["AppTitle"] = "Visor DWG v5",
            ["BtnOpen"] = "📂 Abrir DWG / DXF",
            ["BtnZoomExtents"] = "🔍 Ver todo (Zoom Extensión)",
            ["BtnLightBg"] = "🌓 Fondo claro",
            ["ChkLineweights"] = "🖊 Grosores de línea (LWT)",
            ["ChkLinetypes"] = "┄ Tipos de línea",
            ["BtnMeasure"] = "📏 Medir (X / Y)",
            ["ChkSnap"] = "🧲 Referencia (Snap)",
            ["BtnClearMeasure"] = "✖ Borrar medición",
            ["LanguageTooltip"] = "Idioma de la interfaz",
            ["TabLayers"] = "Capas",
            ["TabExplorer"] = "Explorador",
            ["StatusInitial"] = "Arrastre un archivo .dwg / .dxf a la ventana o haga clic en Abrir.",
            ["StatusLoading"] = "Cargando {0}...",
            ["StatusLoaded"] = "Cargado: {0} | Versión: {1} | {2}: {3} ({4} entidades){5}",
            ["StatusPaper"] = " | Papel: {0:F0}×{1:F0}",
            ["StatusLoadError"] = "Error al cargar el archivo.",
            ["FileFilter"] = "Planos CAD (*.dwg;*.dxf)|*.dwg;*.dxf|Todos los archivos (*.*)|*.*",
            ["UnsupportedTitle"] = "Formato no compatible",
            ["UnsupportedMsg"] = "Solo se admiten archivos .dwg y .dxf.",
            ["ErrorTitle"] = "Error",
            ["ErrorOpenMsg"] = "No se pudo abrir el archivo:\n{0}",
            ["LayerFrozenSuffix"] = " (congelada)",
            ["TreeHeader"] = "Encabezado del dibujo",
            ["TreeDwgVersion"] = "Versión DWG: {0}",
            ["TreeUnits"] = "Unidades: {0}",
            ["TreeLayouts"] = "Presentaciones / Layouts ({0})",
            ["TreeLayoutItem"] = "{0} [{1}] – {2} entidades",
            ["TreeModelSpace"] = "ModelSpace ({0} entidades)",
            ["TreeBlocks"] = "Bloques ({0})",
            ["TreeBlockItem"] = "{0} ({1} entidades)",
            ["MeasureHint"] = "Medir: haga clic en el 1.er punto (clic derecho = mover / cancelar)",
            ["MeasureFinal"] = "Medido",
            ["MeasureLive"] = "Midiendo",
            ["ZoomLabel"] = "Zoom"
        }
    };

    public static string CurrentLanguage { get; private set; } = LoadSavedLanguage();

    public static void SetLanguage(string code)
    {
        if (!Strings.ContainsKey(code))
            code = DefaultLanguageCode;

        CurrentLanguage = code;
        SaveLanguage(code);
    }

    public static string Get(string key)
    {
        if (Strings.TryGetValue(CurrentLanguage, out var dict) && dict.TryGetValue(key, out var val))
            return val;
        if (Strings[DefaultLanguageCode].TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), args);
    }

    private static string LoadSavedLanguage()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string saved = File.ReadAllText(SettingsPath).Trim();
                if (Strings.ContainsKey(saved))
                    return saved;
            }
        }
        catch { }

        return DefaultLanguageCode;
    }

    private static void SaveLanguage(string code)
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, code);
        }
        catch { }
    }
}
