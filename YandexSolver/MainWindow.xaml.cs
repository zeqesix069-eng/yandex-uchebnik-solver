using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    public partial class MainWindow : Window
    {
        private const int HotkeyId = 9001;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint VkH = 0x48;
        private const int WmHotkey = 0x0312;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private HwndSource _hwndSource;
        private static readonly Brush NeutralDot = CreateBrush("#71717A");
        private static readonly Brush LoadingDot = CreateBrush("#F59E0B");
        private static readonly Brush SuccessDot = CreateBrush("#22C55E");
        private static readonly Brush ErrorDot = CreateBrush("#EF4444");

        private readonly CdpClient _cdp = new CdpClient();
        private AppSettings _settings;
        private CancellationTokenSource _runCts;
        private bool _isKeyVisible;
        private bool _suppressUiEvents;
        private TaskCompletionSource<bool> _pendingConfirmation;
        private ApiDiagnostic _lastDiagnostic;
        private ReleaseClient _latestRelease;
        private int _requestId;
        private bool _hasSummary;
        private bool _isReading;
        private bool _fadingLayout;
        private bool _isClosing;
        private bool _closeReady;

        public MainWindow()
        {
            InitializeComponent();
            Rect workArea = SystemParameters.WorkArea;
            Width = Math.Min(Width, workArea.Width);
            Height = Math.Min(Height, workArea.Height);
            StateChanged += MainWindow_StateChanged;
            WorkspaceParticles.IsVisibleChanged += (sender, args) => UpdateWorkspaceMotion();
            SourceInitialized += MainWindow_SourceInitialized;
            ApplySettingsToUi(AppSettings.Load());
            VersionText.Text = "Установлена: " + ReleaseClient.InstalledVersion.ToString(3) + " · Доступная: не проверена";
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
                UpdateBossHotkey();
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
            {
                if (IsVisible)
                {
                    Hide();
                }
                else
                {
                    Show();
                    Activate();
                }
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void UpdateBossHotkey()
        {
            if (_hwndSource == null)
            {
                return;
            }
            IntPtr handle = _hwndSource.Handle;
            UnregisterHotKey(handle, HotkeyId);
            if (_settings != null && _settings.BossHotkeyEnabled)
            {
                RegisterHotKey(handle, HotkeyId, ModControl | ModShift, VkH);
            }
        }

        private static Brush CreateBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        private static void SelectComboByContent(ComboBox combo, string value)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(Convert.ToString(item.Content), value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0)
            {
                combo.SelectedIndex = 0;
            }
        }

        private static string GetSelectedComboText(ComboBox combo, string fallback)
        {
            var selected = combo.SelectedItem as ComboBoxItem;
            return selected != null ? Convert.ToString(selected.Content) : fallback;
        }

        private void ApplySettingsToUi(AppSettings loaded)
        {
            _settings = loaded;
            _suppressUiEvents = true;
            SelectComboByContent(ProviderCombo, _settings.Provider);
            DesignCombo.SelectedIndex = _settings.UseFadingLayout ? 0 : 1;
            SelectComboByContent(ThemeCombo, _settings.Theme);
            SelectComboByContent(AccentCombo, _settings.Accent);
            SelectComboByContent(CornerCombo, _settings.CornerStyle);
            OpacitySlider.Value = _settings.WindowOpacity;
            OpacityValueText.Text = Math.Round(_settings.WindowOpacity * 100) + "%";
            _suppressUiEvents = false;

            BaseUrlBox.Text = _settings.BaseUrl;
            ModelBox.Text = _settings.Model;
            ApiKeyPasswordBox.Password = _settings.ApiKey;
            ApiKeyPlainBox.Text = _settings.ApiKey;
            TempSlider.Value = _settings.Temperature;
            TempValueText.Text = _settings.Temperature.ToString("0.00", CultureInfo.InvariantCulture);
            SystemPromptBox.Text = _settings.CustomSystemPrompt;

            CdpPortBox.Text = _settings.CdpPort.ToString(CultureInfo.InvariantCulture);
            SubmitDelayBox.Text = _settings.SubmitDelayMs.ToString(CultureInfo.InvariantCulture);
            StepDelayBox.Text = _settings.StepDelayMs.ToString(CultureInfo.InvariantCulture);
            MaxStepsBox.Text = _settings.MaxSteps.ToString(CultureInfo.InvariantCulture);
            AutoAdvanceCheck.IsChecked = _settings.AutoAdvance;
            SkipTheoryCheck.IsChecked = _settings.SkipTheory;
            RetryOnWrongCheck.IsChecked = _settings.RetryOnWrong;
            ConfirmActionsCheck.IsChecked = _settings.ConfirmActions;
            PortableModeCheck.IsChecked = _settings.PortableMode;
            BossHotkeyCheck.IsChecked = _settings.BossHotkeyEnabled;
            SchoolCodeBox.Text = _settings.SchoolCode;
            StudentLoginBox.Text = _settings.StudentLogin;

            ApplySelectedAppearance();
            UpdateBossHotkey();
        }

        private void ReadSettingsFromUi()
        {
            _settings.Provider = GetSelectedComboText(ProviderCombo, "OpenRouter");
            _settings.UseFadingLayout = DesignCombo.SelectedIndex == 0;
            _settings.Theme = GetSelectedComboText(ThemeCombo, "Dark (Slate)");
            _settings.Accent = GetSelectedComboText(AccentCombo, "Синий");
            _settings.CornerStyle = GetSelectedComboText(CornerCombo, "Стандарт");
            _settings.WindowOpacity = Math.Round(OpacitySlider.Value, 2);

            _settings.BaseUrl = BaseUrlBox.Text.Trim();
            _settings.Model = ModelBox.Text.Trim();
            _settings.ApiKey = _isKeyVisible ? ApiKeyPlainBox.Text.Trim() : ApiKeyPasswordBox.Password.Trim();
            _settings.Temperature = Math.Round(TempSlider.Value, 2);
            _settings.CustomSystemPrompt = SystemPromptBox.Text.Trim();

            _settings.CdpPort = ParseClampedInt(CdpPortBox.Text, 9222, 1, 65535);
            _settings.SubmitDelayMs = ParseClampedInt(SubmitDelayBox.Text, 700, 0, 30000);
            _settings.StepDelayMs = ParseClampedInt(StepDelayBox.Text, 1500, 200, 30000);
            _settings.MaxSteps = ParseClampedInt(MaxStepsBox.Text, 30, 1, 500);
            _settings.AutoAdvance = AutoAdvanceCheck.IsChecked == true;
            _settings.SkipTheory = SkipTheoryCheck.IsChecked == true;
            _settings.RetryOnWrong = RetryOnWrongCheck.IsChecked == true;
            _settings.ConfirmActions = ConfirmActionsCheck.IsChecked == true;
            _settings.PortableMode = PortableModeCheck.IsChecked == true;
            _settings.BossHotkeyEnabled = BossHotkeyCheck.IsChecked == true;
            _settings.SchoolCode = SchoolCodeBox.Text.Trim();
            _settings.StudentLogin = StudentLoginBox.Text.Trim();
        }

        private static int ParseClampedInt(string text, int fallback, int min, int max)
        {
            int parsed;
            if (!int.TryParse((text ?? string.Empty).Trim(), out parsed))
            {
                return fallback;
            }
            if (parsed < min) return min;
            if (parsed > max) return max;
            return parsed;
        }

        private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged) UpdateShellLayout(e.NewSize.Width);
        }

        private void UpdateShellLayout(double width)
        {
            bool compactNavigation = width < (_fadingLayout ? 820 : 970);
            RailColumn.Width = new GridLength(_fadingLayout ? 0 : compactNavigation ? 74 : 202);
            Resources["NavLabelVisibility"] = compactNavigation ? Visibility.Collapsed : Visibility.Visible;
            ConnectionPillText.Visibility = _fadingLayout && width < 985 ? Visibility.Collapsed : Visibility.Visible;

            bool wrapCommands = width < 1240;
            bool showArtwork = _fadingLayout && width >= 820;
            WorkspaceArtwork.Visibility = showArtwork ? Visibility.Visible : Visibility.Collapsed;
            IntroArtColumn.Width = showArtwork ? new GridLength(1.12, GridUnitType.Star) : GridLength.Auto;
            WorkspaceHeading.Margin = _fadingLayout ? new Thickness(32, showArtwork ? 104 : 25, 10, 0) : new Thickness(0);
            Grid.SetColumn(RunCommands, _fadingLayout || wrapCommands ? 0 : 1);
            Grid.SetColumnSpan(RunCommands, !_fadingLayout && wrapCommands ? 2 : 1);
            Grid.SetRow(RunCommands, _fadingLayout || wrapCommands ? 1 : 0);
            RunCommands.Margin = _fadingLayout ? new Thickness(32, 22, 8, showArtwork ? 117 : 32) :
                wrapCommands ? new Thickness(0, 10, 0, 0) : new Thickness(12, 4, 0, 0);

            bool stacked = width < (_fadingLayout ? 780 : 860);
            WorkGutter.Width = new GridLength(stacked ? 0 : 14);
            LogColumn.Width = new GridLength(stacked ? 0 : 1, GridUnitType.Star);
            Grid.SetColumn(JournalCard, stacked ? 0 : 2);
            Grid.SetRow(JournalCard, stacked ? 1 : 0);
            JournalCard.Height = stacked ? 196 : double.NaN;
            JournalCard.Margin = new Thickness(0, stacked ? 14 : 0, 0, 0);
            WorkCanvas.MinHeight = (stacked ? 1060 : 850) + (_fadingLayout ? (showArtwork ? 310 : 170) : 0);
        }

        private void UpdateWorkspaceMotion()
        {
            WorkspaceParticles.SetAnimationEnabled(WorkspaceParticles.IsVisible && WindowState != WindowState.Minimized &&
                SystemParameters.ClientAreaAnimation);
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            UpdateWorkspaceMotion();
            bool maximized = WindowState == WindowState.Maximized;
            ShellFrame.Padding = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
            string label = maximized ? "Восстановить размер" : "Развернуть";
            MaximizeButton.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, label);
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_closeReady || e.Cancel) return;
            e.Cancel = true;
            if (_isClosing) return;
            _isClosing = true;
            if (_runCts != null) _runCts.Cancel();
            SetRunningState(false);
            await Task.Yield();
            try
            {
                using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    await _cdp.Highlights.HideAsync(cleanup.Token);
            }
            catch (OperationCanceledException) { AppendLog("Время очистки подсветки истекло."); }
            catch (InvalidOperationException exc) { AppendLog("Не удалось убрать подсветку: " + exc.Message); }
            catch (System.Net.WebSockets.WebSocketException exc) { AppendLog("Браузер недоступен при очистке подсветки: " + exc.Message); }
            finally
            {
                _closeReady = true;
                Close();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            WorkspaceParticles.SetAnimationEnabled(false);
            if (_runCts != null)
            {
                _runCts.Cancel();
            }
            if (_hwndSource != null)
            {
                UnregisterHotKey(_hwndSource.Handle, HotkeyId);
            }
            _cdp.Dispose();
            base.OnClosed(e);
        }

        private void NavTab_Changed(object sender, RoutedEventArgs e)
        {
            if (WorkPanel == null || DatalessonPanel == null || InformaticsPanel == null || SettingsPanel == null)
            {
                return;
            }
            WorkPanel.Visibility = WorkTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            DatalessonPanel.Visibility = DatalessonTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            InformaticsPanel.Visibility = InformaticsTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SettingsPanel.Visibility = SettingsTabRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || ProviderCombo.SelectedItem == null)
            {
                return;
            }
            string provider = Convert.ToString(((ComboBoxItem)ProviderCombo.SelectedItem).Content);
            KeyValuePair<string, string> defaults = AppSettings.GetDefaultsForProvider(provider);
            if (!string.IsNullOrEmpty(defaults.Key))
            {
                BaseUrlBox.Text = defaults.Key;
            }
            if (!string.IsNullOrEmpty(defaults.Value))
            {
                ModelBox.Text = defaults.Value;
            }
        }

        private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_suppressUiEvents && OpacitySlider != null)
                ApplySelectedAppearance();
        }

        private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressUiEvents || OpacityValueText == null)
            {
                return;
            }
            OpacityValueText.Text = Math.Round(e.NewValue * 100) + "%";
            Opacity = Math.Max(0.75, Math.Min(1.0, e.NewValue));
        }

        private void ApplySelectedAppearance()
        {
            bool fading = DesignCombo.SelectedIndex == 0;
            ThemeManager.Apply(
                this,
                GetSelectedComboText(ThemeCombo, "Dark (Slate)"),
                GetSelectedComboText(AccentCombo, "Синий"),
                GetSelectedComboText(CornerCombo, "Стандарт"),
                OpacitySlider.Value,
                fading);
            ThemeCombo.IsEnabled = AccentCombo.IsEnabled = CornerCombo.IsEnabled = !fading;
            if (fading == _fadingLayout) return;

            _fadingLayout = fading;
            Style navStyle = (Style)FindResource(fading ? "FadingNavTabStyle" : "NavTabStyle");
            foreach (RadioButton tab in new[] { WorkTabRadio, DatalessonTabRadio, InformaticsTabRadio, SettingsTabRadio })
            {
                Panel classicHost = tab == SettingsTabRadio ? ClassicSettingsNavigation : ClassicNavigation;
                MoveShellElement(tab, fading ? FadingNavigation : classicHost, tab == SettingsTabRadio && !fading ? 1 : -1);
                tab.Style = navStyle;
            }
            Panel titleBar = fading ? (Panel)FadingHeaderRight : ClassicHeaderContent;
            MoveShellElement(ConnectionBadge, titleBar);
            MoveShellElement(WindowControls, titleBar);
            FadingHeader.Visibility = fading ? Visibility.Visible : Visibility.Collapsed;
            ClassicHeader.Visibility = ClassicRail.Visibility = fading ? Visibility.Collapsed : Visibility.Visible;
            FadingHeaderRow.Height = new GridLength(fading ? 60 : 0);
            ClassicHeaderRow.Height = new GridLength(fading ? 0 : 43);
            WorkspaceHero.Visibility = WorkspaceParticles.Visibility = fading ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceTitle.Text = fading ? "Решение задач" : "Прохождение заданий";
            if (fading)
            {
                WorkspaceTitle.FontSize = 47;
                WorkspaceTitle.FontWeight = FontWeights.ExtraBold;
                WorkspaceTitle.TextWrapping = TextWrapping.Wrap;
                RunCommands.MaxWidth = 373;
                RunCommands.HorizontalAlignment = HorizontalAlignment.Left;
                AutoRunButton.Width = 312;
                AutoRunButton.Height = 51;
                AutoRunButton.Margin = new Thickness(0, 0, 0, 9);
                AutoRunButton.Background = (Brush)FindResource("FadingActionGradient");
                AutoRunButton.BorderBrush = Brushes.Transparent;
                AutoRunButton.Foreground = Brushes.Black;
                AutoRunButton.Resources["AccentHoverBrush"] = Brushes.White;
                AutoRunButton.Resources["AccentPressedBrush"] = Brushes.LightGray;
                AutoRunButton.Effect = (System.Windows.Media.Effects.Effect)FindResource("FadingActionGlow");
            }
            else
            {
                WorkspaceTitle.ClearValue(TextBlock.FontSizeProperty);
                WorkspaceTitle.ClearValue(TextBlock.FontWeightProperty);
                WorkspaceTitle.ClearValue(TextBlock.TextWrappingProperty);
                RunCommands.ClearValue(MaxWidthProperty);
                RunCommands.ClearValue(HorizontalAlignmentProperty);
                AutoRunButton.ClearValue(WidthProperty);
                AutoRunButton.ClearValue(HeightProperty);
                AutoRunButton.Margin = new Thickness(0, 0, 6, 3);
                AutoRunButton.ClearValue(Control.BackgroundProperty);
                AutoRunButton.ClearValue(Control.BorderBrushProperty);
                AutoRunButton.ClearValue(Control.ForegroundProperty);
                AutoRunButton.Resources.Remove("AccentHoverBrush");
                AutoRunButton.Resources.Remove("AccentPressedBrush");
                AutoRunButton.ClearValue(EffectProperty);
            }
            ShellFrame.CornerRadius = new CornerRadius(fading ? 16 : 0);
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            chrome.CaptionHeight = fading ? 60 : 43;
            chrome.CornerRadius = ShellFrame.CornerRadius;
            UpdateShellLayout(ActualWidth > 0 ? ActualWidth : Width);
        }

        private static void MoveShellElement(FrameworkElement element, Panel destination, int index = -1)
        {
            ((Panel)element.Parent).Children.Remove(element);
            destination.Children.Insert(index < 0 ? destination.Children.Count : index, element);
        }

        private void TempSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TempValueText != null)
            {
                TempValueText.Text = e.NewValue.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        private void ToggleKeyVisibility_Click(object sender, RoutedEventArgs e)
        {
            _isKeyVisible = !_isKeyVisible;
            var btn = sender as Button;
            if (_isKeyVisible)
            {
                ApiKeyPlainBox.Text = ApiKeyPasswordBox.Password;
                ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
                ApiKeyPlainBox.Visibility = Visibility.Visible;
                if (btn != null) btn.Content = "Скрыть";
            }
            else
            {
                ApiKeyPasswordBox.Password = ApiKeyPlainBox.Text;
                ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                ApiKeyPasswordBox.Visibility = Visibility.Visible;
                if (btn != null) btn.Content = "Показать";
            }
        }

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            ReadSettingsFromUi();
            _settings.Save();
            ApplySettingsToUi(_settings);
            SetStatus("Настройки сохранены.", SuccessDot);
            AppendLog("Настройки сохранены.");
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            ApplySettingsToUi(new AppSettings());
            SetStatus("Настройки сброшены (нажмите «Сохранить» для записи).", NeutralDot);
        }

        private async void TestApi_Click(object sender, RoutedEventArgs e)
        {
            if (_runCts != null) return;
            ReadSettingsFromUi();
            if (string.IsNullOrEmpty(_settings.ApiKey) && _settings.Provider != "Ollama (локально)")
            {
                SetStatus("Введите API-ключ.", ErrorDot);
                return;
            }

            _runCts = new CancellationTokenSource();
            CancellationToken ct = _runCts.Token;
            SetRunningState(true);
            int requestId = BeginModelRequest("Проверка подключения к API.");
            SetStatus("Проверяю API (" + _settings.Provider + ")...", LoadingDot);
            try
            {
                await Task.Run(() => NativeSolverBridge.SolveTask(
                    _settings.Provider,
                    _settings.BaseUrl,
                    _settings.ApiKey,
                    _settings.Model,
                    string.Empty,
                    "Ответь ровно одним JSON-объектом: {\"ok\":true}",
                    0.0, null,
                    (kind, value) => ReportModelProgress(requestId, ct, kind, value),
                    report => ReportDiagnostic(requestId, ct, report)));
                ct.ThrowIfCancellationRequested();
                FinishModelRequest();
                SetStatus("API работает. Диагностика обновлена.", SuccessDot);
                AppendLog("Тест API успешен.");
            }
            catch (OperationCanceledException)
            {
                SetStatus("Проверка остановлена.", NeutralDot);
            }
            catch (Exception exc)
            {
                SetStatus("Ошибка API: " + exc.Message, ErrorDot);
                AppendLog("Тест API не прошёл: " + exc.Message);
            }
            finally
            {
                SetRunningState(false);
                _runCts.Dispose();
                _runCts = null;
            }
        }

        private void LaunchChrome_Click(object sender, RoutedEventArgs e)
        {
            LaunchBrowserWithCdp("Chrome", FindChromePath(), "ChromeProfile");
        }

        private void LaunchEdge_Click(object sender, RoutedEventArgs e)
        {
            LaunchBrowserWithCdp("Edge", FindEdgePath(), "EdgeProfile");
        }

        private void LaunchYandex_Click(object sender, RoutedEventArgs e)
        {
            LaunchBrowserWithCdp("Яндекс Браузер", FindYandexPath(), "YandexProfile");
        }

        private void LaunchBrowserWithCdp(string name, string exePath, string profileFolder)
        {
            ReadSettingsFromUi();
            if (string.IsNullOrEmpty(exePath))
            {
                SetStatus(name + " не найден.", ErrorDot);
                return;
            }

            string profileDir = _settings.GetActiveProfileDir(profileFolder);
            Directory.CreateDirectory(profileDir);

            string args = string.Format(
                "--remote-debugging-port={0} --user-data-dir=\"{1}\" \"https://education.yandex.ru/kids/\"",
                _settings.CdpPort,
                profileDir);

            Process.Start(new ProcessStartInfo(exePath, args) { UseShellExecute = true });
            AppendLog("Запущен " + name + " на порту " + _settings.CdpPort + ".");
            SetStatus(name + " запущен. Войдите в аккаунт и нажмите «Подключить».", LoadingDot);
        }

        private static string FindChromePath()
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };
            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return string.Empty;
        }

        private static string FindEdgePath()
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
            };
            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return string.Empty;
        }

        private static string FindYandexPath()
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Yandex\YandexBrowser\Application\browser.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Yandex\YandexBrowser\Application\browser.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Yandex\YandexBrowser\Application\browser.exe")
            };
            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return string.Empty;
        }

        private async Task<bool> EnsureConnectedAsync()
        {
            if (_cdp.IsConnected)
            {
                return true;
            }
            ReadSettingsFromUi();
            try
            {
                string wsUrl = await Task.Run(() => CdpClient.FindTargetWebSocketUrl(_settings.CdpPort));
                await _cdp.ConnectAsync(wsUrl, CancellationToken.None);
                BrowserStatusLabel.Text = "Подключено к браузеру (порт " + _settings.CdpPort + ")";
                ConnectionDot.Fill = SuccessDot;
                ConnectionPillText.Text = "Браузер подключён · " + _settings.CdpPort;
                AppendLog("Подключено к CDP: " + wsUrl);
                return true;
            }
            catch (Exception exc)
            {
                ConnectionDot.Fill = ErrorDot;
                ConnectionPillText.Text = "Ошибка подключения";
                SetStatus("Ошибка подключения: " + exc.Message, ErrorDot);
                AppendLog("Ошибка CDP: " + exc.Message);
                return false;
            }
        }

        private async void ConnectCdp_Click(object sender, RoutedEventArgs e)
        {
            if (_runCts != null || _isReading || _isClosing) return;
            _isReading = true;
            SetRunningState(false);
            SetStatus("Подключаюсь к CDP...", LoadingDot);
            try
            {
                if (await EnsureConnectedAsync())
                {
                    SetStatus("Подключено к браузеру.", SuccessDot);
                    await RefreshPreviewInternalAsync();
                }
            }
            finally
            {
                _isReading = false;
                SetRunningState(false);
            }
        }

        private async void RefreshTask_Click(object sender, RoutedEventArgs e)
        {
            if (_runCts != null || _isReading || _isClosing) return;
            if (!_cdp.IsConnected)
            {
                SetStatus("Сначала подключитесь к браузеру.", ErrorDot);
                return;
            }
            _isReading = true;
            SetRunningState(false);
            try { await RefreshPreviewInternalAsync(); }
            finally
            {
                _isReading = false;
                SetRunningState(false);
            }
        }

        private async void Highlights_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _isReading || _isClosing || _runCts != null) return;
            _isReading = true;
            SetRunningState(false);
            try
            {
                if (HighlightsCheck.IsChecked == true)
                {
                    if (!await EnsureConnectedAsync())
                    {
                        HighlightsCheck.IsChecked = false;
                        return;
                    }
                    var automation = new LessonAutomation(_cdp);
                    PageTaskState state = await ReadTaskStateAsync(automation, CancellationToken.None);
                    UpdateTaskPreview(state);
                    SetStatus(_cdp.Highlights.IsVisible ? "Распознанные элементы подсвечены на странице." : "Элементы для подсветки не найдены.", NeutralDot);
                }
                else
                {
                    await _cdp.Highlights.HideAsync(CancellationToken.None);
                    SetStatus("Подсветка выключена.", NeutralDot);
                }
            }
            catch (Exception exc)
            {
                HighlightsCheck.IsChecked = false;
                SetStatus("Ошибка подсветки: " + exc.Message, ErrorDot);
                AppendLog("Ошибка подсветки: " + exc.Message);
            }
            finally
            {
                _isReading = false;
                SetRunningState(false);
            }
        }

        private async Task<PageTaskState> ReadTaskStateAsync(LessonAutomation automation, CancellationToken ct)
        {
            PageTaskState state = await automation.ExtractStateAsync(ct, false);
            if (!_isClosing && HighlightsCheck.IsChecked == true)
                await _cdp.Highlights.ShowAsync(state, ct);
            return state;
        }

        private async Task RefreshPreviewInternalAsync()
        {
            try
            {
                var automation = new LessonAutomation(_cdp);
                PageTaskState state = await ReadTaskStateAsync(automation, CancellationToken.None);
                UpdateTaskPreview(state);
            }
            catch (Exception exc)
            {
                AppendLog("Не удалось прочитать задание: " + exc.Message);
            }
        }

        private void UpdateTaskPreview(PageTaskState state)
        {
            string preview = string.IsNullOrEmpty(state.QuestionText)
                ? "(текст задания не найден)"
                : state.QuestionText;
            if (state.IsProgramTask && !string.IsNullOrWhiteSpace(state.ProgramExample))
                preview += "\r\n\r\nПример ввода:\r\n" + state.ProgramExample;
            string elements = state.IsProgramTask ? state.Controls[0].Label :
                state.IsImageChoice ? "Областей для выбора на картинке: " + state.Controls.Count : state.DragItems.Count > 0
                ? (state.IsReorderList ? "Карточек для упорядочивания: " + state.DragItems.Count :
                    "Карточек для перетаскивания: " + state.DragItems.Count + " · Мест: " + state.DropTargets.Count)
                : "Элементов ввода: " + state.Controls.Count;
            TaskPreviewBox.Text = string.Format(
                "{4}\r\n\r\n{1} · Ответить: {2} · Дальше: {3}\r\n{0}",
                state.Url,
                elements,
                state.HasSubmit ? "да" : "нет",
                state.HasNext ? "да" : "нет",
                preview);
        }

        private async void SolveStep_Click(object sender, RoutedEventArgs e)
        {
            await RunSolverAsync(false);
        }

        private async void AutoRun_Click(object sender, RoutedEventArgs e)
        {
            await RunSolverAsync(true);
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (_runCts != null)
            {
                _runCts.Cancel();
                AppendLog("Запрошена остановка.");
                ProgressBox.AppendText(Environment.NewLine + "Запрошена остановка. Новые действия выполняться не будут." + Environment.NewLine);
            }
        }

        private int BeginModelRequest(string stage)
        {
            _requestId++;
            _hasSummary = false;
            ProgressBox.Text = stage + Environment.NewLine;
            SolutionTabs.SelectedItem = ProgressTab;
            return _requestId;
        }

        private void ReportModelProgress(int requestId, CancellationToken ct, string kind, string value)
        {
            if (ct.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
            Dispatcher.Invoke(new Action(() =>
            {
                if (ct.IsCancellationRequested || requestId != _requestId) return;
                if (kind == "request")
                    ProgressBox.AppendText("Запрос отправлен: " + value + Environment.NewLine + "Ожидание ответа API..." + Environment.NewLine);
                else if (kind == "summary_delta" || kind == "summary")
                {
                    if (kind == "summary" && _hasSummary) return;
                    if (!_hasSummary) ProgressBox.AppendText(Environment.NewLine + "Резюме рассуждений от API (не внутренние мысли):" + Environment.NewLine);
                    _hasSummary = true;
                    ProgressBox.AppendText(value);
                }
                else if (kind == "stage")
                    ProgressBox.AppendText(Environment.NewLine + (value == "summary_unsupported"
                        ? "Провайдер не поддерживает резюме. Повтор без этой опции."
                        : "Изображение отклонено. Повтор запроса только с текстом.") + Environment.NewLine);
                ProgressBox.ScrollToEnd();
            }));
        }

        private void ReportDiagnostic(int requestId, CancellationToken ct, ApiDiagnostic report)
        {
            if (ct.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
            Dispatcher.Invoke(new Action(() =>
            {
                if (ct.IsCancellationRequested || requestId != _requestId) return;
                _lastDiagnostic = report;
                ApiDiagnosticBox.Text = report.ToReport();
                CopyApiReportButton.IsEnabled = true;
                ProgressBox.AppendText(Environment.NewLine + report.Result + Environment.NewLine);
            }));
        }

        private void FinishModelRequest()
        {
            ProgressBox.AppendText(Environment.NewLine + "Ответ API получен." + Environment.NewLine);
            if (!_hasSummary) ProgressBox.AppendText("API не предоставил резюме рассуждений. Внутренние мысли модели недоступны." + Environment.NewLine);
            ProgressBox.ScrollToEnd();
        }

        private async Task ApproveAsync(string preview, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ActionPreviewBox.Text = Redact(preview);
            SolutionTabs.SelectedItem = ActionsTab;
            if (!_settings.ConfirmActions)
            {
                AppendLog("Предпросмотр: " + preview);
                await Task.Delay(700, ct);
                return;
            }
            var pending = new TaskCompletionSource<bool>();
            _pendingConfirmation = pending;
            ConfirmButton.IsEnabled = true;
            CancelPlanButton.IsEnabled = true;
            SolutionCard.BringIntoView();
            SetStatus("Проверьте действия и нажмите «Подтвердить».", LoadingDot);
            try
            {
                using (ct.Register(() => pending.TrySetCanceled()))
                {
                    if (!await pending.Task) throw new OperationCanceledException();
                }
                ct.ThrowIfCancellationRequested();
            }
            finally
            {
                _pendingConfirmation = null;
                ConfirmButton.IsEnabled = false;
                CancelPlanButton.IsEnabled = false;
            }
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            ConfirmButton.IsEnabled = false;
            if (_pendingConfirmation != null) _pendingConfirmation.TrySetResult(true);
        }

        private void CancelPlan_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingConfirmation != null) _pendingConfirmation.TrySetResult(false);
        }

        private async Task<PageTaskState> ValidatePlanAsync(LessonAutomation automation, string fingerprint, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            PageTaskState current = await ReadTaskStateAsync(automation, ct);
            if (ActionPlan.GetFingerprint(current) != fingerprint)
                throw new InvalidOperationException("Страница или ответы изменились после предпросмотра. Запустите решение заново.");
            return current;
        }

        private async Task<string> ApplyPlannedAnswerAsync(LessonAutomation automation, PageTaskState state, string answer, CancellationToken ct)
        {
            ActionPlan plan = ActionPlan.Create(state, answer);
            await ApproveAsync(plan.Preview, ct);
            PageTaskState current = await ValidatePlanAsync(automation, plan.Fingerprint, ct);
            return await automation.ApplyAnswerJsonAsync(current, plan.Json, ct);
        }

        private async Task<bool> ClickPlannedButtonAsync(LessonAutomation automation, string[] titles, CancellationToken ct,
            PageTaskState expectedState = null)
        {
            int? contextId = expectedState == null ? null : expectedState.TargetContextId;
            string title = await automation.FindButtonAsync(titles, ct, false, contextId);
            if (string.IsNullOrEmpty(title)) return false;
            PageTaskState state = expectedState ?? await ReadTaskStateAsync(automation, ct);
            await ApproveAsync("Нажать кнопку «" + title + "». Другие действия не запланированы.", ct);
            await ValidatePlanAsync(automation, ActionPlan.GetFingerprint(state), ct);
            if (!await automation.ClickButtonAsync(new[] { title }, ct, contextId))
                throw new InvalidOperationException("Кнопка изменилась или больше недоступна. Действие отменено.");
            return true;
        }

        private async void Explain_Click(object sender, RoutedEventArgs e)
        {
            if (_runCts != null || _isReading || _isClosing || !await EnsureConnectedAsync()) return;
            ReadSettingsFromUi();
            _runCts = new CancellationTokenSource();
            CancellationToken ct = _runCts.Token;
            SetRunningState(true);
            try
            {
                var automation = new LessonAutomation(_cdp);
                PageTaskState state = await ReadTaskStateAsync(automation, ct);
                UpdateTaskPreview(state);
                int requestId = BeginModelRequest("Условие прочитано без изменения страницы. Запрашиваю учебное объяснение.");
                string answer = await automation.GenerateAnswerAsync(state, _settings, string.Empty, ct,
                    (kind, value) => ReportModelProgress(requestId, ct, kind, value),
                    report => ReportDiagnostic(requestId, ct, report), true);
                var fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(answer);
                if (fields == null || !fields.ContainsKey("explanation") || !(fields["explanation"] is string) || string.IsNullOrWhiteSpace((string)fields["explanation"]))
                    throw new InvalidOperationException("Модель не вернула текст объяснения. Страница не изменена.");
                ExplanationBox.Text = Redact((string)fields["explanation"]);
                FinishModelRequest();
                SolutionTabs.SelectedItem = ExplanationTab;
                SolutionCard.BringIntoView();
                SetStatus("Объяснение получено. Ответ на сайте не изменён и не отправлен.", SuccessDot);
            }
            catch (OperationCanceledException) { SetStatus("Объяснение отменено. Страница не изменена.", NeutralDot); }
            catch (Exception exc) { SetStatus(exc.Message, ErrorDot); AppendLog(exc.Message); }
            finally
            {
                SetRunningState(false);
                _runCts.Dispose();
                _runCts = null;
            }
        }

        private async Task RunSolverAsync(bool loopMode)
        {
            if (_runCts != null || _isReading || _isClosing) return;
            if (!await EnsureConnectedAsync())
            {
                return;
            }

            ReadSettingsFromUi();
            _settings.Save();

            _runCts = new CancellationTokenSource();
            SetRunningState(true);
            var automation = new LessonAutomation(_cdp);
            int solvedCount = 0;
            SolvedCounterText.Text = "0";

            try
            {
                for (int step = 1; step <= _settings.MaxSteps && !_runCts.IsCancellationRequested; step++)
                {
                    SetStatus("Читаю задание со страницы...", LoadingDot);
                    if (await ClickPlannedButtonAsync(automation, new[] { "продолжение", "ещё раз", "еще раз" }, _runCts.Token))
                    {
                        AppendLog("Нажата кнопка перехода/повтора.");
                        await Task.Delay(450, _runCts.Token);
                    }
                    PageTaskState state = await ReadTaskStateAsync(automation, _runCts.Token);
                    UpdateTaskPreview(state);
                    AppendLog(string.Format("[Шаг {0}] Элементов: {1} | Ответить: {2}", step, state.Controls.Count, state.HasSubmit));

                    if (state.IsCorrectBanner || (!state.HasSubmit && state.Controls.Count == 0 && state.DragItems.Count == 0))
                    {
                        if ((state.IsCorrectBanner || _settings.SkipTheory) && state.HasNext)
                        {
                            await ClickPlannedButtonAsync(automation, new[] { "дальше", "далее", "продолжить" }, _runCts.Token);
                            AppendLog("Нажато «Дальше».");
                            solvedCount++;
                            SolvedCounterText.Text = solvedCount.ToString(CultureInfo.InvariantCulture);
                            if (!loopMode) break;
                            await Task.Delay(_settings.StepDelayMs, _runCts.Token);
                            continue;
                        }
                        if (state.HasFinish)
                        {
                            await ClickPlannedButtonAsync(automation, new[] { "завершить" }, _runCts.Token);
                            AppendLog("Урок завершён.");
                            break;
                        }
                        AppendLog("Нет активных полей ввода или кнопки «Ответить».");
                        break;
                    }

                    string taskHash = AnswerCache.ComputeTaskHash(state);
                    if (state.IsProgramTask && string.IsNullOrWhiteSpace(state.QuestionText))
                        throw new InvalidOperationException("Редактор найден, но условие задания не распознано.");
                    string cachedAnswer;
                    string answer;
                    string applied;
                    if (AnswerCache.TryGet(taskHash, _settings, out cachedAnswer))
                    {
                        SetStatus("Проверяю ответ из кэша...", LoadingDot);
                        answer = cachedAnswer;
                        BeginModelRequest("Ответ найден в локальном кэше. Запрос к API не выполнялся.");
                        AppendLog("Ответ получен из кэша.");
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(_settings.ApiKey) && _settings.Provider != "Ollama (локально)")
                        {
                            throw new InvalidOperationException("Укажите API-ключ во вкладке «Настройки».");
                        }

                        SetStatus("Решаю через " + _settings.Model + "...", LoadingDot);
                        if (!string.IsNullOrEmpty(state.ScreenshotBase64))
                        {
                            AppendLog("Прикреплён скриншот задания (Vision).");
                        }
                        int requestId = BeginModelRequest("Условие прочитано. Подготовлен запрос к модели «" + Redact(_settings.Model) + "».");
                        CancellationToken ct = _runCts.Token;
                        answer = await automation.GenerateAnswerAsync(state, _settings, string.Empty, ct,
                            (kind, value) => ReportModelProgress(requestId, ct, kind, value),
                            report => ReportDiagnostic(requestId, ct, report));
                        FinishModelRequest();
                    }
                    applied = await ApplyPlannedAnswerAsync(automation, state, answer, _runCts.Token);
                    AppendLog("Применено: " + applied);

                    if (await SubmitAppliedAnswerAsync(automation, state, _runCts.Token))
                        AppendLog("Нажато «Ответить».");

                    PageTaskState after = await WaitForVerdictAsync(automation, _runCts.Token);
                    UpdateTaskPreview(after);

                    if (after.IsErrorBanner && _settings.RetryOnWrong && after.HasSubmit)
                    {
                        AppendLog("Ответ не принят, пробую ещё раз...");
                        int requestId = BeginModelRequest("Ответ не принят сайтом. Запрашиваю повторную проверку решения.");
                        CancellationToken ct = _runCts.Token;
                        answer = await automation.GenerateAnswerAsync(
                            after,
                            _settings,
                            "Предыдущий ответ был отмечен как неверный, перепроверь расчёт.",
                            ct,
                            (kind, value) => ReportModelProgress(requestId, ct, kind, value),
                            report => ReportDiagnostic(requestId, ct, report));
                        FinishModelRequest();
                        string retryApplied = await ApplyPlannedAnswerAsync(automation, after, answer, ct);
                        AppendLog("Повторный ответ: " + retryApplied);
                        await SubmitAppliedAnswerAsync(automation, after, _runCts.Token);
                        await Task.Delay(1600, _runCts.Token);
                        after = await ReadTaskStateAsync(automation, _runCts.Token);
                    }

                    if (after.IsErrorBanner || after.HasRetry)
                    {
                        AppendLog(after.HasRetry ? "Ответ неверный (кнопка «Ещё раз»). Остановлено." : "Ответ неверный. Остановлено.");
                        break;
                    }

                    if (state.IsProgramTask && !after.IsCorrectBanner && !after.HasNext && !after.HasFinish)
                    {
                        SetStatus("Код отправлен. Итог проверки ещё не появился.", NeutralDot);
                        return;
                    }

                    if (!after.IsErrorBanner && (after.IsCorrectBanner || after.HasNext || after.HasFinish))
                    {
                        AnswerCache.Save(taskHash, answer, _settings);
                    }

                    solvedCount++;
                    SolvedCounterText.Text = solvedCount.ToString(CultureInfo.InvariantCulture);

                    if (!loopMode && !_settings.AutoAdvance)
                    {
                        break;
                    }

                    if (after.HasNext && (_settings.AutoAdvance || loopMode))
                    {
                        await ClickPlannedButtonAsync(automation, new[] { "дальше", "далее", "продолжить" }, _runCts.Token);
                        AppendLog("Переход дальше.");
                        if (!loopMode) break;
                        await Task.Delay(_settings.StepDelayMs, _runCts.Token);
                    }
                    else if (after.HasFinish && loopMode)
                    {
                        await ClickPlannedButtonAsync(automation, new[] { "завершить" }, _runCts.Token);
                        AppendLog("Урок завершён.");
                        break;
                    }
                    else
                    {
                        if (loopMode)
                        {
                            AppendLog("Остановлено: нет кнопки «Дальше».");
                        }
                        break;
                    }
                }

                SetStatus("Готово.", SuccessDot);
            }
            catch (OperationCanceledException)
            {
                SetStatus("Остановлено пользователем.", NeutralDot);
            }
            catch (Exception exc)
            {
                SetStatus("Ошибка: " + exc.Message, ErrorDot);
                AppendLog("Ошибка: " + exc.Message);
            }
            finally
            {
                SetRunningState(false);
                if (_runCts != null)
                {
                    _runCts.Dispose();
                    _runCts = null;
                }
            }
        }

        private async Task<bool> SubmitAppliedAnswerAsync(LessonAutomation automation, PageTaskState state, CancellationToken ct)
        {
            string[] submitTitles = { "ответить", "проверить" };
            if (!state.IsProgramTask)
            {
                if (!state.HasSubmit) return false;
                if (_settings.SubmitDelayMs > 0) await Task.Delay(_settings.SubmitDelayMs, ct);
                return await ClickPlannedButtonAsync(automation, submitTitles, ct);
            }

            string[] runTitles = { "запустить", "запустить код", "запустить программу", "выполнить", "выполнить код", "выполнить программу" };
            PageTaskState beforeRun = await ReadTaskStateAsync(automation, ct);
            if (!beforeRun.IsProgramTask || !beforeRun.CanRunProgram ||
                beforeRun.Url != state.Url || beforeRun.TargetContextId != state.TargetContextId ||
                !await ClickPlannedButtonAsync(automation, runTitles, ct, beforeRun))
                throw new InvalidOperationException("Не найдена доступная кнопка запуска программы.");

            SetStatus("Проверяю программу на тестах...", LoadingDot);
            AppendLog("Запущена проверка программы.");
            for (int attempt = 0; attempt < 50; attempt++)
            {
                await Task.Delay(300, ct);
                PageTaskState tested = await ReadTaskStateAsync(automation, ct);
                if (tested.Url != beforeRun.Url)
                    throw new InvalidOperationException("Страница изменилась во время проверки программы.");
                if (!tested.IsProgramTask) continue;
                if (tested.TargetContextId != beforeRun.TargetContextId ||
                    tested.Markers[0].Selector != beforeRun.Markers[0].Selector ||
                    tested.Controls[0].Value != beforeRun.Controls[0].Value)
                    throw new InvalidOperationException("Редактор или код изменились во время проверки. Отправка остановлена.");
                if (!tested.CanRunProgram) continue;
                if (tested.ProgramTestsFailed)
                    throw new InvalidOperationException("Программа не прошла тесты. Результаты доступны в браузере.");
                if (tested.CanSubmitProgram && await ClickPlannedButtonAsync(automation, submitTitles, ct, tested))
                    return true;
            }

            throw new InvalidOperationException("После проверки программы кнопка «Ответить» не стала доступна.");
        }

        private async Task<PageTaskState> WaitForVerdictAsync(LessonAutomation automation, CancellationToken ct)
        {
            PageTaskState latest = null;
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(450, ct);
                latest = await ReadTaskStateAsync(automation, ct);
                if (latest.HasNext || latest.HasFinish || latest.IsErrorBanner || latest.IsCorrectBanner)
                {
                    break;
                }
            }
            return latest ?? await ReadTaskStateAsync(automation, ct);
        }

        private void SetRunningState(bool running)
        {
            bool idle = !running && !_isReading && !_isClosing;
            SolveStepButton.IsEnabled = idle;
            AutoRunButton.IsEnabled = idle;
            StopButton.IsEnabled = running;
            ExplainButton.IsEnabled = idle;
            TestApiButton.IsEnabled = idle;
            ConfirmActionsCheck.IsEnabled = idle;
            ConnectButton.IsEnabled = idle;
            RefreshTaskButton.IsEnabled = idle;
            HighlightsCheck.IsEnabled = idle;
        }

        private void SetStatus(string text, Brush dot)
        {
            StatusText.Text = Redact(text);
            StatusDot.Fill = dot ?? NeutralDot;
        }

        private void AppendLog(string line)
        {
            LogBox.AppendText(string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, Redact(line), Environment.NewLine));
            LogBox.ScrollToEnd();
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e)
        {
            LogBox.Clear();
        }

        private string Redact(string text)
        {
            text = ApiDiagnostic.Redact(text, _settings != null ? _settings.ApiKey : null);
            if (ApiKeyPasswordBox != null) text = ApiDiagnostic.Redact(text, ApiKeyPasswordBox.Password);
            if (ApiKeyPlainBox != null) text = ApiDiagnostic.Redact(text, ApiKeyPlainBox.Text);
            return text;
        }

        private void CopyApiReport_Click(object sender, RoutedEventArgs e)
        {
            if (_lastDiagnostic == null) return;
            Clipboard.SetText(Redact(_lastDiagnostic.ToReport()));
            SetStatus("Отчёт API скопирован без ключей и содержимого задания.", SuccessDot);
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdatesButton.IsEnabled = false;
            DownloadUpdateButton.IsEnabled = false;
            VersionText.Text = "Установлена: " + ReleaseClient.InstalledVersion.ToString(3) + " · Проверка GitHub...";
            try
            {
                _latestRelease = await ReleaseClient.CheckAsync();
                VersionText.Text = "Установлена: " + ReleaseClient.InstalledVersion.ToString(3) +
                    " · Доступная: " + _latestRelease.Version.ToString(3) +
                    (_latestRelease.IsNewer ? " · Есть обновление" : " · Обновление не требуется");
                ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(_latestRelease.Notes) ? "У релиза нет описания изменений." : _latestRelease.Notes;
                if (_latestRelease.IsNewer && !_latestRelease.CanDownload)
                    ReleaseNotesBox.AppendText(Environment.NewLine + "Нет EXE с проверяемой SHA-256. Автоматическая загрузка недоступна.");
                DownloadUpdateButton.IsEnabled = _latestRelease.CanDownload;
            }
            catch (Exception exc)
            {
                _latestRelease = null;
                VersionText.Text = "Установлена: " + ReleaseClient.InstalledVersion.ToString(3) + " · Проверка не удалась";
                ReleaseNotesBox.Text = exc is ReleaseCheckException
                    ? Redact(exc.Message)
                    : "Не удалось получить релиз с GitHub. Подробности в журнале.";
                AppendLog("Проверка обновления: " + exc.Message +
                    (exc.InnerException == null ? string.Empty : " · " + exc.InnerException.GetBaseException().Message));
            }
            finally { CheckUpdatesButton.IsEnabled = true; }
        }

        private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
        {
            ReleaseClient release = _latestRelease;
            if (release == null || !release.CanDownload) return;
            if (MessageBox.Show(this, "Скачать версию " + release.Version.ToString(3) + " с GitHub? Файл будет проверен по SHA-256. Текущая программа не будет заменена или запущена автоматически.",
                "Обновление EduTools", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "YandexSolver-" + release.Version.ToString(3) + ".exe",
                Filter = "Приложение Windows (*.exe)|*.exe",
                DefaultExt = ".exe"
            };
            if (dialog.ShowDialog(this) != true) return;
            if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName), StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Выберите другой файл. Запущенную программу нельзя перезаписать.", ErrorDot);
                return;
            }
            DownloadUpdateButton.IsEnabled = false;
            CheckUpdatesButton.IsEnabled = false;
            try
            {
                SetStatus("Скачиваю обновление с GitHub...", LoadingDot);
                await release.DownloadAsync(dialog.FileName);
                SetStatus("Обновление сохранено и SHA-256 проверена. Закройте текущую программу и запустите новый EXE.", SuccessDot);
                MessageBox.Show(this, "Обновление сохранено:\n" + dialog.FileName + "\n\nSHA-256 проверена. Закройте текущую программу и запустите новый файл.", "Обновление загружено", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exc) { SetStatus("Обновление не сохранено: " + exc.Message, ErrorDot); }
            finally
            {
                CheckUpdatesButton.IsEnabled = true;
                DownloadUpdateButton.IsEnabled = release.CanDownload;
            }
        }

        private async void CopyBugReport_Click(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== ЗАДАНИЕ ===");
            sb.AppendLine(TaskPreviewBox.Text);
            sb.AppendLine();
            sb.AppendLine("=== ЖУРНАЛ ===");
            sb.AppendLine(LogBox.Text);
            if (_cdp != null && _cdp.IsConnected)
            {
                try
                {
                    var automation = new LessonAutomation(_cdp);
                    string domJson = await automation.ExtractDebugDomAsync(CancellationToken.None);
                    sb.AppendLine();
                    sb.AppendLine("=== DOM ===");
                    sb.AppendLine(domJson);
                }
                catch (Exception ex)
                {
                    sb.AppendLine();
                    sb.AppendLine("=== DOM ERROR ===");
                    sb.AppendLine(ex.Message);
                }
            }
            Clipboard.SetText(Redact(sb.ToString()));
            AppendLog("DOM и лог скопированы в буфер обмена.");
        }

        private void DlUrlBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                DlResolve_Click(sender, e);
            }
        }

        private void DlPaste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    DlUrlBox.Text = Clipboard.GetText().Trim();
                    DlUrlBox.CaretIndex = DlUrlBox.Text.Length;
                }
            }
            catch (Exception)
            {
            }
        }

        private async void DlResolve_Click(object sender, RoutedEventArgs e)
        {
            LessonTarget target;
            try
            {
                target = CertificateResolver.ParseLessonUrl(DlUrlBox.Text, DlSlugBox.Text);
            }
            catch (ArgumentException exc)
            {
                DlStatusText.Text = exc.Message;
                SetStatus(exc.Message, ErrorDot);
                return;
            }

            DlSlugBox.Text = target.Slug;
            DlResultBox.Text = string.Empty;
            DlResolveButton.IsEnabled = false;
            DlResolveButton.Content = "Проверяю...";
            DlCopyButton.IsEnabled = false;
            DlOpenButton.IsEnabled = false;
            DlStatusText.Text = "Проверяю страницу сертификата на сервере...";
            SetStatus("Проверяю сертификат Урок Цифры...", LoadingDot);

            try
            {
                CertificateResult result = await CertificateResolver.VerifyCertificateUrlAsync(target);
                DlResultBox.Text = result.Url;
                DlCopyButton.IsEnabled = true;
                DlOpenButton.IsEnabled = true;
                string okMsg = string.Format("Готово. Урок: {0}. Можно открыть страницу и скачать сертификат.", result.Slug);
                DlStatusText.Text = okMsg;
                SetStatus(okMsg, SuccessDot);
            }
            catch (InvalidOperationException exc)
            {
                DlStatusText.Text = exc.Message;
                SetStatus(exc.Message, ErrorDot);
            }
            finally
            {
                DlResolveButton.IsEnabled = true;
                DlResolveButton.Content = "Получить сертификат";
            }
        }

        private void DlCopy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(DlResultBox.Text))
            {
                return;
            }
            Clipboard.SetText(DlResultBox.Text);
            DlStatusText.Text = "Ссылка скопирована в буфер обмена.";
            SetStatus("Ссылка скопирована в буфер обмена.", SuccessDot);
        }

        private void DlOpen_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(DlResultBox.Text))
            {
                return;
            }
            Process.Start(new ProcessStartInfo(DlResultBox.Text) { UseShellExecute = true });
        }

        private async void AutoLogin_Click(object sender, RoutedEventArgs e)
        {
            if (!_cdp.IsConnected)
            {
                SetStatus("Сначала подключитесь к Chrome/Edge.", ErrorDot);
                return;
            }
            ReadSettingsFromUi();
            if (string.IsNullOrEmpty(_settings.SchoolCode) && string.IsNullOrEmpty(_settings.StudentLogin))
            {
                SetStatus("Укажите код школы и логин во вкладке «Настройки».", ErrorDot);
                return;
            }
            try
            {
                var automation = new LessonAutomation(_cdp);
                bool ok = await automation.FillYandexKidsLoginAsync(_settings.SchoolCode, _settings.StudentLogin, CancellationToken.None);
                if (ok)
                {
                    await Task.Delay(350);
                    await automation.ClickButtonAsync(new[] { "войти" }, CancellationToken.None);
                    SetStatus("Данные подставлены, нажато «Войти».", SuccessDot);
                    AppendLog("Автовход: поля заполнены и нажато «Войти».");
                }
                else
                {
                    SetStatus("Поля входа на текущей странице не найдены.", ErrorDot);
                }
            }
            catch (Exception exc)
            {
                SetStatus("Ошибка автовхода: " + exc.Message, ErrorDot);
            }
        }

        private void ConvertBase_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string selected = GetSelectedComboText(BaseFromCombo, "10 (DEC)");
                int fromBase = 10;
                if (selected.StartsWith("2 ")) fromBase = 2;
                else if (selected.StartsWith("8 ")) fromBase = 8;
                else if (selected.StartsWith("16 ")) fromBase = 16;

                BaseOutputBox.Text = InformaticsTools.ConvertNumberBases(BaseInputBox.Text, fromBase);
            }
            catch (Exception exc)
            {
                BaseOutputBox.Text = "Ошибка: " + exc.Message;
            }
        }

        private void CalcInfoSize_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                double v1 = double.Parse(InfoArg1Box.Text.Trim().Replace(',', '.'), CultureInfo.InvariantCulture);
                double v2 = double.Parse(InfoArg2Box.Text.Trim().Replace(',', '.'), CultureInfo.InvariantCulture);
                double v3 = double.Parse(InfoArg3Box.Text.Trim().Replace(',', '.'), CultureInfo.InvariantCulture);
                double bits = v3 > 0 ? v1 * v2 * v3 : v1 * v2;
                InfoOutputBox.Text = InformaticsTools.FormatBitsSummary(bits);
            }
            catch (Exception exc)
            {
                InfoOutputBox.Text = "Ошибка: " + exc.Message;
            }
        }

        private void BuildTruthTable_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TruthOutputBox.Text = InformaticsTools.BuildTruthTable(TruthExprBox.Text);
            }
            catch (Exception exc)
            {
                TruthOutputBox.Text = "Ошибка: " + exc.Message;
            }
        }

        private void CleanTraces_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string appDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "YandexUchebnikSolver");
                if (Directory.Exists(appDataDir))
                {
                    Directory.Delete(appDataDir, true);
                }
                string portableProfiles = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Profiles");
                if (Directory.Exists(portableProfiles))
                {
                    Directory.Delete(portableProfiles, true);
                }
                string portableIni = AppSettings.GetPortableSettingsPath();
                if (File.Exists(portableIni))
                {
                    File.Delete(portableIni);
                }
                SetStatus("Следы и профили очищены.", SuccessDot);
                AppendLog("Локальные настройки и профили браузера удалены.");
            }
            catch (Exception exc)
            {
                SetStatus("Не всё удалось удалить (закройте браузер): " + exc.Message, ErrorDot);
            }
        }

        private void SelfDestruct_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = MessageBox.Show(
                "Полностью удалить все данные приложения, кэш ответов, профили браузера и саму программу через 5 секунд?",
                "Удаление без следа",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YandexUchebnikSolver");
            string nativeDir = Path.Combine(Path.GetTempPath(), "EduToolsNative");
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            try { if (Directory.Exists(appDataDir)) Directory.Delete(appDataDir, true); } catch { }
            try { if (Directory.Exists(nativeDir)) Directory.Delete(nativeDir, true); } catch { }
            try
            {
                string portableProfiles = Path.Combine(baseDir, "Profiles");
                if (Directory.Exists(portableProfiles)) Directory.Delete(portableProfiles, true);
                string portableIni = AppSettings.GetPortableSettingsPath();
                if (File.Exists(portableIni)) File.Delete(portableIni);
                string portableCache = Path.Combine(baseDir, "answers_cache.json");
                if (File.Exists(portableCache)) File.Delete(portableCache);
            }
            catch { }

            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string cmdArgs = string.Format(
                "/c ping 127.0.0.1 -n 6 > nul & del /f /q \"{0}\" > nul 2>&1 & rmdir /s /q \"{1}\" > nul 2>&1 & rmdir /s /q \"{2}\" > nul 2>&1",
                exePath,
                appDataDir,
                nativeDir);

            Process.Start(new ProcessStartInfo("cmd.exe", cmdArgs)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            Application.Current.Shutdown();
        }
    }
}
