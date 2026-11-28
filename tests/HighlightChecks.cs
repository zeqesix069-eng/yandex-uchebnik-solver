using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using YandexSolver;

internal static class HighlightChecks
{
    private static int passed;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static async Task Navigate(CdpClient cdp, string address, string ready)
    {
        await cdp.EvaluateAsync("window.fixtureReady=false;true", Ct);
        await cdp.SendCommandAsync("Page.navigate", new Dictionary<string, object> { { "url", address } }, Ct);
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(bool)await cdp.EvaluateAsync(ready, Ct))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Highlight fixture did not load.");
            await Task.Delay(30);
        }
    }

    private static async Task<string> RawScreenshot(CdpClient cdp)
    {
        Dictionary<string, object> result = await cdp.SendCommandAsync("Page.captureScreenshot", new Dictionary<string, object> { { "format", "png" } }, Ct);
        return Convert.ToString(result["data"]);
    }

    private static string Fingerprint(PageTaskState state)
    {
        Type plan = typeof(CdpClient).Assembly.GetType("YandexSolver.ActionPlan", true);
        return (string)plan.GetMethod("GetFingerprint").Invoke(null, new object[] { state });
    }

    public static async Task Run(CdpClient cdp, string taskAddress, string directory)
    {
        string dragAddress = new Uri(new Uri(taskAddress), "/dragimage").AbsoluteUri;
        await cdp.SendCommandAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object>
        {
            { "width", 1100 }, { "height", 950 }, { "deviceScaleFactor", 1 }, { "mobile", false }
        }, Ct);
        await Navigate(cdp, dragAddress, "!!window.fixtureReady");
        var automation = new LessonAutomation(cdp);
        PageTaskState state = await automation.ExtractStateAsync(Ct, false);
        string fingerprint = Fingerprint(state);
        string dom = Convert.ToString(await cdp.EvaluateAsync("document.body.outerHTML", Ct));
        string cleanJpeg = await cdp.CaptureScreenshotBase64Async(Ct);
        string cleanClip = await cdp.CaptureClipBase64Async(0, 0, 850, 700, Ct);
        Check(state.Markers.Count == 23 && state.Markers.FindAll(m => m.Kind == "card").Count == 9 && state.Markers.FindAll(m => m.Kind == "target").Count == 14, "markers use the recognized nine cards and fourteen targets without source duplicates");
        Check(await cdp.Highlights.ShowAsync(state, Ct) == 23 && cdp.Highlights.IsVisible, "all recognized elements receive live highlights");
        await Task.Delay(50);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.card').length===9 && document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.point').length===14", Ct), "zero-sized targets have visible circular frames");
        Check((bool)await cdp.EvaluateAsync("Array.from(document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.frame')).every(function(frame){return frame.querySelector('.badge').textContent===(frame.dataset.kind==='card'?'Карточка ':'Место ')+(Number(frame.dataset.index)+1)})", Ct), "card and place labels use recognition order and one-based numbers");
        string visible = await RawScreenshot(cdp);
        File.WriteAllBytes(Path.Combine(directory, "edutools-page-highlights.png"), Convert.FromBase64String(visible));
        Check(cleanJpeg == await cdp.CaptureScreenshotBase64Async(Ct), "model screenshot is identical to the image with highlights off");
        Check(cleanClip == await cdp.CaptureClipBase64Async(0, 0, 850, 700, Ct), "OCR clip excludes numbered frames and labels");
        Check(visible == await RawScreenshot(cdp), "both capture paths restore the visible overlay");
        PageTaskState highlighted = await automation.ExtractStateAsync(Ct, false);
        Check(fingerprint == Fingerprint(highlighted) && highlighted.Markers.Count == 23, "overlay does not alter recognition text counts or action fingerprints");
        Check(dom == Convert.ToString(await cdp.EvaluateAsync("document.body.outerHTML", Ct)), "highlighting leaves the task DOM untouched");
        var requests = new List<Task<object>>();
        for (int i = 0; i < 12; i++) requests.Add(cdp.EvaluateAsync(i.ToString(), Ct));
        object[] replies = await Task.WhenAll(requests);
        bool ordered = true;
        for (int i = 0; i < replies.Length; i++) ordered &= Convert.ToInt32(replies[i]) == i;
        Check(ordered, "concurrent CDP requests keep their own responses");
        Task<string> capture = cdp.CaptureScreenshotBase64Async(Ct);
        Task<int> refresh = cdp.Highlights.ShowAsync(state, Ct);
        await Task.WhenAll(capture, refresh);
        Check(capture.Result == cleanJpeg && refresh.Result == 23, "refresh cannot insert frames during screenshot suppression");
        bool rejected = false;
        try
        {
            var invalid = (Task<string>)typeof(PageHighlights).GetMethod("CaptureAsync", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cdp.Highlights,
                new object[] { new Dictionary<string, object> { { "format", "unsupported" } }, Ct });
            await invalid;
        }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && visible == await RawScreenshot(cdp), "failed screenshot restores frames before propagating the error");
        await cdp.EvaluateAsync("document.body.style.minHeight='1800px';scrollTo(0,80);root.style.marginLeft='24px';true", Ct);
        await Task.Delay(80);
        Check((bool)await cdp.EvaluateAsync("(function(){var e=cards.firstElementChild,r=e.getBoundingClientRect(),f=document.getElementById('edutools-highlights').shadowRoot.querySelector('.card');return Math.abs(parseFloat(f.style.left)-r.left)<1&&Math.abs(parseFloat(f.style.top)-r.top)<1})()", Ct), "frames follow scrolling and layout changes without recognition");
        Check((bool)await cdp.EvaluateAsync("(function(){var s=document.getElementById('edutools-highlights').shadowRoot;return Array.from(s.querySelectorAll('.frame')).every(function(f){return getComputedStyle(f).pointerEvents==='none'})&&getComputedStyle(s.host).pointerEvents==='none'})()", Ct), "overlay and frames never intercept pointer input");
        await cdp.EvaluateAsync("scrollTo(0,400);true", Ct);
        await Task.Delay(50);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('edutools-highlights').shadowRoot.querySelector('.card').style.display==='none'", Ct), "offscreen elements do not leave floating number labels in the viewport");
        await cdp.EvaluateAsync("scrollTo(0,0);root.style.marginLeft='';true", Ct);
        await Task.Delay(50);
        state = await automation.ExtractStateAsync(Ct, false);
        await automation.ApplyAnswerJsonAsync(state, "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":3}]}", Ct);
        Check((bool)await cdp.EvaluateAsync("drops.length===1&&drops[0].name==='qwerty'&&drops[0].target===3&&submissions===0", Ct), "real mouse dragging passes through numbered frames without submission");
        await Task.Delay(50);
        Check((bool)await cdp.EvaluateAsync("(function(){var e=Array.from(cards.children).find(function(c){return c.dataset.name==='qwerty'}),r=e.getBoundingClientRect(),f=document.getElementById('edutools-highlights').shadowRoot.querySelector('.card');return Math.abs(parseFloat(f.style.left)-r.left)<1&&Math.abs(parseFloat(f.style.top)-r.top)<1})()", Ct), "frames retain element identity after task DOM reordering");
        await cdp.Highlights.HideAsync(Ct);
        await cdp.Highlights.HideAsync(Ct);
        Check(!cdp.Highlights.IsVisible && (bool)await cdp.EvaluateAsync("!document.getElementById('edutools-highlights')&&!window.__edutoolsHighlights", Ct), "turning highlights off removes the host global and render loop safely twice");
        state = await automation.ExtractStateAsync(Ct, false);
        state.Markers.Add(new TaskMarker { Kind = "card", Index = 9, Selector = state.Markers.Find(m => m.Kind == "card").Selector });
        Check(await cdp.Highlights.ShowAsync(state, Ct) == 24, "duplicate recognition remains visible rather than silently deduplicated");
        Check((bool)await cdp.EvaluateAsync("(function(){var labels=Array.from(document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.badge')).map(function(label){return label.getBoundingClientRect()});return labels.every(function(a,i){return labels.every(function(b,j){return i===j||a.right<=b.left||b.right<=a.left||a.bottom<=b.top||b.bottom<=a.top})})})()", Ct), "duplicate and occupied-slot number labels remain separately readable");
        await cdp.EvaluateAsync("history.pushState({},'',location.pathname+'?next=1');true", Ct);
        await Task.Delay(50);
        Check((bool)await cdp.EvaluateAsync("!document.getElementById('edutools-highlights')&&!window.__edutoolsHighlights", Ct), "same-document navigation clears obsolete task frames");
        await cdp.Highlights.HideAsync(Ct);
        Check(await cdp.Highlights.ShowAsync(new PageTaskState(), Ct) == 0 && !cdp.Highlights.IsVisible, "empty recognition leaves no overlay");
        await cdp.EvaluateAsync("document.querySelector('main').insertAdjacentHTML('afterbegin','<input aria-label=Ответ>');true", Ct);
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.Controls.Count == 1 && state.DragItems.Count == 9 && state.Markers.Count == 24 && await cdp.Highlights.ShowAsync(state, Ct) == 24, "mixed input and drag tasks keep field card and target markers together");

        await Navigate(cdp, taskAddress, "!!document.getElementById('answer')");
        await cdp.EvaluateAsync("document.querySelector('input').insertAdjacentHTML('afterend','<label><input type=checkbox id=choice>Вариант</label><select><option>Первый</option><option>Второй</option></select>');true", Ct);
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.Controls.Count == 3 && state.Markers.Count == 3 && state.Markers.TrueForAll(m => m.Kind == "control"), "text checkbox and select markers follow actual input recognition");
        await cdp.Highlights.ShowAsync(state, Ct);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.control').length===3&&document.getElementById('edutools-highlights').shadowRoot.querySelector('.badge').textContent==='Поле 1'", Ct), "ordinary controls get blue numbered field labels");
        object coordinates = await cdp.EvaluateAsync("(function(){var r=document.getElementById('choice').getBoundingClientRect();return Math.round(r.left+r.width/2)+','+Math.round(r.top+r.height/2)})()", Ct);
        string[] point = Convert.ToString(coordinates).Split(',');
        await cdp.ClickAtAsync(int.Parse(point[0]), int.Parse(point[1]), Ct);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('choice').checked&&submissions===0", Ct), "checkbox clicks pass through field frames");
        File.WriteAllBytes(Path.Combine(directory, "edutools-field-highlights.png"), Convert.FromBase64String(await RawScreenshot(cdp)));
        await cdp.Highlights.HideAsync(Ct);
        await cdp.EvaluateAsync("document.querySelector('main').innerHTML='<p>Упорядочь карточки</p><div draggable=true style=\"cursor:grab;width:180px;height:40px\">Первый</div><div draggable=true style=\"cursor:grab;width:180px;height:40px\">Второй</div><div draggable=true style=\"cursor:grab;width:180px;height:40px\">Третий</div><button>Ответить</button>';true", Ct);
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.IsReorderList && state.DragItems.Count == 3 && state.Markers.Count == 3 && state.Markers.TrueForAll(m => m.Kind == "card"), "reorder highlights omit synthetic destination duplicates");
        await cdp.Highlights.ShowAsync(state, Ct);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.card').length===3", Ct), "generic reorder cards receive their numbered frames");
        await cdp.Highlights.HideAsync(Ct);
        await cdp.EvaluateAsync("document.querySelector('main').innerHTML='<p>Соедини пары</p><div style=\"display:flex;gap:240px\"><div><p><span style=\"display:inline-block;border-radius:50%;width:16px;height:16px\"></span> Один</p><p><span style=\"display:inline-block;border-radius:50%;width:16px;height:16px\"></span> Два</p></div><div><p><span style=\"display:inline-block;border-radius:50%;width:16px;height:16px\"></span> One</p><p><span style=\"display:inline-block;border-radius:50%;width:16px;height:16px\"></span> Two</p></div></div><button>Ответить</button>';true", Ct);
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.DragItems.Count == 2 && state.DropTargets.Count == 2 && state.Markers.Count == 4 && state.Markers.FindAll(m => m.Kind == "target").Count == 2, "matching-column markers preserve sorted card and target indices");
        await cdp.Highlights.ShowAsync(state, Ct);
        Check((bool)await cdp.EvaluateAsync("document.getElementById('edutools-highlights').shadowRoot.querySelectorAll('.frame').length===4", Ct), "matching columns display both sets of frames");
        string frameAddress = new Uri(new Uri(taskAddress), "/frame").AbsoluteUri;
        await Navigate(cdp, frameAddress, "!!document.querySelector('iframe')&&!!document.querySelector('iframe').contentDocument&&!!document.querySelector('iframe').contentDocument.getElementById('answer')");
        state = await automation.ExtractStateAsync(Ct, false);
        Check(state.TargetContextId.HasValue && state.Controls.Count == 1 && state.Markers.Count == 1, "child-frame recognition retains marker execution context");
        cleanJpeg = await cdp.CaptureScreenshotBase64Async(Ct);
        Check(await cdp.Highlights.ShowAsync(state, Ct) == 1 && (bool)await cdp.EvaluateAsync("!!document.getElementById('edutools-highlights')", state.TargetContextId, Ct), "iframe overlays are created in the recognized child document");
        Check(!(bool)await cdp.EvaluateAsync("!!document.getElementById('edutools-highlights')", Ct), "iframe highlights do not accidentally attach to the parent task");
        Check(cleanJpeg == await cdp.CaptureScreenshotBase64Async(Ct), "full-page model captures also suppress child-frame highlights");
        await cdp.Highlights.HideAsync(Ct);
        Check(!(bool)await cdp.EvaluateAsync("!!document.getElementById('edutools-highlights')", state.TargetContextId, Ct), "iframe toggle cleanup uses the original execution context");
        await cdp.Highlights.ShowAsync(state, Ct);
        await Navigate(cdp, taskAddress, "!!document.getElementById('answer')");
        await cdp.Highlights.HideAsync(Ct);
        Check(!cdp.Highlights.IsVisible && !(bool)await cdp.EvaluateAsync("!!document.getElementById('edutools-highlights')", Ct), "destroyed iframe contexts do not break navigation cleanup");
        await cdp.SendCommandAsync("Emulation.clearDeviceMetricsOverride", new Dictionary<string, object>(), Ct);
        Console.WriteLine("PASS: " + passed + " page highlight and screenshot isolation checks");
    }
}
