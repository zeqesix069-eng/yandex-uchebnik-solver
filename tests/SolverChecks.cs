using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YandexSolver;

internal static class SolverChecks
{
    private static int passed;

    private sealed class ReleaseResponses : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> responses;

        public int RequestCount { get; private set; }

        public ReleaseResponses(params Func<HttpResponseMessage>[] responses)
        {
            this.responses = new Queue<Func<HttpResponseMessage>>(responses);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(responses.Dequeue()());
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static void Reject(Action action, string name)
    {
        bool rejected = false;
        try { action(); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, name);
    }

    public static void Main()
    {
        var state = new PageTaskState { Url = "https://education.yandex.ru/task/1", QuestionText = "2 + 2", HasSubmit = true };
        state.Controls.Add(new TaskControl { Index = 0, Kind = "text", Label = "Ответ", Value = string.Empty });
        var plan = ActionPlan.Create(state, "{\"type\":\"inputs\",\"values\":[\"4\"]}");
        Check(plan.Preview.Contains("Ответ") && plan.Preview.Contains("4"), "input preview identifies its field and value");
        string original = ActionPlan.GetFingerprint(state);
        state.Controls[0].Value = "3";
        Check(original != ActionPlan.GetFingerprint(state), "edited field invalidates plan");
        state.Controls[0].Value = string.Empty;
        state.Url += "?task=2";
        Check(original != ActionPlan.GetFingerprint(state), "navigation invalidates plan even with identical task text");
        state.Url = "https://education.yandex.ru/task/1";
        Reject(() => ActionPlan.Create(state, "{\"type\":\"inputs\",\"values\":[]}"), "partial field list is rejected");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[0]}"), "text field cannot be clicked as a choice");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"script\",\"code\":\"alert(1)\"}"), "unknown action type is rejected");
        state.Controls[0].Kind = "checkbox";
        state.Controls[0].Checked = true;
        state.Controls.Add(new TaskControl { Index = 1, Kind = "checkbox", Label = "Другой вариант" });
        plan = ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[1]}");
        Check(plan.Preview.Contains("Другой вариант") && plan.Preview.Contains("Снять отметку"), "choice preview includes clearing old checkboxes");
        original = plan.Fingerprint;
        state.Controls[0].Checked = false;
        Check(original != ActionPlan.GetFingerprint(state), "checked state invalidates plan");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[1,1]}"), "duplicate choices rejected");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[2]}"), "out of range choice rejected");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[0.4]}"), "fractional index rejected rather than rounded");
        state.Controls[0].Kind = state.Controls[1].Kind = "radio";
        Reject(() => ActionPlan.Create(state, "{\"type\":\"choice\",\"indices\":[0,1]}"), "multiple radio choices rejected");
        state.DragItems.Add(new DragNode { Index = 0, Label = "Карточка", X = 20, Y = 30 });
        state.DropTargets.Add(new DragNode { Index = 0, Label = "Зона", X = 200, Y = 300 });
        Check(ActionPlan.Create(state, "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":0}]}").Preview.Contains("Зона"), "drag preview names its target");
        state.IsReorderList = true;
        state.DragItems.Add(new DragNode { Index = 1, Label = "Вторая" });
        Check(ActionPlan.Create(state, "{\"type\":\"reorder\",\"order\":[1,0]}").Preview.Contains("Позиция 1: «Вторая»"), "reorder preview identifies final positions");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"reorder\",\"order\":[1]}"), "partial reorder rejected");
        state.IsReorderList = false;
        Check(ActionPlan.Create(state, "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":0},{\"itemIndex\":1,\"targetIndex\":0}]}").Preview.Contains("Вторая"), "generic buckets can accept several cards");
        state.IsDragImage = true;
        Reject(() => ActionPlan.Create(state, "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":0},{\"itemIndex\":1,\"targetIndex\":0}]}"), "image marker slots reject two cards at the same anchor");
        Reject(() => ActionPlan.Create(state, "{\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":0},{\"itemIndex\":0,\"targetIndex\":0}]}"), "duplicate drag source rejected");
        original = ActionPlan.GetFingerprint(state);
        state.DragItems[0].X++;
        Check(original != ActionPlan.GetFingerprint(state), "manual card movement invalidates a drag preview");
        original = ActionPlan.GetFingerprint(state);
        state.DragItems[0].TargetIndex = 0;
        Check(original != ActionPlan.GetFingerprint(state), "changed placement invalidates a drag preview");
        var image = new PageTaskState { QuestionText = "Выберите области", IsImageChoice = true, ImageChoiceSource = "image-a" };
        image.Controls.Add(new TaskControl { Index = 0, Kind = "checkbox", Label = "Область 1", Value = "region-0" });
        Check(ActionPlan.Create(image, "{\"type\":\"choice\",\"indices\":[0]}").Preview.Contains("Отметить область 1"), "single image region is a valid choice rather than a text field");
        var cache = typeof(PageTaskState).Assembly.GetType("YandexSolver.AnswerCache", true).GetMethod("ComputeTaskHash");
        original = (string)cache.Invoke(null, new object[] { image });
        image.ImageChoiceSource = "image-b";
        Check(original != (string)cache.Invoke(null, new object[] { image }), "different images cannot reuse a cached answer with identical question and region labels");
        image.ImageChoiceSource = "image-a";
        image.Controls[0].Checked = true;
        Check(original == (string)cache.Invoke(null, new object[] { image }), "manual image selection does not change the cached solution identity");
        image.IsImageChoice = false;
        original = (string)cache.Invoke(null, new object[] { image });
        image.ImageChoiceSource = "image-b";
        Check(original == (string)cache.Invoke(null, new object[] { image }), "ordinary checkbox cache keys remain unchanged by image metadata");
        string key = "private/value+secret";
        string address = ApiDiagnostic.SafeAddress("https://user:password@api.example.test/v1/models/x:generateContent?key=" + Uri.EscapeDataString(key) + "&other=private", key);
        Check(!address.Contains("password") && !address.Contains("user@") && !address.Contains("private"), "diagnostic URL strips credentials and all query values");
        string redacted = ApiDiagnostic.Redact("Bearer " + key + " " + Uri.EscapeDataString(key) + " {\"api_key\":\"another-secret\"}", key);
        Check(!redacted.Contains(key) && !redacted.Contains(Uri.EscapeDataString(key)) && !redacted.Contains("another-secret"), "raw encoded and JSON secrets are removed");
        Check(ApiDiagnostic.ExplainError(401, 0, "").Contains("ключ"), "401 is understandable in Russian");
        Check(ApiDiagnostic.ExplainError(403, 0, "client not allowed").Contains("клиента"), "client restriction is distinct from invalid key");
        Check(ApiDiagnostic.ExplainError(404, 0, "model not found").Contains("Модель"), "unavailable model classified");
        Check(ApiDiagnostic.ExplainError(429, 0, "").Contains("лимит"), "rate limit classified");
        Check(ApiDiagnostic.ExplainError(0, 12002, "").Contains("вовремя"), "timeout classified");
        Check(ApiDiagnostic.ExplainError(200, 0, "Response stream did not complete").Contains("не применён"), "incomplete stream is not presented as success");
        var report = new ApiDiagnostic { Provider = "Custom", Model = "test", Address = address, Status = 401, Result = "Неверный ключ" };
        Check(!report.ToReport().Contains(key) && report.ToReport().Contains("Адрес запроса"), "report contains allowlisted diagnostic fields");
        string installedRelease = "{\"tag_name\":\"v" + ReleaseClient.InstalledVersion.ToString(3) +
            "\",\"body\":\"Изменения\",\"assets\":[]}";
        var release = ReleaseClient.Parse(installedRelease);
        Check(!release.IsNewer && release.Notes == "Изменения", "same three-part version is not offered as an update");
        release = ReleaseClient.Parse("{\"tag_name\":\"v99.0.0\",\"body\":\"\",\"assets\":[]}");
        Check(release.IsNewer && !release.CanDownload, "new version without verified asset cannot download");
        Reject(() => ReleaseClient.Parse("{\"tag_name\":\"not-a-version\"}"), "invalid release version rejected");
        var asset = new Dictionary<string, object> { { "name", "YandexSolver.exe" }, { "browser_download_url", "https://attacker.test/solver.exe" }, { "size", 10 }, { "digest", "sha256:" + new string('a', 64) } };
        var fields = new Dictionary<string, object> { { "tag_name", "v99.0.0" }, { "assets", new[] { asset } } };
        Reject(() => ReleaseClient.Parse(new JavaScriptSerializer().Serialize(fields)), "external update URL rejected");
        asset["browser_download_url"] = "https://github.com/zeqesix069-eng/yandex-uchebnik-solver/releases/download/v99.0.0/YandexSolver.exe";
        Check(ReleaseClient.Parse(new JavaScriptSerializer().Serialize(fields)).CanDownload, "matching release asset with SHA-256 is downloadable");
        var transient = new ReleaseResponses(
            () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(installedRelease) });
        using (var client = new HttpClient(transient))
            Check(!ReleaseClient.CheckAsync(client).GetAwaiter().GetResult().IsNewer && transient.RequestCount == 2,
                "temporary GitHub HTTP 503 is retried once and recovers");
        var offline = new ReleaseResponses(
            () => { throw new HttpRequestException("connect failed"); },
            () => { throw new HttpRequestException("connect failed"); });
        ExpectReleaseFailure(offline, "api.github.com", 2);
        var limited = new ReleaseResponses(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            return response;
        });
        ExpectReleaseFailure(limited, "ограничил", 1);
        var deferred = new ReleaseResponses(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        });
        ExpectReleaseFailure(deferred, "HTTP 503", 1);
        ExpectReleaseFailure(new ReleaseResponses(() => new HttpResponseMessage(HttpStatusCode.NotFound)), "HTTP 404", 1);
        Check(new AppSettings().ConfirmActions, "confirmation defaults to enabled");
        Console.WriteLine("PASS: " + passed + " action, redaction, diagnostic and update checks");
    }

    private static void ExpectReleaseFailure(ReleaseResponses responses, string message, int attempts)
    {
        using (var client = new HttpClient(responses))
        {
            try { ReleaseClient.CheckAsync(client).GetAwaiter().GetResult(); }
            catch (ReleaseCheckException error)
            {
                Check(error.Message.Contains(message) && responses.RequestCount == attempts, "release failure: " + message);
                return;
            }
        }
        throw new InvalidOperationException("Expected release failure: " + message);
    }
}
