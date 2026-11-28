using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using YandexSolver;

internal static class ImageChoiceChecks
{
    private static int passed;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static async Task Navigate(CdpClient cdp, string address, bool frame)
    {
        await cdp.EvaluateAsync("window.fixtureReady=false;true", Ct);
        await cdp.SendCommandAsync("Page.navigate", new Dictionary<string, object> { { "url", address } }, Ct);
        string ready = frame ? "!!document.querySelector('iframe')&&!!document.querySelector('iframe').contentWindow.fixtureReady" : "!!window.fixtureReady";
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(bool)await cdp.EvaluateAsync(ready, Ct))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Image region fixture did not load.");
            await Task.Delay(30);
        }
    }

    private static string Fingerprint(PageTaskState state)
    {
        return (string)typeof(CdpClient).Assembly.GetType("YandexSolver.ActionPlan", true).GetMethod("GetFingerprint").Invoke(null, new object[] { state });
    }

    private static async Task Reject(LessonAutomation automation, PageTaskState state, string plan, string name)
    {
        bool rejected = false;
        try { await automation.ApplyAnswerJsonAsync(state, plan, Ct); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, name);
    }

    public static async Task Run(CdpClient cdp, string taskAddress, string directory)
    {
        string address = new Uri(new Uri(taskAddress), "/imagechoice").AbsoluteUri;
        var automation = new LessonAutomation(cdp);
        await cdp.SendCommandAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
        {
            { "width", 1100 }, { "height", 900 }, { "deviceScaleFactor", 1 }, { "mobile", false }
        }, Ct);
        await Navigate(cdp, address, false);
        string before = Convert.ToString(await cdp.EvaluateAsync("document.body.outerHTML", Ct));
        PageTaskState state = await automation.ExtractStateAsync(Ct, false);
        Check(state.IsImageChoice && !state.IsDragImage && !state.IsReorderList, "image regions are recognized as a dedicated choice task");
        Check(state.Controls.Count == 9 && state.Markers.Count == 9 && state.DragItems.Count == 0, "nine label regions survive zero-sized transparent inputs without hidden duplicates");
        Check(state.Markers.TrueForAll(marker => marker.Kind == "region") && state.Controls.TrueForAll(control => control.Kind == "checkbox"), "region overlays and checkbox semantics share recognition indices");
        Check(state.Controls[0].Label.Contains("Область 1 (x=4%, y=8%") && state.Controls[8].Label.Contains("Область 9"), "deterministic one-based labels include relative image coordinates");
        Check(state.Controls[1].Checked && state.Controls[4].Checked && !state.Controls[0].Checked, "recognition reads current controlled checkbox state");
        Check(before == Convert.ToString(await cdp.EvaluateAsync("document.body.outerHTML", Ct)), "image recognition never edits task controls");
        byte[] screenshot = Convert.FromBase64String(state.ScreenshotBase64);
        Check(screenshot[0] == 255 && screenshot[1] == 216, "model screenshot remains JPEG rather than PNG with a JPEG MIME type");
        using (var stream = new MemoryStream(screenshot))
        {
            BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(frame.PixelWidth == 900 && frame.PixelHeight == 600, "model receives the entire background image rather than a clipped browser viewport");
        }
        File.WriteAllBytes(Path.Combine(directory, "imagechoice-task.jpg"), screenshot);
        string prompt = (string)typeof(LessonAutomation).GetMethod("BuildPrompt", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { state, null, false });
        Check(prompt.Contains("Области для выбора на картинке") && prompt.Contains("область 1 = index 0") && !prompt.Contains("не меньше 2"), "model prompt requests image clicks with zero-based answer indices and no minimum selection count");
        string fingerprint = Fingerprint(state);
        for (int i = 0; i < 3; i++) Check(fingerprint == Fingerprint(await automation.ExtractStateAsync(Ct, false)), "repeated recognition does not drift with OCR");
        string clean = await cdp.CaptureScreenshotBase64Async(Ct);
        Check(await cdp.Highlights.ShowAsync(state, Ct) == 9, "all nine image regions receive highlights");
        Check((bool)await cdp.EvaluateAsync("Array.from(document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.region')).every(function(frame,index){return frame.querySelector('.badge').textContent==='Область '+(index+1)&&getComputedStyle(frame).borderTopColor==='rgb(29, 78, 216)'})", Ct), "region frames have readable numbered labels and a defined color");
        Check(clean == await cdp.CaptureScreenshotBase64Async(Ct), "model capture excludes image region highlights");
        Dictionary<string, object> image = await cdp.SendCommandAsync("Page.captureScreenshot", new Dictionary<string, object> { { "format", "png" } }, Ct);
        File.WriteAllBytes(Path.Combine(directory, "edutools-image-regions.png"), Convert.FromBase64String(Convert.ToString(image["data"])));
        Check(fingerprint == Fingerprint(await automation.ExtractStateAsync(Ct, false)), "region overlay cannot invalidate the pending preview");
        await cdp.EvaluateAsync("window.originalDataUrl=HTMLCanvasElement.prototype.toDataURL;HTMLCanvasElement.prototype.toDataURL=function(){throw new DOMException('tainted canvas')};picture.style.marginTop='700px';true", Ct);
        PageTaskState withoutCanvas = await automation.ExtractStateAsync(Ct, false);
        using (var stream = new MemoryStream(Convert.FromBase64String(withoutCanvas.ScreenshotBase64)))
        {
            BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(frame.PixelWidth == 900 && frame.PixelHeight == 600, "CDP JPEG fallback captures the whole offscreen image when canvas access is unavailable");
        }
        File.WriteAllBytes(Path.Combine(directory, "imagechoice-cdp-fallback.jpg"), Convert.FromBase64String(withoutCanvas.ScreenshotBase64));
        await cdp.EvaluateAsync("HTMLCanvasElement.prototype.toDataURL=window.originalDataUrl;picture.style.marginTop='';true", Ct);
        await cdp.SendCommandAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
        {
            { "width", 760 }, { "height", 580 }, { "deviceScaleFactor", 1 }, { "mobile", false }
        }, Ct);
        await cdp.EvaluateAsync("scrollTo(0,250);true", Ct);
        Check(fingerprint == Fingerprint(await automation.ExtractStateAsync(Ct, false)), "scrolling and responsive image scaling preserve the preview fingerprint");
        const string plan = "{\"type\":\"choice\",\"indices\":[0,4,8]}";
        Check(await automation.ApplyAnswerJsonAsync(state, plan, Ct) == "choice:0,4,8", "native clicks apply the requested image selection after scrolling and resizing");
        Check((bool)await cdp.EvaluateAsync("Array.from(selected).sort().join(',')==='0,4,8' && clicks.length===3 && clicks.every(function(click){return click.trusted})", Ct), "trusted clicks select and deselect only changed areas despite controlled rerendering");
        Check((bool)await cdp.EvaluateAsync("!clicks.some(function(click){return click.index===4}) && submissions===0", Ct), "already correct regions are not toggled and selection never submits");
        state = await automation.ExtractStateAsync(Ct, false);
        Check(await automation.ApplyAnswerJsonAsync(state, plan, Ct) == "choice:0,4,8" && Convert.ToInt32(await cdp.EvaluateAsync("presses", Ct)) == 3, "reapplying the same selected areas sends no mouse input");
        await cdp.Highlights.HideAsync(Ct);
        await Reject(automation, state, "{\"type\":\"inputs\",\"values\":[]}", "image regions reject text-field answers");
        await Reject(automation, state, "{\"type\":\"choice\",\"indices\":[9]}", "out-of-range region index is rejected before clicking");
        await Reject(automation, state, "{\"type\":\"choice\",\"indices\":[0,0]}", "duplicate region indices are rejected");
        await Reject(automation, state, "{\"type\":\"choice\",\"indices\":[]}", "empty region answer is rejected");
        Check(Convert.ToInt32(await cdp.EvaluateAsync("presses", Ct)) == 3, "invalid image answers send no mouse input");

        string[] mutations = {
            "picture.querySelector('label').remove()",
            "picture.querySelector('input').value='different-region'",
            "picture.querySelector('label').style.left='5%'",
            "picture.querySelector('input').disabled=true",
            "picture.querySelector('input').readOnly=true",
            "background.src='data:image/svg+xml,'+encodeURIComponent(svg.replace('Отправитель','Изменено'))",
            "selected.add(0);renderAreas()"
        };
        foreach (string mutation in mutations)
        {
            await Navigate(cdp, address, false);
            state = await automation.ExtractStateAsync(Ct, false);
            await cdp.EvaluateAsync(mutation + ";true", Ct);
            Check(fingerprint != Fingerprint(await automation.ExtractStateAsync(Ct, false)), "real image or region edits invalidate the preview: " + mutation);
            await Reject(automation, state, plan, "stale image selection is rejected: " + mutation);
            Check(Convert.ToInt32(await cdp.EvaluateAsync("presses", Ct)) == 0, "stale selection stops before any native click");
        }
        await Navigate(cdp, address, false);
        state = await automation.ExtractStateAsync(Ct, false);
        await cdp.EvaluateAsync("rejectClicks=true;true", Ct);
        await Reject(automation, state, plan, "unaccepted controlled-checkbox click is reported as failure");
        Check((bool)await cdp.EvaluateAsync("clicks.length===1 && submissions===0", Ct), "failed click stops further selection without submission");
        await Navigate(cdp, address, false);
        state = await automation.ExtractStateAsync(Ct, false);
        await cdp.EvaluateAsync("wrongChoice=true;true", Ct);
        await Reject(automation, state, plan, "unexpected checkbox result stops the plan");
        await Navigate(cdp, address, false);
        state = await automation.ExtractStateAsync(Ct, false);
        await cdp.EvaluateAsync("picture.insertAdjacentHTML('beforeend','<button style=\"position:absolute;inset:0;margin:0\" onclick=\"submissions++\">Перекрытие</button>');true", Ct);
        await Reject(automation, state, plan, "covered region cancels native input rather than clicking an unrelated control");
        Check((bool)await cdp.EvaluateAsync("presses===0 && submissions===0", Ct), "occlusion check prevents accidental submission");

        await Navigate(cdp, new Uri(new Uri(taskAddress), "/imageframe").AbsoluteUri, true);
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.IsImageChoice && state.TargetContextId.HasValue && state.Controls.Count == 9 && state.HasSubmit, "iframe image choice preserves its execution context and submit availability");
        await cdp.Highlights.ShowAsync(state, Ct);
        Check(await automation.ApplyAnswerJsonAsync(state, plan, Ct) == "choice:0,4,8", "native region clicks resolve current top-level coordinates inside a scrolled iframe");
        Check((bool)await cdp.EvaluateAsync("(function(frame){return Array.from(frame.selected).sort().join(',')==='0,4,8' && frame.clicks.length===3 && frame.clicks.every(function(click){return click.trusted}) && frame.submissions===0})(document.querySelector('iframe').contentWindow)", Ct), "iframe selections are trusted and never submit the parent or child task");
        await cdp.Highlights.HideAsync(Ct);
        await cdp.SendCommandAsync("Emulation.clearDeviceMetricsOverride", new Dictionary<string, object>(), Ct);
        Console.WriteLine("PASS: " + passed + " image region recognition and native CDP click checks");
    }
}
