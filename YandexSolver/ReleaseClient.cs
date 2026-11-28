using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YandexSolver
{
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

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("EduTools/" + InstalledVersion);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
            return client;
        }

        public static async Task<ReleaseClient> CheckAsync()
        {
            using (var client = CreateClient())
            {
                string text = await client.GetStringAsync("https://api.github.com/repos/" + Repository + "/releases/latest").ConfigureAwait(false);
                return Parse(text);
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
                using (var client = CreateClient())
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
