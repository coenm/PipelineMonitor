namespace PipelineMonitor.Desktop;

using System.Windows;
using System.Windows.Media;

public static class Theme
{
    public static void Apply(ResourceDictionary resources, bool dark)
    {
        Set(resources, "CanvasBrush", dark ? "#10151D" : "#F1F4F8");
        Set(resources, "SurfaceBrush", dark ? "#181F2A" : "#FFFFFF");
        Set(resources, "RaisedBrush", dark ? "#202A38" : "#E9EEF5");
        Set(resources, "LineBrush", dark ? "#303B4B" : "#CBD5E1");
        Set(resources, "TextBrush", dark ? "#EFF4FA" : "#192B40");
        Set(resources, "MutedBrush", dark ? "#A1B0C4" : "#56667C");
        Set(resources, "AccentBrush", dark ? "#73DFBA" : "#177556");
        Set(resources, "AccentSurfaceBrush", dark ? "#163D35" : "#D9F4E9");
        Set(resources, "BlueBrush", dark ? "#88B8FF" : "#265FAB");
        Set(resources, "AmberBrush", dark ? "#F5C56E" : "#916009");
        Set(resources, "RedBrush", dark ? "#FF9098" : "#B82E41");
        Set(resources, "SelectionBrush", dark ? "#1B3033" : "#EBF8F2");
    }

    private static void Set(ResourceDictionary resources, string key, string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        resources[key] = brush;
    }
}
