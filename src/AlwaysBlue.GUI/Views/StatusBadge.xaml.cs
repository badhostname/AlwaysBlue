using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AlwaysBlue.Services;

namespace AlwaysBlue.Views;

public partial class StatusBadge : UserControl
{
    private bool _ownToolTip;

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusBadge), new PropertyMetadata(null, (d, _) => ((StatusBadge)d).Update()));

    /// <summary>The tone, when it is not the one the word implies (StatusTones.For).</summary>
    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(nameof(Tone), typeof(StatusTone?), typeof(StatusBadge), new PropertyMetadata(null, (d, _) => ((StatusBadge)d).Update()));

    public static readonly DependencyProperty CompactProperty =
        DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(StatusBadge), new PropertyMetadata(false, (d, _) => ((StatusBadge)d).Update()));

    public StatusBadge()
    {
        InitializeComponent();
        // Defaults that never beat an alignment set where the badge is used (an icon's corner).
        SetCurrentValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        SetCurrentValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        Update();
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public StatusTone? Tone
    {
        get => (StatusTone?)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    /// <summary>A round dot with the glyph only (an icon's corner, a nav bubble); the word becomes the tooltip.</summary>
    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    /// <summary>The tone in effect: Tone when set, else the word's.</summary>
    public StatusTone EffectiveTone => Tone ?? StatusTones.For(Text);

    private void Update()
    {
        var tone = EffectiveTone;
        Pill.SetResourceReference(Border.BackgroundProperty, StatusTones.BackgroundKey(tone));
        GlyphText.SetResourceReference(TextBlock.ForegroundProperty, StatusTones.ForegroundKey(tone));
        CompactGlyph.SetResourceReference(InkCenteredText.ForegroundProperty, StatusTones.ForegroundKey(tone));
        CompactGlyph.Text = StatusTones.Glyph(tone);
        WordText.SetResourceReference(TextBlock.ForegroundProperty, StatusTones.ForegroundKey(tone));
        GlyphText.Text = StatusTones.Glyph(tone);
        WordText.Text = Text ?? "";
        AutomationProperties.SetName(this, Text ?? tone.ToString());
        // The pill, not the control: a Visibility binding on the control (InCatalog) must keep working.
        Pill.Visibility = string.IsNullOrWhiteSpace(Text) && Tone is null ? Visibility.Collapsed : Visibility.Visible;
        if (Compact)
        {
            WordRow.Visibility = Visibility.Collapsed;
            CompactGlyph.Visibility = Visibility.Visible;
            Pill.Width = Pill.Height = 12;
            Pill.CornerRadius = new CornerRadius(6);
            Pill.Padding = new Thickness(0);
            Pill.SetResourceReference(Border.BorderBrushProperty, "AppBgBrush");
            Pill.BorderThickness = new Thickness(1);
            // The word becomes the tooltip, unless the caller gave one.
            if (_ownToolTip || ReadLocalValue(ToolTipProperty) == DependencyProperty.UnsetValue)
            {
                ToolTip = Text;
                _ownToolTip = true;
            }
        }
        else
        {
            WordRow.Visibility = Visibility.Visible;
            CompactGlyph.Visibility = Visibility.Collapsed;
            Pill.Width = Pill.Height = double.NaN;
            Pill.CornerRadius = new CornerRadius(3);
            Pill.Padding = new Thickness(5, 1, 6, 1);
            Pill.BorderThickness = new Thickness(0);
        }
    }
}
