using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Gaugee;

/// <summary>
/// Point d'un agent. Au travail, une onde s'en échappe toutes les 1,5 seconde ; en attente, ou si Windows est réglé sans
/// animations, il reste fixe. L'onde déborde du point sans changer la mise en page, et s'arrête quand il n'est plus à l'écran.
/// </summary>
sealed class AgentDot : FrameworkElement
{
    /// <summary>Avancée de l'onde, de 0 à 1 ; 0 = pas d'onde.</summary>
    internal static readonly DependencyProperty WaveProperty = DependencyProperty.Register("Wave", typeof(double), typeof(AgentDot),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    internal double Wave => (double)GetValue(WaveProperty);

    public AgentDot()
    {
        IsVisibleChanged += (_, _) => Animate();
        DataContextChanged += (_, _) => { InvalidateVisual(); Animate(); };
    }

    void Animate()
    {
        if (!IsVisible || DataContext is not Agent { Waiting: false } || !SystemParameters.ClientAreaAnimation) { BeginAnimation(WaveProperty, null); return; }
        var wave = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.5)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(wave, 30);
        BeginAnimation(WaveProperty, wave);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (DataContext is not Agent agent) return;
        var (center, radius) = (new Point(ActualWidth / 2, ActualHeight / 2), ActualWidth / 2);
        if (Wave > 0)
        {
            drawing.PushOpacity(0.7 * (1 - Wave));
            drawing.DrawEllipse(agent.Color, null, center, radius * (1 + 1.2 * Wave), radius * (1 + 1.2 * Wave));
            drawing.Pop();
        }
        drawing.DrawEllipse(agent.Color, null, center, radius, radius);
    }
}
