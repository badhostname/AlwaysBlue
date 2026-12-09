// AlwaysBlue: a list | preview divider that remembers where it was left.
// Set PaneSplit.Key on a GridSplitter that sits in its own column between two
// star columns. The share of the right pane is kept in layout.json next to
// settings.json (not in settings.json: the Settings view saves its own copy of
// that file and would drop a value written behind its back). Double-click the
// divider to put it back where the view's XAML has it.
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AlwaysBlue.Services;

namespace AlwaysBlue.Helpers;

public static class PaneSplit
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(PaneSplit), new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject d) => (string?)d.GetValue(KeyProperty);
    public static void SetKey(DependencyObject d, string? value) => d.SetValue(KeyProperty, value);

    // The XAML widths, kept per splitter for the double-click reset.
    private static readonly DependencyProperty DefaultsProperty = DependencyProperty.RegisterAttached(
        "Defaults", typeof(GridLength[]), typeof(PaneSplit));

    private static readonly object Gate = new();
    private static Dictionary<string, double>? _shares;

    /// <summary>Where the shares are kept. Tests point it at a scratch file.</summary>
    public static string StorePath { get; set; } =
        Path.Combine(Path.GetDirectoryName(PlatformConfig.SettingsPath) ?? PlatformConfig.AlwaysBlueRoot, "layout.json");

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not GridSplitter splitter) return;
        splitter.Loaded -= Splitter_Loaded;
        splitter.DragCompleted -= Splitter_DragCompleted;
        splitter.MouseDoubleClick -= Splitter_DoubleClick;
        if (e.NewValue is not string) return;
        splitter.Loaded += Splitter_Loaded;
        splitter.DragCompleted += Splitter_DragCompleted;
        splitter.MouseDoubleClick += Splitter_DoubleClick;
    }

    private static bool TryColumns(GridSplitter splitter, out ColumnDefinition left, out ColumnDefinition right)
    {
        left = right = null!;
        if (splitter.Parent is not Grid grid) return false;
        var i = Grid.GetColumn(splitter);
        if (i < 1 || i + 1 >= grid.ColumnDefinitions.Count) return false;
        left = grid.ColumnDefinitions[i - 1];
        right = grid.ColumnDefinitions[i + 1];
        return true;
    }

    private static void Splitter_Loaded(object sender, RoutedEventArgs e)
    {
        var splitter = (GridSplitter)sender;
        if (!TryColumns(splitter, out var left, out var right)) return;
        if (splitter.GetValue(DefaultsProperty) is null)
            splitter.SetValue(DefaultsProperty, new[] { left.Width, right.Width });
        if (GetKey(splitter) is { } key && Load().TryGetValue(key, out var share))
            Apply(left, right, share);
    }

    private static void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        var splitter = (GridSplitter)sender;
        if (GetKey(splitter) is not { } key || !TryColumns(splitter, out var left, out var right)) return;
        var total = left.ActualWidth + right.ActualWidth;
        if (total <= 0) return;
        Save(key, right.ActualWidth / total);
    }

    private static void Splitter_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var splitter = (GridSplitter)sender;
        if (splitter.GetValue(DefaultsProperty) is not GridLength[] defaults || !TryColumns(splitter, out var left, out var right)) return;
        left.Width = defaults[0];
        right.Width = defaults[1];
        if (GetKey(splitter) is { } key) Forget(key);
        e.Handled = true;
    }

    /// <summary>Sets the two columns to star widths that give the right pane <paramref name="share"/> of the room.</summary>
    internal static void Apply(ColumnDefinition left, ColumnDefinition right, double share)
    {
        if (double.IsNaN(share) || share <= 0.05 || share >= 0.95) return;
        left.Width = new GridLength(1 - share, GridUnitType.Star);
        right.Width = new GridLength(share, GridUnitType.Star);
    }

    private static Dictionary<string, double> Load()
    {
        lock (Gate)
        {
            if (_shares is not null) return _shares;
            _shares = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(StorePath))
                {
                    var read = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(StorePath));
                    if (read is not null)
                        foreach (var (k, v) in read) _shares[k] = v;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"PaneSplit: layout.json is unreadable ({ex.Message}); using the default dividers");
            }
            return _shares;
        }
    }

    private static void Save(string key, double share)
    {
        lock (Gate) { Load()[key] = Math.Round(share, 4); Write(); }
    }

    private static void Forget(string key)
    {
        lock (Gate) { if (Load().Remove(key)) Write(); }
    }

    private static void Write()
    {
        try { AtomicFile.WriteAllText(StorePath, JsonSerializer.Serialize(_shares, JsonDefaults.Pretty)); }
        catch (Exception ex) { AppLogger.Warn($"PaneSplit: could not save layout.json ({ex.Message})"); }
    }

    /// <summary>Drops the cached shares so the next Load reads the file again (tests).</summary>
    internal static void Reset()
    {
        lock (Gate) _shares = null;
    }
}
