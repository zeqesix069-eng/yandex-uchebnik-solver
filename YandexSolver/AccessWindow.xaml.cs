// AccessWindow.xaml.cs
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace YandexSolver
{
    public partial class AccessWindow : Window
    {
        private readonly string accessKey;

        public AccessWindow()
        {
            using (var reader = new StreamReader(typeof(AccessWindow).Assembly.GetManifestResourceStream("access-key.txt")))
            {
                accessKey = reader.ReadToEnd().Trim();
            }

            InitializeComponent();
            Rect workArea = SystemParameters.WorkArea;
            Width = Math.Min(Width, workArea.Width);
            Height = Math.Min(Height, workArea.Height);
            Loaded += AccessWindow_Loaded;
        }

        private void AccessWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!SystemParameters.ClientAreaAnimation) return;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(720);
            var offset = new TranslateTransform();
            HeroTitle.RenderTransform = offset;
            HeroTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, duration) { EasingFunction = ease });
            Particles.SetAnimationEnabled(WindowState != WindowState.Minimized);
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (IsLoaded)
                Particles.SetAnimationEnabled(SystemParameters.ClientAreaAnimation && WindowState != WindowState.Minimized);
        }

        protected override void OnClosed(EventArgs e)
        {
            Particles.SetAnimationEnabled(false);
            base.OnClosed(e);
        }

        private void Unlock_Click(object sender, RoutedEventArgs e)
        {
            if (accessKey.Length != 0 && string.Equals(AccessKeyBox.Password.Trim(), accessKey, StringComparison.Ordinal))
            {
                DialogResult = true;
                return;
            }

            ErrorText.Visibility = Visibility.Visible;
            AccessKeyBox.Focus();
            AccessKeyBox.SelectAll();
        }

        private void AccessKey_Changed(object sender, RoutedEventArgs e)
        {
            ErrorText.Visibility = Visibility.Hidden;
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }
    }
}
