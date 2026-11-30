using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    internal sealed class ReleaseCheckException : InvalidOperationException
    {
        public bool CanRetry { get; private set; }

        public ReleaseCheckException(string message, bool canRetry = false, Exception inner = null)
            : base(message, inner)
        {
            CanRetry = canRetry;
        }
    }

    internal sealed class ReleaseClient
    {
        private const string Repository = "zeqesix069-eng/yandex-uchebnik-solver";
        public static Version InstalledVersion { get { return Assembly.GetExecutingAssembly().GetName().Version; } }
        public Version Version { get; private set; }
        public string Notes { get; private set; }
        public string DownloadUrl { get; private set; }
        public string Digest { get; private set; }
        public long Size { get; private set; }
        public bool IsNewer { get { return Version > InstalledVersion; } }
        public bool CanDownload { get { return IsNewer && !string.IsNullOrEmpty(DownloadUrl) && !string.IsNullOrEmpty(Digest); } }

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler();
            const SecurityProtocolType legacyProtocols = SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls | SecurityProtocolType.Tls11;
            SecurityProtocolType configured = ServicePointManager.SecurityProtocol;
            // Legacy Framework hosts can inherit a TLS 1.0-only default. GitHub requires a newer protocol.
            if (configured != 0 && (configured & ~legacyProtocols) == 0)
                handler.SslProtocols = SslProtocols.Tls12;
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("EduTools/" + InstalledVersion);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
            return client;
        }

        public static async Task<ReleaseClient> CheckAsync()
        {
            using (var client = CreateClient(TimeSpan.FromSeconds(12)))
            {
                return await CheckAsync(client).ConfigureAwait(false);
            }
        }

        internal static async Task<ReleaseClient> CheckAsync(HttpClient client)
        {
            const string endpoint = "https://api.github.com/repos/" + Repository + "/releases/latest";
            for (int attempt = 0; ; attempt++)
            {
                ReleaseCheckException failure;
                try
                {
                    using (var response = await client.GetAsync(endpoint).ConfigureAwait(false))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            return ParseCheckedResponse(text);
                        }
                        failure = FromStatus(response);
                    }
                }
                catch (HttpRequestException error)
                {
                    failure = FromConnectionError(error);
                }
                catch (TaskCanceledException error)
                {
                    failure = new ReleaseCheckException("GitHub не ответил вовремя.", true, error);
                }

                if (attempt != 0 || !failure.CanRetry) throw failure;
                await Task.Delay(750).ConfigureAwait(false);
            }
        }

        private static ReleaseCheckException FromStatus(HttpResponseMessage response)
        {
            int status = (int)response.StatusCode;
            IEnumerable<string> remaining;
            if (status == 429 || (status == 403 && (response.Headers.RetryAfter != null ||
                (response.Headers.TryGetValues("X-RateLimit-Remaining", out remaining) && remaining.Contains("0")))))
                return new ReleaseCheckException("GitHub ограничил число запросов (HTTP " + status + "). Повторите проверку позже.");
            if (status == 404)
                return new ReleaseCheckException("GitHub не нашёл доступный опубликованный релиз (HTTP 404).");
            if (status == 403)
                return new ReleaseCheckException("GitHub или сетевой фильтр отклонил запрос (HTTP 403).");
            if (status == 407)
                return new ReleaseCheckException("Сетевой прокси требует авторизацию (HTTP 407).");
            if (status == 408 || status == 500 || status == 502 || status == 503 || status == 504)
                return new ReleaseCheckException("GitHub или прокси временно недоступен (HTTP " + status + ").",
                    response.Headers.RetryAfter == null);
            return new ReleaseCheckException("Запрос обновлений завершился ошибкой HTTP " + status + ".");
        }

        private static ReleaseCheckException FromConnectionError(HttpRequestException error)
        {
            for (Exception cause = error; cause != null; cause = cause.InnerException)
            {
                var web = cause as WebException;
                if (web == null) continue;
                switch (web.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                        return new ReleaseCheckException("Не удалось определить адрес GitHub или сетевого прокси (DNS).", true, error);
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure:
                        return new ReleaseCheckException("Не удалось установить защищённое соединение с GitHub (TLS).", false, error);
                    case WebExceptionStatus.Timeout:
                        return new ReleaseCheckException("GitHub не ответил вовремя.", true, error);
                }
            }
            return new ReleaseCheckException("Не удалось подключиться к api.github.com. Проверьте сеть или системный прокси.", true, error);
        }

        private static ReleaseClient ParseCheckedResponse(string text)
        {
            try { return Parse(text); }
            catch (InvalidOperationException error)
            {
                throw new ReleaseCheckException(error.Message, false, error);
            }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is FormatException ||
                    error is KeyNotFoundException || error is OverflowException)) throw;
                throw new ReleaseCheckException("GitHub вернул некорректные данные релиза.", false, error);
            }
        }

        internal static ReleaseClient Parse(string text)
        {
            var fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
            Version version;
            if (fields == null || !fields.ContainsKey("tag_name") ||
                !System.Version.TryParse(Convert.ToString(fields["tag_name"]).TrimStart('v'), out version))
                throw new InvalidOperationException("GitHub вернул некорректный номер версии.");
            if (version.Build < 0) version = new Version(version.Major, version.Minor, 0, 0);
            else if (version.Revision < 0) version = new Version(version.Major, version.Minor, version.Build, 0);
            var release = new ReleaseClient
            {
                Version = version,
                Notes = fields.ContainsKey("body") ? Convert.ToString(fields["body"]) : string.Empty
            };
            var assets = fields.ContainsKey("assets") ? fields["assets"] as ArrayList : null;
            if (assets != null)
            {
                foreach (object item in assets)
                {
                    var asset = item as Dictionary<string, object>;
                    if (asset == null || Convert.ToString(asset["name"]) != "YandexSolver.exe") continue;
                    Uri address;
                    string url = Convert.ToString(asset["browser_download_url"]);
                    if (!Uri.TryCreate(url, UriKind.Absolute, out address) || address.Scheme != "https" ||
                        address.Host != "github.com" || !string.IsNullOrEmpty(address.UserInfo) ||
                        !address.AbsolutePath.StartsWith("/" + Repository + "/releases/download/", StringComparison.Ordinal))
                        throw new InvalidOperationException("Ссылка обновления ведёт не в репозиторий приложения.");
                    release.DownloadUrl = url;
                    release.Size = Convert.ToInt64(asset["size"]);
                    string digest = asset.ContainsKey("digest") ? Convert.ToString(asset["digest"]) : string.Empty;
                    if (System.Text.RegularExpressions.Regex.IsMatch(digest, @"^sha256:[a-fA-F0-9]{64}$"))
                        release.Digest = digest.Substring(7);
                    break;
                }
            }
            return release;
        }

        public async Task DownloadAsync(string path)
        {
            if (!CanDownload) throw new InvalidOperationException("Нет нового EXE с контрольной суммой SHA-256.");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".download";
            try
            {
                using (var client = CreateClient(TimeSpan.FromMinutes(3)))
                using (var response = await client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[81920];
                        long received = 0;
                        int count;
                        while ((count = await source.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                        {
                            received += count;
                            if (received > Size || received > 100 * 1024 * 1024)
                                throw new InvalidOperationException("Размер обновления не совпадает с данными GitHub.");
                            await target.WriteAsync(buffer, 0, count).ConfigureAwait(false);
                        }
                        if (received != Size) throw new InvalidOperationException("Загрузка обновления не завершена.");
                    }
                }
                string hash;
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(temporary)) hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(hash, Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Контрольная сумма обновления не совпала. Файл не сохранён.");
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
