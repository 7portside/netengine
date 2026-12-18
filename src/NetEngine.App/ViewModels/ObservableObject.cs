using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace NetEngine.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public static class UiTheme
{
    public static readonly Brush Text = Make("#F1F5FB");
    public static readonly Brush TextSecondary = Make("#A9B8D0");
    public static readonly Brush Muted = Make("#71829D");
    public static readonly Brush Accent = Make("#38BDF8");
    public static readonly Brush Cyan = Make("#22D3EE");
    public static readonly Brush Violet = Make("#818CF8");
    public static readonly Brush Green = Make("#34D399");
    public static readonly Brush Amber = Make("#FBBF24");
    public static readonly Brush Red = Make("#F87171");
    public static readonly Brush GreenSoft = Make("#183A37");
    public static readonly Brush GreenBorder = Make("#1F5D52");
    public static readonly Brush AmberSoft = Make("#3B3018");
    public static readonly Brush AmberBorder = Make("#6B5520");
    public static readonly Brush RedSoft = Make("#3A1E24");
    public static readonly Brush RedBorder = Make("#6E3038");
    public static readonly Brush AccentSoft = Make("#122B43");
    public static readonly Brush AccentBorder = Make("#1D4B6B");
    public static readonly Brush VioletSoft = Make("#241F4A");
    public static readonly Brush VioletBorder = Make("#3D367A");
    public static readonly Brush Surface3 = Make("#1B2740");
    public static readonly Brush MutedSoft = Make("#172033");
    public static readonly Brush MutedBorder = Make("#2A3852");
    public static readonly Brush Transparent = Brushes.Transparent;

    public static Brush Make(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
