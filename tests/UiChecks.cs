using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    public static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var app = new App();
        app.InitializeComponent();
        app.StartupUri = new Uri("/YandexSolver;component/MainWindow.xaml", UriKind.Relative);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += (sender, e) =>
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                window = (MainWindow)app.MainWindow;
                cdp = (CdpClient)typeof(MainWindow).GetField("_cdp", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                await cdp.ConnectAsync(CdpClient.FindTargetWebSocketUrl(int.Parse(args[0])), CancellationToken.None);
                await cdp.SendCommandAsync("Page.navigate", new System.Collections.Generic.Dictionary<string, object> { { "url", args[2] } }, CancellationToken.None);
                DateTime readyBy = DateTime.UtcNow.AddSeconds(10);
                while (!(bool)await Evaluate("!!document.getElementById('answer')"))
                {
                    if (DateTime.UtcNow > readyBy) throw new TimeoutException("Fixture task did not load: " + Convert.ToString(await Evaluate("location.href")));
                    await Task.Delay(50);
                }
                Task run = (Task)Invoke("RunSolverAsync", false);
                await WaitForFields();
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
                Console.WriteLine("PASS: " + passed + " real WPF/CDP interaction checks");
                window.Close();
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        }));
        app.Run();
    }
}
