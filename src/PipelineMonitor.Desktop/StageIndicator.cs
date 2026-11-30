namespace PipelineMonitor.Desktop;

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PipelineMonitor.Desktop.ViewModels;

public sealed class StageIndicator : Control
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(StageIndicator),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender),
        value => value is double progress && double.IsFinite(progress) && progress is >= 0 and <= 1);

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(RunState), typeof(StageIndicator),
        new FrameworkPropertyMetadata(RunState.Queued, FrameworkPropertyMetadataOptions.AffectsRender, OnAnimationConditionChanged));

    public static readonly DependencyProperty IsPausedProperty = DependencyProperty.Register(
        nameof(IsPaused), typeof(bool), typeof(StageIndicator),
        new PropertyMetadata(false, OnAnimationConditionChanged));

    public static readonly DependencyProperty WavePhaseProperty = DependencyProperty.Register(
        nameof(WavePhase), typeof(double), typeof(StageIndicator),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public StageIndicator()
    {
        Focusable = false;
        IsHitTestVisible = false;
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => StopAnimation();
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public RunState State
    {
        get => (RunState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public bool IsPaused
    {
        get => (bool)GetValue(IsPausedProperty);
        set => SetValue(IsPausedProperty, value);
    }

    public double WavePhase => (double)GetValue(WavePhaseProperty);

    private bool IsActive => State is RunState.Running or RunState.WaitingForApproval;

    private static void OnAnimationConditionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StageIndicator)sender).UpdateAnimation();

    private void UpdateAnimation()
    {
        bool animate = IsLoaded && IsVisible && IsActive && !IsPaused;
        if (animate == HasAnimatedProperties)
        {
            return;
        }
        if (!animate)
        {
            StopAnimation();
            return;
        }
        BeginAnimation(WavePhaseProperty, new DoubleAnimation(WavePhase, WavePhase + Math.Tau, TimeSpan.FromSeconds(2.4))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    private void StopAnimation()
    {
        double phase = WavePhase;
        BeginAnimation(WavePhaseProperty, null);
        SetCurrentValue(WavePhaseProperty, phase % Math.Tau);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double radius = Math.Min(ActualWidth, ActualHeight) / 2 - 1;
        if (radius <= 2)
        {
            return;
        }
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        if (State is RunState.Succeeded or RunState.Cancelled)
        {
            drawing.DrawEllipse(Foreground, null, center, radius, radius);
            return;
        }

        drawing.DrawEllipse(Background, new Pen(IsActive ? BorderBrush : Foreground, 1.5), center, radius, radius);
        if (!IsActive)
        {
            if (State is RunState.Failed or RunState.SucceededWithIssues)
            {
                drawing.DrawEllipse(Foreground, null, center, radius * 0.6, radius * 0.6);
            }
            return;
        }

        var progressPen = new Pen(Foreground, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (Progress >= 1)
        {
            drawing.DrawEllipse(null, progressPen, center, radius, radius);
        }
        else if (Progress > 0)
        {
            double angle = Math.Tau * Progress;
            var arc = new StreamGeometry();
            using (StreamGeometryContext context = arc.Open())
            {
                context.BeginFigure(new Point(center.X, center.Y - radius), false, false);
                context.ArcTo(new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)),
                    new Size(radius, radius), 0, Progress > 0.5, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            drawing.DrawGeometry(null, progressPen, arc);
        }

        double innerRadius = radius - 2.5;
        drawing.PushClip(new EllipseGeometry(center, innerRadius, innerRadius));
        DrawWave(drawing, center, innerRadius, WavePhase + Math.PI / 2, 0.3);
        DrawWave(drawing, center, innerRadius, -WavePhase, 0.75);
        drawing.Pop();
    }

    private void DrawWave(DrawingContext drawing, Point center, double radius, double phase, double opacity)
    {
        double left = center.X - radius;
        double bottom = center.Y + radius;
        // Keep activity visible before the first job finishes; the outer arc shows exact progress.
        double level = bottom - 2 * radius * Math.Clamp(Progress, 0.15, 0.85);
        var wave = new StreamGeometry();
        using (StreamGeometryContext context = wave.Open())
        {
            context.BeginFigure(new Point(left, bottom), true, true);
            for (int step = 0; step <= 32; step++)
            {
                double fraction = step / 32.0;
                context.LineTo(new Point(left + fraction * 2 * radius,
                    level + 1.6 * Math.Sin(fraction * Math.Tau + phase)), true, false);
            }
            context.LineTo(new Point(center.X + radius, bottom), true, false);
        }
        wave.Freeze();
        drawing.PushOpacity(opacity);
        drawing.DrawGeometry(Foreground, null, wave);
        drawing.Pop();
    }
}
