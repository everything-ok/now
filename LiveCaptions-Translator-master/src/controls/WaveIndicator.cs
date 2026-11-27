using System;
using System.Windows;
using System.Windows.Media;

namespace LiveCaptionsTranslator.controls
{
    /// <summary>
    /// The liquid glass indicator that shows that the speech recognizer is
    /// listening.
    ///
    /// The effect is built from four layers:
    ///
    ///   1. an outer halo that breathes in and out,
    ///   2. a translucent glass sphere that gives the ball its wet,
    ///      liquid-glass look,
    ///   3. two counter-rotating "liquid" arcs whose opacity is
    ///      modulated by a travelling sine wave, so the highlight appears
    ///      to flow around the ball instead of just rotating rigidly,
    ///   4. a bright core that pulses with the recognizer's activity.
    ///
    /// Everything is animated through a CompositionTarget callback, so the
    /// animation keeps running even while the dispatcher is busy
    /// translating.
    /// </summary>
    public class WaveIndicator : FrameworkElement
    {
        private const double BaseRadius = 42.0;

        private double phase;
        private double rotation;
        private bool animating;

        /// <summary>
        /// The colour of the liquid.
        /// </summary>
        public Brush? WaveBrush
        {
            get => waveBrush;
            set
            {
                waveBrush = value;
                InvalidateVisual();
            }
        }

        private Brush? waveBrush = Brushes.White;

        /// <summary>
        /// Speed of the flowing effect, in cycles per second.
        /// </summary>
        public double CyclesPerSecond { get; set; } = 0.9;

        public WaveIndicator()
        {
            Loaded += (s, e) => Start();
            Unloaded += (s, e) => Stop();

            // A collapsed element never loads, so the animation would
            // never start. The visibility change is therefore watched as
            // well.
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible)
                    Start();
                else
                    Stop();
            };
        }

        /// <summary>
        /// Reports the size the element wants.
        ///
        /// <see cref="FrameworkElement"/> has no layout logic of its own:
        /// without this the element would be measured with a size of zero
        /// and nothing would ever be drawn.
        /// </summary>
        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width)
                ? BaseRadius * 2
                : availableSize.Width;
            double height = double.IsInfinity(availableSize.Height)
                ? BaseRadius * 2
                : availableSize.Height;

            return new Size(width, height);
        }

        /// <summary>
        /// Gives the element the size of the layout slot it was given.
        /// </summary>
        protected override Size ArrangeOverride(Size finalSize) => finalSize;

        private void Start()
        {
            if (animating)
                return;
            animating = true;
            CompositionTarget.Rendering += OnRendering;
        }

        private void Stop()
        {
            animating = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!animating)
                return;

            phase += CyclesPerSecond / 60.0;
            if (phase > 1.0)
                phase -= 1.0;

            rotation = (rotation + 1.6) % 360.0;

            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0)
                return;

            Brush liquid = waveBrush ?? Brushes.White;
            double cx = w / 2.0;
            double cy = h / 2.0;
            double radius = Math.Min(w, h) / 2.0;

            // The breathing of the whole glow: the recognizer's activity
            // is what makes the ball pulse.
            double breathe = 0.5 + 0.5 * Math.Sin(phase * 2.0 * Math.PI);

            // 1. The soft halo behind everything. It is transparent in the
            //    middle so the blue of the ball stays visible.
            var haloBrush = new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(0, 120, 190, 255), 0.0),
                    new GradientStop(Color.FromArgb((byte)(45 + 55 * breathe), 130, 200, 255), 0.72),
                    new GradientStop(Color.FromArgb((byte)(20 + 30 * breathe), 90, 150, 255), 0.88),
                    new GradientStop(Color.FromArgb(0, 90, 150, 255), 1.0),
                ],
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
            };

            dc.DrawEllipse(haloBrush, null, new Point(cx, cy), radius, radius);

            // 2. The glass sphere. A translucent white dome with a bright
            //    rim gives the ball its wet, liquid-glass appearance.
            double glassRadius = radius * 0.82;
            var glassBrush = new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(30 + 30 * breathe), 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb((byte)(12 + 16 * breathe), 220, 240, 255), 0.60),
                    new GradientStop(Color.FromArgb((byte)(8 + 14 * breathe), 160, 200, 255), 0.90),
                    new GradientStop(Color.FromArgb((byte)(120 + 80 * breathe), 255, 255, 255), 1.0),
                ],
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.38, 0.32),
                RadiusX = 0.62,
                RadiusY = 0.62,
            };

            dc.DrawEllipse(glassBrush, null, new Point(cx, cy), glassRadius, glassRadius);

            // 3. The flowing liquid arcs. Two of them rotate in opposite
            //    directions, and their opacity is modulated by a travelling
            //    wave, so the highlight seems to slide along the ring.
            DrawLiquidArc(dc, liquid, cx, cy, radius * 0.74, rotation,
                phase, 1.0, 3.6);
            DrawLiquidArc(dc, liquid, cx, cy, radius * 0.90, -rotation * 0.7,
                phase + 0.5, 0.70, 2.6);

            // 4. The specular highlight in the upper left: this is what
            //    really sells the "glass" look.
            var specBrush = new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(110 + 50 * breathe), 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0),
                ],
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
            };

            dc.DrawEllipse(specBrush, null,
                new Point(cx - radius * 0.32, cy - radius * 0.36),
                radius * 0.26, radius * 0.19);

            // 5. The bright core in the middle, pulsing with the activity.
            double coreRadius = radius * (0.13 + 0.05 * breathe);
            var coreBrush = new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(190 + 50 * breathe), 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb((byte)(45 + 45 * breathe), 220, 240, 255), 0.55),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0),
                ],
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
            };

            dc.DrawEllipse(coreBrush, null, new Point(cx, cy), coreRadius, coreRadius);
        }

        /// <summary>
        /// Draws one arc of the liquid ring.
        ///
        /// The arc is drawn as a series of short segments whose opacity
        /// follows a travelling sine wave. That is what gives the effect
        /// its flowing look: the bright part of the ring moves along it
        /// while the ring itself rotates.
        /// </summary>
        private void DrawLiquidArc(
            DrawingContext dc,
            Brush liquid,
            double cx,
            double cy,
            double radius,
            double rotation,
            double phase,
            double intensity,
            double thickness)
        {
            const int Segments = 64;

            double sweep = 170.0;   // degrees of the visible arc
            double startAngle = rotation - sweep / 2.0;

            var pen = new Pen(liquid, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };

            for (int i = 0; i < Segments; i++)
            {
                double t = (double)i / (Segments - 1);

                // The travelling wave: the peak moves along the arc.
                double wave = Math.Sin((t * 2.6 - phase * 2.0 * Math.PI) * Math.PI);

                // Map the wave to 0..1 and shape it so that only the
                // bright part is really visible.
                double level = (wave + 1.0) / 2.0;
                level = level * level * (3.0 - 2.0 * level);

                // Fade the ends of the arc out.
                double edge = Math.Sin(t * Math.PI);
                level *= edge * edge;

                byte alpha = (byte)Math.Clamp(level * 245.0 * intensity, 0, 255);
                if (alpha < 6)
                    continue;

                pen.Brush = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));

                double a0 = (startAngle + t * sweep) * Math.PI / 180.0;
                double a1 = (startAngle + (t + 1.0 / Segments) * sweep) * Math.PI / 180.0;

                var p0 = new Point(cx + radius * Math.Cos(a0), cy + radius * Math.Sin(a0));
                var p1 = new Point(cx + radius * Math.Cos(a1), cy + radius * Math.Sin(a1));

                dc.DrawLine(pen, p0, p1);
            }
        }
    }
}
