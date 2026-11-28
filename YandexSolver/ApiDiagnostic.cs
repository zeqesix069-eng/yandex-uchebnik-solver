using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace YandexSolver
{
    internal sealed class ApiDiagnostic
    {
        public string Provider { get; set; }
        public string Model { get; set; }
        public string Address { get; set; }
        public int Status { get; set; }
        public long Milliseconds { get; set; }
        public int WinError { get; set; }
        public int Attempts { get; set; }
        public string Result { get; set; }

        public string ToReport()
        {
            var text = new StringBuilder();
            text.AppendLine("EduTools " + ReleaseClient.InstalledVersion);
            text.AppendLine("Провайдер: " + Provider);
            text.AppendLine("Модель: " + Model);
            text.AppendLine("Адрес запроса: " + Address);
            text.AppendLine("HTTP: " + (Status == 0 ? "нет ответа" : Status.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine("Время запросов: " + Milliseconds + " мс");
            text.AppendLine("Попыток: " + Attempts);
            if (WinError != 0) text.AppendLine("Код WinHTTP: " + WinError);
            text.AppendLine("Результат: " + Result);
            return text.ToString().TrimEnd();
        }

        public static string SafeAddress(string address, string key)
        {
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri)) return "Некорректный адрес";
            var safe = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty, Fragment = string.Empty };
            safe.Query = Regex.Replace(uri.Query.TrimStart('?'), @"(^|&)([^=&]+)(=[^&]*)?", "$1$2=[скрыто]");
            return Redact(safe.Uri.AbsoluteUri, key);
        }

        public static string Redact(string text, string key)
        {
            text = text ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                text = text.Replace(key, "[скрыто]").Replace(Uri.EscapeDataString(key), "[скрыто]");
            }
            text = Regex.Replace(text, @"(?i)(Bearer\s+)[^\s""'<>]+", "$1[скрыто]");
            text = Regex.Replace(text, @"(?i)([?&](?:key|api_key|token|access_token|secret)=)[^&\s""']+", "$1[скрыто]");
            text = Regex.Replace(text, @"(?i)(""(?:api[_-]?key|authorization|access[_-]?token|secret)""\s*:\s*"")[^""]*", "$1[скрыто]");
            text = Regex.Replace(text, @"\b(?:sk-|AIza)[a-zA-Z0-9_\-]{12,}", "[скрыто]");
            return text;
        }

        public static string ExplainError(int status, int winError, string message)
        {
            string lower = (message ?? string.Empty).ToLowerInvariant();
            if (winError == 12002) return "Сервер не ответил вовремя. Повторите запрос или проверьте подключение.";
            if (winError == 12007) return "Адрес сервера не найден. Проверьте адрес API и DNS.";
            if (winError == 12029 || winError == 12030) return "Не удалось соединиться с сервером. Проверьте сеть, VPN и прокси.";
            if (winError == 12175) return "Не удалось проверить защищённое соединение. Проверьте дату Windows и сертификаты.";
            if (status == 401 || lower.Contains("invalid api key") || lower.Contains("invalid_api_key")) return "Неверный или просроченный API-ключ. Проверьте ключ в настройках.";
            if (status == 403 && (lower.Contains("client") || lower.Contains("codex") || lower.Contains("originator")))
                return "Провайдер ограничил доступ для этого клиента. Проверьте разрешённые приложения у провайдера.";
            if (lower.Contains("model") && (lower.Contains("not found") || lower.Contains("does not exist") || lower.Contains("not available") || lower.Contains("unavailable") || lower.Contains("not have access")))
                return "Модель не найдена или недоступна этому ключу. Проверьте имя модели.";
            if (status == 403) return "Доступ запрещён. Проверьте права ключа, доступ к модели и ограничения провайдера.";
            if (status == 402 || lower.Contains("insufficient_quota") || lower.Contains("insufficient balance"))
                return "Недостаточно средств или исчерпана квота у провайдера.";
            if (status == 429) return "Превышен лимит запросов. Подождите и повторите попытку.";
            if (status == 404 && lower.Contains("model")) return "Модель не найдена или недоступна этому ключу. Проверьте имя модели.";
            if (status == 404) return "Адрес API не найден. Проверьте путь к API в настройках.";
            if (status == 400 || status == 422) return "Провайдер отклонил запрос. Проверьте модель и поддерживаемый формат API.";
            if (status >= 300 && status < 400) return "Сервер перенаправляет запрос. Укажите конечный адрес API в настройках.";
            if (status >= 500) return "Ошибка на стороне провайдера. Повторите запрос позже.";
            if (lower.Contains("stream did not complete")) return "Поток ответа прерван или генерация не завершена. Ответ не применён.";
            if (lower.Contains("parse llm") || lower.Contains("output buffer")) return "API не вернул завершённый ответ в ожидаемом формате. Ответ не применён.";
            if (lower.Contains("invalid url")) return "Некорректный адрес API. Укажите полный адрес с http:// или https://.";
            return "Не удалось выполнить запрос к API. Проверьте адрес, модель и подключение.";
        }
    }
}
