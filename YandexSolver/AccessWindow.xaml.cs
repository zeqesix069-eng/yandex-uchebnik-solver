// AccessWindow.xaml.cs
using System;
using System.IO;
using System.Windows;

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
    }
}
