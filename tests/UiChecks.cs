using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YandexSolver;

internal static class UiChecks
{
    private static int passed;
    private static MainWindow window;
    private static CdpClient cdp;

    private static object Invoke(string method, params object[] args)
    {
        return typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, args);
    }

    private static T Control<T>(string name) where T : class
    {
        return window.FindName(name) as T;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("UI condition not reached. Status: " + Control<TextBlock>("StatusText").Text + "\nPreview: " + Control<TextBox>("TaskPreviewBox").Text + "\nLog: " + Control<TextBox>("LogBox").Text);
            await Task.Delay(30);
        }
    }

    private static Task<object> Evaluate(string script)
    {
        return cdp.EvaluateAsync(script, CancellationToken.None);
    }

    private static async Task ResetPage(string value)
    {
        await Evaluate("document.getElementById('answer').value='" + value + "';document.getElementById('verdict').textContent='';submissions=0;true");
    }

    private static async Task WaitForFields()
    {
        await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Заполнить поле"));
    }

    private static async Task WaitForSubmit()
    {
        await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.StartsWith("Нажать кнопку"));
    }

    private static void Capture(string path)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path)) encoder.Save(stream);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var app = new App();
        app.InitializeComponent();
        app.Startup += (sender, e) =>
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                var accessWindow = app.MainWindow as AccessWindow;
                Check(accessWindow != null && app.Windows.Count == 1, "startup opens only the access dialog");
                var keyBox = (PasswordBox)accessWindow.FindName("AccessKeyBox");
                var unlockButton = (Button)accessWindow.FindName("UnlockButton");
                var keyError = (TextBlock)accessWindow.FindName("ErrorText");
                keyBox.Password = "invalid";
                unlockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(accessWindow.IsVisible && app.Windows.Count == 1 && keyError.IsVisible, "invalid access key keeps the main window closed");
                using (var reader = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("access-key.txt")))
                    keyBox.Password = reader.ReadToEnd().Trim();
                unlockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.Background);
                window = (MainWindow)app.MainWindow;
                Check(window.IsVisible && app.Windows.Count == 1, "public access key opens the main window");
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var design = Control<ComboBox>("DesignCombo");
                var fadingHeader = Control<FrameworkElement>("FadingHeader");
                var classicRail = Control<FrameworkElement>("ClassicRail");
                var workspaceHero = Control<FrameworkElement>("WorkspaceHero");
                Check(design.SelectedIndex == 0 && fadingHeader.IsVisible && !classicRail.IsVisible && workspaceHero.IsVisible,
                    "existing profiles start with the Fading workspace and home artwork");
                Capture(Path.Combine(args[1], "edutools-fading-workspace.png"));
                Control<RadioButton>("SettingsTabRadio").IsChecked = true;
                design.SelectedIndex = 1;
                window.UpdateLayout();
                Check(classicRail.IsVisible && !fadingHeader.IsVisible && Control<FrameworkElement>("SettingsPanel").IsVisible &&
                    Control<ComboBox>("ThemeCombo").IsEnabled, "switching to classic restores sidebar and preserves the active settings panel");
                Invoke("SaveSettings_Click", null, new RoutedEventArgs());
                Check(!AppSettings.Load().UseFadingLayout, "saving settings persists classic layout");
                Control<RadioButton>("WorkTabRadio").IsChecked = true;
                Capture(Path.Combine(args[1], "edutools-classic-workspace.png"));
                Check(!workspaceHero.IsVisible && Control<TextBlock>("WorkspaceTitle").Text == "Прохождение заданий",
                    "classic workspace restores its original heading and omits the home artwork");
                Control<RadioButton>("SettingsTabRadio").IsChecked = true;
                design.SelectedIndex = 0;
                window.UpdateLayout();
                Check(fadingHeader.IsVisible && !classicRail.IsVisible && Control<FrameworkElement>("SettingsPanel").IsVisible &&
                    !Control<ComboBox>("ThemeCombo").IsEnabled && Control<TextBox>("ModelBox").Text == "test-model",
                    "switching back to Fading restores horizontal navigation and keeps provider settings");
                Invoke("SaveSettings_Click", null, new RoutedEventArgs());
                Check(AppSettings.Load().UseFadingLayout, "saving settings persists Fading layout");
                Capture(Path.Combine(args[1], "edutools-design-settings.png"));
                Control<RadioButton>("WorkTabRadio").IsChecked = true;
                cdp = (CdpClient)typeof(MainWindow).GetField("_cdp", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                await cdp.ConnectAsync(CdpClient.FindTargetWebSocketUrl(int.Parse(args[0])), CancellationToken.None);
                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object> { { "url", args[2] } }, CancellationToken.None);
                DateTime readyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!document.getElementById('answer')"))
                {
                    if (DateTime.UtcNow > readyBy) throw new TimeoutException("Fixture task did not load: " + Convert.ToString(await Evaluate("location.href")));
                    await Task.Delay(50);
                }
                Check(Control<CheckBox>("HighlightsCheck").IsChecked != true && !cdp.Highlights.IsVisible, "page highlighting is opt-in on application start");
                Control<CheckBox>("HighlightsCheck").IsChecked = true;
                await WaitUntil(() => Control<CheckBox>("HighlightsCheck").IsEnabled);
                Check(cdp.Highlights.IsVisible && (bool)await Evaluate("!!document.getElementById('edutools-highlights')"), "WPF highlight toggle recognizes and marks the current task");
                Control<CheckBox>("HighlightsCheck").IsChecked = false;
                await WaitUntil(() => Control<CheckBox>("HighlightsCheck").IsEnabled);
                Check(!cdp.Highlights.IsVisible && !(bool)await Evaluate("!!document.getElementById('edutools-highlights')"), "WPF toggle removes page highlights immediately");
                Control<CheckBox>("HighlightsCheck").IsChecked = true;
                await WaitUntil(() => Control<CheckBox>("HighlightsCheck").IsEnabled);
                Capture(Path.Combine(args[1], "edutools-highlight-toggle.png"));
                Task run = (Task)Invoke("RunSolverAsync", false);
                await WaitForFields();
                Check(!Control<CheckBox>("HighlightsCheck").IsEnabled && !Control<Button>("RefreshTaskButton").IsEnabled && !Control<Button>("ConnectButton").IsEnabled, "conflicting recognition controls are disabled during a pending plan");
                Check(Convert.ToString(await Evaluate("document.getElementById('answer').value")) == string.Empty, "confirmation prevents field filling");
                Check(Convert.ToInt32(await Evaluate("submissions")) == 0, "confirmation prevents submission");
                Check(!(bool)await Evaluate("document.querySelector('details').open"), "recognition does not expand page hints");
                Check(Control<TextBox>("ProgressBox").Text.Contains("Краткое резюме"), "provider summary reaches visible progress panel");
                Check(!Control<TextBox>("ProgressBox").Text.Contains("hidden reasoning"), "internal reasoning excluded from visible panel");
                Control<TabItem>("ProgressTab").IsSelected = true;
                Capture(Path.Combine(args[1], "edutools-progress.png"));
                Control<TabItem>("ActionsTab").IsSelected = true;
                Capture(Path.Combine(args[1], "edutools-actions.png"));
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitForSubmit();
                Check(Convert.ToString(await Evaluate("document.getElementById('answer').value")) == "4", "approved field is filled");
                Check(Convert.ToInt32(await Evaluate("submissions")) == 0, "filling approval does not authorize submit");
                Check(Control<TextBox>("ActionPreviewBox").Text.Contains("Ответить"), "submit preview identifies actual button");
                Invoke("CancelPlan_Click", null, new RoutedEventArgs());
                await run;
                Check(Convert.ToInt32(await Evaluate("submissions")) == 0, "cancel stops pending submit");

                await ResetPage(string.Empty);
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitForFields();
                await Evaluate("document.getElementById('answer').value='changed';true");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check(Convert.ToString(await Evaluate("document.getElementById('answer').value")) == "changed", "stale plan does not overwrite edited field");
                Check(Control<TextBlock>("StatusText").Text.Contains("изменились"), "stale plan rejection is visible");

                await ResetPage("untouched");
                Invoke("Explain_Click", null, new RoutedEventArgs());
                await WaitUntil(() => Control<Button>("ExplainButton").IsEnabled);
                Check(Control<TextBox>("ExplanationBox").Text.Contains("Сложите"), "separate explanation response displayed");
                Check(Convert.ToString(await Evaluate("document.getElementById('answer').value")) == "untouched", "explanation never fills fields");
                Check(Convert.ToInt32(await Evaluate("submissions")) == 0, "explanation never submits");
                Check(!(bool)await Evaluate("document.querySelector('details').open"), "explanation never expands hints");
                Invoke("CopyApiReport_Click", null, new RoutedEventArgs());
                string report = Clipboard.GetText();
                Check(report.Contains("127.0.0.1") && report.Contains("HTTP: 200"), "copy report includes actual endpoint and status");
                Check(!report.Contains("local-test-token") && !report.Contains("Сколько") && !report.Contains("untouched"), "copy report excludes key and task content");
                Capture(Path.Combine(args[1], "edutools-explanation.png"));

                await ResetPage(string.Empty);
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitForFields();
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitForSubmit();
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check(Convert.ToInt32(await Evaluate("submissions")) == 1, "confirmed submit executes exactly once");
                await ResetPage(string.Empty);
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitForFields();
                Check(Control<TextBox>("ProgressBox").Text.Contains("кэше"), "successful answer is reused from cache");
                Check(Convert.ToString(await Evaluate("document.getElementById('answer').value")) == string.Empty, "cached answer is still gated by confirmation");
                Invoke("Stop_Click", null, new RoutedEventArgs());
                await run;
                Check(!Control<Button>("ConfirmButton").IsEnabled && Convert.ToInt32(await Evaluate("submissions")) == 0, "stop cancels pending cached plan");
                window.Width = 720;
                await Task.Delay(100);
                Control<FrameworkElement>("SolutionCard").BringIntoView();
                await Task.Delay(100);
                Capture(Path.Combine(args[1], "edutools-compact.png"));
                window.Width = 1100;
                Control<RadioButton>("SettingsTabRadio").IsChecked = true;
                ((FrameworkElement)Control<FrameworkElement>("ApiDiagnosticBox").Parent).BringIntoView();
                await Task.Delay(100);
                Capture(Path.Combine(args[1], "edutools-diagnostics.png"));
                ((FrameworkElement)Control<FrameworkElement>("VersionText").Parent).BringIntoView();
                await Task.Delay(100);
                Capture(Path.Combine(args[1], "edutools-updates.png"));
                await DragChecks.Run(cdp, args[2], args[1]);
                await HighlightChecks.Run(cdp, args[2], args[1]);
                await ImageChoiceChecks.Run(cdp, args[2], args[1]);
                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object> { { "url", new Uri(new Uri(args[2]), "/dragimage").AbsoluteUri } }, CancellationToken.None);
                DateTime dragReadyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!window.fixtureReady && !location.search"))
                {
                    if (DateTime.UtcNow > dragReadyBy) throw new TimeoutException("UI drag fixture did not load.");
                    await Task.Delay(30);
                }
                Control<RadioButton>("WorkTabRadio").IsChecked = true;
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Перенести"));
                Check(Convert.ToInt32(await Evaluate("presses")) == 0, "drag preview requires confirmation before mouse input");
                Check(Control<TextBox>("TaskPreviewBox").Text.Contains("Карточек для перетаскивания: 9 · Мест: 14"), "drag task preview shows cards and slots instead of eighteen fields");
                Check((bool)await Evaluate("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.frame').length===23"), "solver recognition refreshes the enabled overlay for the next task");
                Control<TabItem>("ActionsTab").IsSelected = true;
                Capture(Path.Combine(args[1], "edutools-drag-actions.png"));
                await Evaluate("cards.firstElementChild.style.left='110px';true");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check(Control<TextBlock>("StatusText").Text.Contains("изменились") && Convert.ToInt32(await Evaluate("presses")) == 0, "manual card movement invalidates the confirmed preview before dragging");
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Перенести"));
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitForSubmit();
                Check(Convert.ToInt32(await Evaluate("drops.length")) == 9 && Convert.ToInt32(await Evaluate("submissions")) == 0, "confirmed drag plan moves nine cards but waits for separate submit approval");
                Invoke("CancelPlan_Click", null, new RoutedEventArgs());
                await run;
                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object> { { "url", new Uri(new Uri(args[2]), "/imagechoice").AbsoluteUri } }, CancellationToken.None);
                DateTime imageReadyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!window.fixtureReady && !!document.getElementById('picture')"))
                {
                    if (DateTime.UtcNow > imageReadyBy) throw new TimeoutException("UI image region fixture did not load.");
                    await Task.Delay(30);
                }
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Отметить область"));
                Check(Control<TextBox>("TaskPreviewBox").Text.Contains("Областей для выбора на картинке: 9"), "image task preview identifies nine click regions rather than ordinary fields");
                Check(Control<TextBox>("ActionPreviewBox").Text.Contains("Отметить область 1") && Control<TextBox>("ActionPreviewBox").Text.Contains("Снять отметку с области 2"), "image action preview describes both selecting and clearing areas");
                Check((bool)await Evaluate("presses===0 && submissions===0"), "image preview requires confirmation before native clicks");
                Check((bool)await Evaluate("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.region').length===9"), "solver refreshes region highlights for image tasks");
                Capture(Path.Combine(args[1], "edutools-image-actions.png"));
                await Evaluate("selected.add(0);renderAreas();true");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check(Control<TextBlock>("StatusText").Text.Contains("изменились") && Convert.ToInt32(await Evaluate("presses")) == 0, "manual region selection invalidates a pending WPF preview");
                await Evaluate("selected=new Set([1,4]);renderAreas();true");
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Отметить область"));
                await Evaluate("picture.style.width='87%';scrollTo(0,160);true");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitForSubmit();
                Check((bool)await Evaluate("Array.from(selected).sort().join(',')==='0,4,8' && presses===3 && submissions===0"), "unchanged image preview survives responsive layout changes and applies exactly three native clicks");
                Check(Control<TextBox>("ActionPreviewBox").Text.Contains("Ответить"), "image submission still requires separate approval");
                Invoke("CancelPlan_Click", null, new RoutedEventArgs());
                await run;
                Check(Convert.ToInt32(await Evaluate("submissions")) == 0, "cancelling image submit preserves the selected areas without sending the answer");

                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object>
                {
                    { "url", new Uri(new Uri(args[2]), "/programtask").AbsoluteUri }
                }, CancellationToken.None);
                DateTime programReadyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!document.getElementById('program')"))
                {
                    if (DateTime.UtcNow > programReadyBy) throw new TimeoutException("Program task did not load.");
                    await Task.Delay(30);
                }
                var readProgram = new LessonAutomation(cdp);
                PageTaskState programState = await readProgram.ExtractStateAsync(CancellationToken.None, false);
                Check(programState.IsProgramTask && programState.Controls.Count == 1 && programState.Controls[0].Kind == "code" &&
                    programState.CanRunProgram && !programState.CanSubmitProgram, "recognizes code editor and disabled submit control");
                Check(programState.QuestionText.Contains("Выведите") && programState.ProgramExample.Contains("3600\n1.02"),
                    "reads condition and multiline stdin independently of the editor");
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Заполнить редактор"));
                Check((bool)await Evaluate("program.value === '' && runs === 0 && submissions === 0"), "program preview leaves browser untouched");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.StartsWith("Нажать кнопку «Запустить»"));
                Check((bool)await Evaluate("program.value === expectedProgram && runs === 0 && submissions === 0"), "writes complete program before requesting permission to run it");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitForSubmit();
                Check((bool)await Evaluate("runs === 1 && submissions === 0 && !submit.disabled"), "waits for test results before presenting a distinct submission preview");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check((bool)await Evaluate("runs === 1 && submissions === 1"), "submits the tested program after approval");

                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object>
                {
                    { "url", new Uri(new Uri(args[2]), "/programtask?editor=codemirror").AbsoluteUri }
                }, CancellationToken.None);
                programReadyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!document.querySelector('.CodeMirror')"))
                {
                    if (DateTime.UtcNow > programReadyBy) throw new TimeoutException("CodeMirror fixture did not load.");
                    await Task.Delay(30);
                }
                programState = await readProgram.ExtractStateAsync(CancellationToken.None, false);
                Check(programState.IsProgramTask && programState.Controls.Count == 1 && programState.Controls[0].Label.Contains("python"),
                    "identifies the document editor without targeting its internal textarea");
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Заполнить редактор"));
                await Evaluate("program.value = '# edit during preview'");
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check((bool)await Evaluate("program.value === '# edit during preview' && runs === 0 && submissions === 0"),
                    "editing code during confirmation invalidates a pending program plan");
                await Evaluate("program.value = ''; forceFailure = true");
                run = (Task)Invoke("RunSolverAsync", false);
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.Contains("Заполнить редактор"));
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await WaitUntil(() => Control<Button>("ConfirmButton").IsEnabled && Control<TextBox>("ActionPreviewBox").Text.StartsWith("Нажать кнопку «Запустить»"));
                Invoke("Confirm_Click", null, new RoutedEventArgs());
                await run;
                Check(Control<TextBlock>("StatusText").Text.Contains("не прошла тесты") &&
                    (bool)await Evaluate("program.value === expectedProgram && runs === 1 && submissions === 0"),
                    "writes through the editor API and stops after failed tests");

                using (var observer = new CdpClient())
                {
                    await observer.ConnectAsync(CdpClient.FindTargetWebSocketUrl(int.Parse(args[0])), CancellationToken.None);
                    window.Close();
                    await WaitUntil(() => !cdp.IsConnected);
                    Check(!(bool)await observer.EvaluateAsync("!!document.getElementById('edutools-highlights')||!!window.__edutoolsHighlights", CancellationToken.None), "application close clears the overlay before disconnecting CDP");
                }
                Console.WriteLine("PASS: " + passed + " real WPF/CDP interaction checks");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        }));
        return app.Run();
    }
}
