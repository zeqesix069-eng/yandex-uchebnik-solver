// AmbientParticleField.cs
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace YandexSolver
{
    public sealed class AmbientParticleField : FrameworkElement
    {
        private struct Particle
        {
            public double X;
            public double Y;
            public double Radius;
            public double Speed;
            public int Tone;
        }

        private readonly Particle[] particles = new Particle[48];
        private readonly Brush[] tones = { CreateBrush(38), CreateBrush(62), CreateBrush(105) };
        private readonly Stopwatch motion = new Stopwatch();
        private readonly DispatcherTimer timer;

        public AmbientParticleField()
        {
            var random = new Random(23);
            for (int i = 0; i < particles.Length; i++)
            {
                particles[i] = new Particle
                {
                    X = random.NextDouble(),
                    Y = random.NextDouble(),
                    Radius = 0.55 + random.NextDouble() * 1.12,
                    Speed = 3.5 + random.NextDouble() * 8.0,
                    Tone = i % 7 == 0 ? 2 : i % 3 == 0 ? 1 : 0
                };
            }

            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(42) };
            timer.Tick += (sender, e) => InvalidateVisual();
        }

        internal void SetAnimationEnabled(bool enabled)
        {
            if (enabled)
            {
                motion.Start();
                timer.Start();
            }
            else
            {
                timer.Stop();
                motion.Stop();
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 0 || height <= 0) return;

            double seconds = motion.Elapsed.TotalSeconds;
            foreach (Particle particle in particles)
            {
                double x = particle.X * width + Math.Sin(seconds * 0.36 + particle.Y * 12) * 5;
                double y = (particle.Y * height + seconds * particle.Speed) % height;
                drawingContext.DrawEllipse(tones[particle.Tone], null, new Point(x, y), particle.Radius, particle.Radius);
            }
        }

        private static Brush CreateBrush(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, 239, 237, 231));
            brush.Freeze();
            return brush;
        }
    }
}
