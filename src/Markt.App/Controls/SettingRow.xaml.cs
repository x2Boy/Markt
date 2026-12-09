using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Markt.App.Controls;

/// <summary>Header, description and icon on the left; whatever you put inside the tag (a switch, a box, a button) on the right.</summary>
[ContentProperty(Name = nameof(Control))]
public sealed partial class SettingRow : UserControl
{
    public SettingRow()
    {
        InitializeComponent();
        Refresh();
    }

    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SettingRow), new PropertyMetadata("", (d, _) => ((SettingRow)d).Refresh()));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(SettingRow), new PropertyMetadata("", (d, _) => ((SettingRow)d).Refresh()));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SettingRow), new PropertyMetadata("", (d, _) => ((SettingRow)d).Refresh()));

    public static readonly DependencyProperty ControlProperty = DependencyProperty.Register(
        nameof(Control), typeof(object), typeof(SettingRow), new PropertyMetadata(null, (d, e) =>
        {
            if (((SettingRow)d).ControlHost is { } host) host.Content = e.NewValue;
        }));

    /// <summary>True for rows that sit on top of a picture: real frosted glass instead of a light tint.</summary>
    public static readonly DependencyProperty FrostedProperty = DependencyProperty.Register(
        nameof(Frosted), typeof(bool), typeof(SettingRow), new PropertyMetadata(false, (d, _) => ((SettingRow)d).Refresh()));

    public bool Frosted { get => (bool)GetValue(FrostedProperty); set => SetValue(FrostedProperty, value); }

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public object? Control { get => GetValue(ControlProperty); set => SetValue(ControlProperty, value); }

    private Microsoft.UI.Xaml.Media.ImageSource? _iconImage;

    /// <summary>Shows a small picture (such as the GitHub mark) in the icon's place; null brings the glyph back.</summary>
    public void SetIconImage(Microsoft.UI.Xaml.Media.ImageSource? image)
    {
        _iconImage = image;
        IconPicture.Source = image;
        Refresh();
    }

    private bool _glassApplied;
    private bool _hasPicture;

    /// <summary>Shows a round picture instead of the icon (null brings the icon back).</summary>
    public void SetPicture(Microsoft.UI.Xaml.Media.ImageSource? picture)
    {
        _hasPicture = picture is not null;
        PictureBrush.ImageSource = picture;
        Refresh();
    }

    private void Refresh()
    {
        if (HeaderView is null) return;   // properties can be set before the visual tree exists
        HeaderView.Text = Header;
        DescriptionView.Text = Description;
        DescriptionView.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
        FrostLayer.Visibility = Frosted ? Visibility.Visible : Visibility.Collapsed;
        GlassLayer.Visibility = Frosted ? Visibility.Visible : Visibility.Collapsed;
        BaseLayer.Visibility = Frosted ? Visibility.Collapsed : Visibility.Visible;
        if (Frosted && !_glassApplied)
        {
            _glassApplied = true;                       // once: the glass layer is only shown or hidden afterwards
            try { GlassCards.Apply(GlassLayer); }
            catch (Exception ex) { GlassCards.Report(ex); }   // never break the page over a visual effect; the tint alone remains
        }
        IconView.Glyph = Glyph;
        IconPicture.Visibility = !_hasPicture && _iconImage is not null ? Visibility.Visible : Visibility.Collapsed;
        IconView.Visibility = !_hasPicture && _iconImage is null && !string.IsNullOrEmpty(Glyph) ? Visibility.Visible : Visibility.Collapsed;
        PictureView.Visibility = _hasPicture ? Visibility.Visible : Visibility.Collapsed;
    }
}
