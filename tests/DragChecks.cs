using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YandexSolver;

internal static class DragChecks
{
    private static int passed;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static async Task Navigate(CdpClient cdp, string address)
    {
        await cdp.EvaluateAsync("window.fixtureReady=false;true", CancellationToken.None);
        await cdp.SendCommandAsync("Page.navigate", new Dictionary<string, object> { { "url", address } }, CancellationToken.None);
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(bool)await cdp.EvaluateAsync("!!window.fixtureReady", CancellationToken.None))
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Drag fixture did not load.");
            await Task.Delay(30);
        }
    }

    private static async Task Reject(LessonAutomation automation, PageTaskState state, string plan, string name)
    {
        bool rejected = false;
        try { await automation.ApplyAnswerJsonAsync(state, plan, CancellationToken.None); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, name);
    }

    public static async Task Run(CdpClient cdp, string taskAddress, string directory)
    {
        string address = new Uri(new Uri(taskAddress), "/dragimage").AbsoluteUri;
        var automation = new LessonAutomation(cdp);
        var ct = CancellationToken.None;
        await Navigate(cdp, address);
        string before = Convert.ToString(await cdp.EvaluateAsync("document.querySelector('.marker-dragimage').outerHTML", ct));
        PageTaskState state = await automation.ExtractStateAsync(ct, false);
        Check(state.IsDragImage && !state.IsReorderList, "text marker is recognized as drag-and-drop rather than reorder");
        Check(state.Controls.Count == 0, "nested pointer spans do not become ordinary input fields");
        Check(state.DragItems.Count == 9, "source preview and hidden card are excluded");
        Check(state.DropTargets.Count == 14, "all zero-sized anchors survive while hidden fields are excluded");
        Check(state.DragItems.Exists(card => card.Label == "Adventure549GOO%" && card.TargetIndex == 1), "already placed card retains its target and identity");
        Check(state.DragItems.Exists(card => card.Label == "journal837VK!"), "preview does not suppress the corresponding real card");
        Check(state.DropTargets[2].X < state.DropTargets[1].X && state.DropTargets[7].X > state.DropTargets[0].X + 250, "slightly offset anchor remains in the correct column");
        Check(state.DropTargets[0].Label.Contains("место 1") && state.DropTargets[6].Label.Contains("место 7") &&
            state.DropTargets[0].Label != state.DropTargets[7].Label, "group labels distinguish columns and individual slots");
        Check(!string.IsNullOrEmpty(state.ScreenshotBase64), "visual task includes its screenshot");
        Check(before == Convert.ToString(await cdp.EvaluateAsync("document.querySelector('.marker-dragimage').outerHTML", ct)), "recognition leaves cards and source previews untouched");
        string prompt = (string)typeof(LessonAutomation).GetMethod("BuildPrompt", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { state, null, false });
        Check(prompt.Contains("x=" + state.DropTargets[7].X) && prompt.Contains("currentTargetIndex=1") && !prompt.Contains("- index="), "model receives target coordinates and current placements rather than false dropdowns");
        Check(prompt.Contains("Не используй одно место дважды"), "model is instructed to allocate one card per slot");
        await cdp.EvaluateAsync("window.toDataURL=HTMLCanvasElement.prototype.toDataURL;HTMLCanvasElement.prototype.toDataURL=function(){throw new DOMException('tainted canvas')};true", ct);
        PageTaskState withoutOcr = await automation.ExtractStateAsync(ct, false);
        Check(withoutOcr.DragItems.Count == 9 && withoutOcr.DropTargets[7].Label.Contains("Группа 2 слева направо"), "unavailable canvas OCR preserves cards and positional group labels");
        await cdp.EvaluateAsync("HTMLCanvasElement.prototype.toDataURL=window.toDataURL;true", ct);
        int[] slots = { 1, 2, 3, 4, 7, 8, 0, 9, 10 };
        var moves = new List<object>();
        for (int i = 0; i < state.DragItems.Count; i++) moves.Add(new { itemIndex = i, targetIndex = slots[i] });
        string plan = new JavaScriptSerializer().Serialize(new { type = "drag", moves = moves });
        string applied = await automation.ApplyAnswerJsonAsync(state, plan, ct);
        Check(applied == "drag:9", "all approved cards are dragged using fresh coordinates");
        Check((bool)await cdp.EvaluateAsync("drops.length===9 && drops.findIndex(function(drop){return drop.name==='Adventure549GOO%' && drop.target===0}) < drops.findIndex(function(drop){return drop.name==='qwerty' && drop.target===1})", ct), "occupied destination waits until its current card moves away");
        Check((bool)await cdp.EvaluateAsync("drops.every(function(drop){return [...cards.children].some(function(card){return card.dataset.name===drop.name && Number(card.dataset.target)===drop.target})})", ct), "every card reaches its own requested slot despite DOM reordering and layout shifts");
        Check(Convert.ToInt32(await cdp.EvaluateAsync("submissions", ct)) == 0, "approved dragging never submits an answer");
        state = await automation.ExtractStateAsync(ct, false);
        int index = state.DragItems.FindIndex(card => card.Label == "qwerty");
        string single = "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":" + index + ",\"targetIndex\":1}]}";
        int presses = Convert.ToInt32(await cdp.EvaluateAsync("presses", ct));
        Check(await automation.ApplyAnswerJsonAsync(state, single, ct) == "drag:0" && presses == Convert.ToInt32(await cdp.EvaluateAsync("presses", ct)), "correctly placed cards are not dragged again");
        File.WriteAllBytes(Path.Combine(directory, "dragimage-task.jpg"), Convert.FromBase64String(state.ScreenshotBase64));

        await Navigate(cdp, address);
        state = await automation.ExtractStateAsync(ct, false);
        single = "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":3}]}";
        await cdp.EvaluateAsync("cards.firstElementChild.querySelector('span').textContent='changed password';true", ct);
        await Reject(automation, state, single, "changed card set stops a stale drag plan");
        Check(Convert.ToInt32(await cdp.EvaluateAsync("presses", ct)) == 0, "stale drag rejection happens before mouse input");
        await Navigate(cdp, address);
        state = await automation.ExtractStateAsync(ct, false);
        await cdp.EvaluateAsync("fields[13].remove();true", ct);
        await Reject(automation, state, single, "removed target stops a stale drag plan");
        await Navigate(cdp, address);
        await cdp.EvaluateAsync("cards.firstElementChild.classList.add('marker-dragimage__choice_dragging');true", ct);
        state = await automation.ExtractStateAsync(ct, false);
        Check(state.IsDragInProgress && state.DragItems.Count == 9, "active manual drag remains visible in recognized state");
        await Reject(automation, state, single, "automation does not interfere with a manual drag");
        await Navigate(cdp, address);
        state = await automation.ExtractStateAsync(ct, false);
        await cdp.EvaluateAsync("rejectDrops=true;true", ct);
        await Reject(automation, state, single, "unaccepted drop is reported instead of counted as successful");
        Check(Convert.ToInt32(await cdp.EvaluateAsync("submissions", ct)) == 0, "failed drop never triggers submission");
        await Navigate(cdp, address + "?images=1");
        state = await automation.ExtractStateAsync(ct, false);
        index = state.DragItems.FindIndex(card => card.Key.StartsWith("image:", StringComparison.Ordinal));
        Check(index >= 0 && state.DragItems.Count == 9 && state.Controls.Count == 0, "image cards still work alongside text cards");
        single = "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":" + index + ",\"targetIndex\":3}]}";
        Check(await automation.ApplyAnswerJsonAsync(state, single, ct) == "drag:1", "image card is matched by its source after recognition");
        Check((bool)await cdp.EvaluateAsync("drops[0].name==='image card' && drops[0].target===3 && submissions===0", ct), "image drag lands in the zero-sized target without submission");
        Console.WriteLine("PASS: " + passed + " text/image drag recognition and real CDP mouse checks");
    }
}
