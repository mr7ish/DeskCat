using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DeskCraft.Services;

// Animate instance properties; theme brushes remain shared and unmodified.
public static class ControlTransitions
{
    public static readonly DependencyProperty OpacityProperty = DependencyProperty.RegisterAttached(
        "Opacity", typeof(double), typeof(ControlTransitions), new PropertyMetadata(1d, OnOpacityChanged));
    public static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached(
        "Offset", typeof(double), typeof(ControlTransitions), new PropertyMetadata(0d, OnOffsetChanged));
    public static readonly DependencyProperty AngleProperty = DependencyProperty.RegisterAttached(
        "Angle", typeof(double), typeof(ControlTransitions), new PropertyMetadata(0d, OnAngleChanged));

    public static double GetOpacity(DependencyObject target) => (double)target.GetValue(OpacityProperty);
    public static void SetOpacity(DependencyObject target, double value) => target.SetValue(OpacityProperty, value);
    public static double GetOffset(DependencyObject target) => (double)target.GetValue(OffsetProperty);
    public static void SetOffset(DependencyObject target, double value) => target.SetValue(OffsetProperty, value);
    public static double GetAngle(DependencyObject target) => (double)target.GetValue(AngleProperty);
    public static void SetAngle(DependencyObject target, double value) => target.SetValue(AngleProperty, value);

    private static void OnAngleChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (element.RenderTransform is not RotateTransform rotation)
            element.RenderTransform = rotation = new RotateTransform();
        double angle = (double)args.NewValue;
        var animation = Animation(element, angle);
        if (animation != null) animation.From = rotation.Angle;
        rotation.Angle = angle;
        rotation.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    private static DoubleAnimation? Animation(FrameworkElement element, double value) =>
        element.IsLoaded && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(value, TimeSpan.FromMilliseconds(170))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }
            : null;

    private static void OnOpacityChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        double value = (double)args.NewValue;
        var animation = Animation(element, value);
        if (animation != null) animation.From = element.Opacity;
        if (animation == null) element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = value;
        if (animation != null) element.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    private static void OnOffsetChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (element.RenderTransform is not TranslateTransform transform)
            element.RenderTransform = transform = new TranslateTransform();
        double value = (double)args.NewValue;
        var animation = Animation(element, value);
        if (animation != null) animation.From = transform.X;
        if (animation == null) transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.X = value;
        if (animation != null) transform.BeginAnimation(TranslateTransform.XProperty, animation);
    }
}
