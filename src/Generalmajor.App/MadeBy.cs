using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Generalmajor.App;

/// <summary>The bottom row of About, as in Erlbon's other programs: "made by erlbon" on the left, the mark in the corner.</summary>
internal sealed class MadeBy : Border
{
    public const double Tall = 44;

    // Spoke-Sincere's art\erlbon\erlbon-solid-black.svg, in its 100 x 100 units: one outline.
    private static readonly Geometry mark = Geometry.Parse("M25,6.7 L75,6.7 96.5,44 91,50 96.5,56 75,93.3 63.5,93.3 63.5,79.3 67,79.3 80,57 63.5,57 63.5,43 80,43 67,20.7 56.5,20.7 "
        + "56.5,93.3 43.5,93.3 43.5,20.7 33,20.7 20,43 36.5,43 36.5,57 20,57 33,79.3 36.5,79.3 36.5,93.3 25,93.3 0,50 Z");

    public MadeBy(Action open)
    {
        (Height, Background, BorderBrush, BorderThickness, Padding) = (Tall, Theme.Slate, Theme.Line, new(0, 1, 0, 0), new(24, 0, 24, 0));
        var words = new LinkText("[made by erlbon]", _ => open(), ("made by erlbon", "")) { VerticalAlignment = VerticalAlignment.Center };
        // The mark has two forms only: black on light, white on dark.
        var picture = new Path { Data = mark, Fill = Theme.IsLight ? Brushes.Black : Brushes.White, Stretch = Stretch.Uniform, Width = 28, Height = 28, Cursor = Cursors.Hand };
        AutomationProperties.SetName(picture, "Made by erlbon");
        picture.MouseLeftButtonUp += (_, _) => open();
        DockPanel.SetDock(picture, Dock.Right);
        Child = new DockPanel { Children = { picture, words } };
    }
}
