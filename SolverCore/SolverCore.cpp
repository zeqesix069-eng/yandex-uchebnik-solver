#define SOLVER_CORE_EXPORTS
#include "SolverCore.h"

#include <windows.h>
#include <winhttp.h>

#include <algorithm>
#include <cctype>
#include <cstring>
#include <string>
#include <vector>

namespace {

std::wstring utf8ToWide(const std::string& input) {
    if (input.empty()) {
        return L"";
    }
    int len = MultiByteToWideChar(CP_UTF8, 0, input.data(), static_cast<int>(input.size()), nullptr, 0);
    if (len <= 0) {
        return L"";
    }
    std::wstring out(static_cast<size_t>(len), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, input.data(), static_cast<int>(input.size()), &out[0], len);
    return out;
}

std::string wideToUtf8(const std::wstring& input) {
    if (input.empty()) {
        return "";
    }
    int len = WideCharToMultiByte(CP_UTF8, 0, input.data(), static_cast<int>(input.size()), nullptr, 0, nullptr, nullptr);
    if (len <= 0) {
        return "";
    }
    std::string out(static_cast<size_t>(len), '\0');
    WideCharToMultiByte(CP_UTF8, 0, input.data(), static_cast<int>(input.size()), &out[0], len, nullptr, nullptr);
    return out;
}

int writeOutput(const std::string& text, char* outBuf, int outBufSize) {
    if (!outBuf || outBufSize <= 0) {
        return 0;
    }
    size_t copyLen = std::min(text.size(), static_cast<size_t>(outBufSize - 1));
    if (copyLen > 0) {
        std::memcpy(outBuf, text.data(), copyLen);
    }
    outBuf[copyLen] = '\0';
    return static_cast<int>(copyLen);
}

std::string escapeJsonString(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 32);
    for (unsigned char c : s) {
        switch (c) {
            case '"':  out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b";  break;
            case '\f': out += "\\f";  break;
            case '\n': out += "\\n";  break;
            case '\r': out += "\\r";  break;
            case '\t': out += "\\t";  break;
            default:
                if (c < 0x20) {
                    char buf[7];
                    snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

void appendUtf8Codepoint(std::string& out, unsigned int cp) {
    if (cp <= 0x7F) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FF) {
        out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
        out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else {
        out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

bool parseHex4(const std::string& s, size_t pos, unsigned int& outVal) {
    if (pos + 4 > s.size()) {
        return false;
    }
    unsigned int v = 0;
    for (size_t i = 0; i < 4; ++i) {
        char c = s[pos + i];
        v <<= 4;
        if (c >= '0' && c <= '9') v |= static_cast<unsigned int>(c - '0');
        else if (c >= 'a' && c <= 'f') v |= static_cast<unsigned int>(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') v |= static_cast<unsigned int>(c - 'A' + 10);
        else return false;
    }
    outVal = v;
    return true;
}

bool extractJsonStringAt(const std::string& json, size_t quotePos, std::string& outValue, size_t& endPos) {
    if (quotePos >= json.size() || json[quotePos] != '"') {
        return false;
    }
    std::string out;
    size_t i = quotePos + 1;
    while (i < json.size()) {
        char c = json[i];
        if (c == '"') {
            outValue = std::move(out);
            endPos = i + 1;
            return true;
        }
        if (c == '\\' && i + 1 < json.size()) {
            char next = json[i + 1];
            switch (next) {
                case '"':  out.push_back('"');  i += 2; break;
                case '\\': out.push_back('\\'); i += 2; break;
                case '/':  out.push_back('/');  i += 2; break;
                case 'b':  out.push_back('\b'); i += 2; break;
                case 'f':  out.push_back('\f'); i += 2; break;
                case 'n':  out.push_back('\n'); i += 2; break;
                case 'r':  out.push_back('\r'); i += 2; break;
                case 't':  out.push_back('\t'); i += 2; break;
                case 'u': {
                    unsigned int cp = 0;
                    if (parseHex4(json, i + 2, cp)) {
                        if (cp >= 0xD800 && cp <= 0xDBFF && i + 12 <= json.size() &&
                            json[i + 6] == '\\' && json[i + 7] == 'u') {
                            unsigned int low = 0;
                            if (parseHex4(json, i + 8, low) && low >= 0xDC00 && low <= 0xDFFF) {
                                cp = 0x10000 + (((cp - 0xD800) << 10) | (low - 0xDC00));
                                i += 12;
                                appendUtf8Codepoint(out, cp);
                                break;
                            }
                        }
                        appendUtf8Codepoint(out, cp);
                        i += 6;
                    } else {
                        out.push_back(next);
                        i += 2;
                    }
                    break;
                }
                default:
                    out.push_back(next);
                    i += 2;
                    break;
            }
        } else {
            out.push_back(c);
            ++i;
        }
    }
    return false;
}

bool findJsonStringFieldAfter(const std::string& json, const std::string& anchor, const std::string& fieldName, std::string& outValue) {
    size_t startPos = 0;
    if (!anchor.empty()) {
        size_t anchorPos = json.find(anchor);
        if (anchorPos == std::string::npos) {
            return false;
        }
        startPos = anchorPos + anchor.size();
    }

    std::string pattern = "\"" + fieldName + "\"";
    size_t pos = startPos;
    while ((pos = json.find(pattern, pos)) != std::string::npos) {
        size_t colon = pos + pattern.size();
        while (colon < json.size() && std::isspace(static_cast<unsigned char>(json[colon]))) {
            ++colon;
        }
        if (colon < json.size() && json[colon] == ':') {
            size_t valStart = colon + 1;
            while (valStart < json.size() && std::isspace(static_cast<unsigned char>(json[valStart]))) {
                ++valStart;
            }
            if (valStart < json.size() && json[valStart] == '"') {
                size_t endPos = 0;
                if (extractJsonStringAt(json, valStart, outValue, endPos)) {
                    return true;
                }
            }
        }
        pos += pattern.size();
    }
    return false;
}

size_t findJsonField(const std::string& json, const std::string& fieldName) {
    int depth = 0;
    for (size_t pos = 0; pos < json.size(); ++pos) {
        char c = json[pos];
        if (c == '{' || c == '[') {
            ++depth;
        } else if (c == '}' || c == ']') {
            --depth;
        } else if (c == '"') {
            std::string field;
            size_t endPos = 0;
            if (!extractJsonStringAt(json, pos, field, endPos)) {
                return std::string::npos;
            }
            pos = endPos - 1;
            if (depth != 1 || field != fieldName) {
                continue;
            }
            while (endPos < json.size() && std::isspace(static_cast<unsigned char>(json[endPos]))) {
                ++endPos;
            }
            if (endPos >= json.size() || json[endPos++] != ':') {
                continue;
            }
            while (endPos < json.size() && std::isspace(static_cast<unsigned char>(json[endPos]))) {
                ++endPos;
            }
            return endPos;
        }
    }
    return std::string::npos;
}

bool extractTypedResponseText(const std::string& json, std::string& outValue, const std::string& partType) {
    size_t statusPos = findJsonField(json, "status");
    if (statusPos != std::string::npos) {
        std::string status;
        size_t endPos = 0;
        if (!extractJsonStringAt(json, statusPos, status, endPos) || status != "completed") {
            return false;
        }
    }
    size_t startPos = findJsonField(json, "output");
    if (startPos == std::string::npos || startPos >= json.size() || json[startPos] != '[') {
        return false;
    }

    struct ResponsePart {
        std::string type;
        std::string text;
        std::string children;
    };
    std::vector<ResponsePart> parts;
    std::string text;
    int arrayDepth = 0;
    for (size_t pos = startPos; pos < json.size(); ++pos) {
        char c = json[pos];
        if (c == '[') {
            ++arrayDepth;
        } else if (c == ']') {
            if (--arrayDepth == 0) {
                outValue = std::move(text);
                return parts.empty() && !outValue.empty();
            }
        } else if (c == '{') {
            parts.emplace_back();
        } else if (c == '}') {
            if (parts.empty()) {
                return false;
            }
            ResponsePart part = std::move(parts.back());
            parts.pop_back();
            if (part.type == partType) part.children = part.text;
            if ((partType == "output_text" && part.type == "reasoning") ||
                (partType == "summary_text" && part.type == "message")) part.children.clear();
            if (!parts.empty()) parts.back().children += part.children;
            else if ((partType == "output_text" && part.type == "message") ||
                     (partType == "summary_text" && part.type == "reasoning")) text += part.children;
        } else if (c == '"') {
            std::string field;
            size_t endPos = 0;
            if (!extractJsonStringAt(json, pos, field, endPos)) {
                return false;
            }
            pos = endPos - 1;
            if (parts.empty() || (field != "type" && field != "text")) {
                continue;
            }
            size_t valuePos = endPos;
            while (valuePos < json.size() && std::isspace(static_cast<unsigned char>(json[valuePos]))) {
                ++valuePos;
            }
            if (valuePos >= json.size() || json[valuePos++] != ':') {
                continue;
            }
            while (valuePos < json.size() && std::isspace(static_cast<unsigned char>(json[valuePos]))) {
                ++valuePos;
            }
            std::string value;
            if (extractJsonStringAt(json, valuePos, value, endPos)) {
                if (field == "type") parts.back().type = std::move(value);
                else parts.back().text = std::move(value);
                pos = endPos - 1;
            }
        }
    }
    return false;
}

bool extractResponseText(const std::string& json, std::string& outValue) {
    return extractTypedResponseText(json, outValue, "output_text");
}

std::string jsonObjectAt(const std::string& json, size_t start) {
    if (start >= json.size() || json[start] != '{') return "";
    int depth = 0;
    for (size_t pos = start; pos < json.size(); ++pos) {
        if (json[pos] == '"') {
            std::string value;
            size_t end = 0;
            if (!extractJsonStringAt(json, pos, value, end)) return "";
            pos = end - 1;
        } else if (json[pos] == '{') {
            ++depth;
        } else if (json[pos] == '}' && --depth == 0) {
            return json.substr(start, pos - start + 1);
        }
    }
    return "";
}

struct ResponseStream {
    std::string pending;
    std::string data;
    std::string response;
    std::string error;
    YsProgress progress = nullptr;

    void dispatch() {
        std::string type;
        size_t end = 0;
        extractJsonStringAt(data, findJsonField(data, "type"), type, end);
        if (type == "response.reasoning_summary_text.delta" && progress) {
            std::string delta;
            if (extractJsonStringAt(data, findJsonField(data, "delta"), delta, end)) {
                progress("summary_delta", delta.c_str());
            }
        } else if (type == "response.completed") {
            response = jsonObjectAt(data, findJsonField(data, "response"));
        } else if (type == "response.failed" || type == "response.incomplete" || type == "error") {
            error = "Response stream did not complete";
            std::string message;
            if (findJsonStringFieldAfter(data, "", "message", message)) error += ": " + message;
        }
        data.clear();
    }

    void append(const std::string& chunk) {
        pending += chunk;
        size_t end;
        while ((end = pending.find('\n')) != std::string::npos) {
            std::string line = pending.substr(0, end);
            pending.erase(0, end + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (line.empty()) {
                if (!data.empty()) dispatch();
            } else if (line.rfind("data:", 0) == 0) {
                size_t start = line.size() > 5 && line[5] == ' ' ? 6 : 5;
                if (!data.empty()) data += '\n';
                data += line.substr(start);
            }
        }
    }
};

std::string stripMarkdownFences(std::string text) {
    auto trim = [](std::string& s) {
        while (!s.empty() && std::isspace(static_cast<unsigned char>(s.front()))) s.erase(s.begin());
        while (!s.empty() && std::isspace(static_cast<unsigned char>(s.back()))) s.pop_back();
    };
    trim(text);
    if (text.rfind("```", 0) == 0) {
        size_t firstNl = text.find('\n');
        if (firstNl != std::string::npos) {
            text = text.substr(firstNl + 1);
            size_t lastFence = text.rfind("```");
            if (lastFence != std::string::npos) {
                text = text.substr(0, lastFence);
            }
            trim(text);
        }
    }
    return text;
}

struct HttpResponse {
    int statusCode = 0;
    DWORD winError = 0;
    std::string body;
    std::string error;
};

HttpResponse executeHttp(
    const std::string& method,
    const std::string& url,
    const std::vector<std::wstring>& headers,
    const std::string& body,
    int receiveTimeoutMs = 120000,
    const wchar_t* userAgent = L"YandexUchebnikSolver/1.0",
    YsProgress progress = nullptr) {
    HttpResponse result;
    std::wstring wUrl = utf8ToWide(url);

    URL_COMPONENTS uc{};
    uc.dwStructSize = sizeof(uc);
    wchar_t hostBuf[256]{};
    wchar_t pathBuf[2048]{};
    uc.lpszHostName = hostBuf;
    uc.dwHostNameLength = sizeof(hostBuf) / sizeof(wchar_t);
    uc.lpszUrlPath = pathBuf;
    uc.dwUrlPathLength = sizeof(pathBuf) / sizeof(wchar_t);
    uc.dwExtraInfoLength = static_cast<DWORD>(-1);

    if (!WinHttpCrackUrl(wUrl.c_str(), static_cast<DWORD>(wUrl.size()), 0, &uc)) {
        result.winError = GetLastError();
        result.error = "Invalid URL: " + url;
        return result;
    }

    HINTERNET hSession = WinHttpOpen(userAgent, WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                                     WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!hSession) {
        result.winError = GetLastError();
        result.error = "WinHttpOpen failed";
        return result;
    }

    WinHttpSetTimeouts(hSession, 15000, 30000, 60000, receiveTimeoutMs);

    HINTERNET hConnect = WinHttpConnect(hSession, hostBuf, uc.nPort, 0);
    if (!hConnect) {
        result.winError = GetLastError();
        WinHttpCloseHandle(hSession);
        result.error = "WinHttpConnect failed";
        return result;
    }

    DWORD flags = (uc.nScheme == INTERNET_SCHEME_HTTPS) ? WINHTTP_FLAG_SECURE : 0;
    std::wstring wMethod = utf8ToWide(method);
    std::wstring requestPath(pathBuf, uc.dwUrlPathLength);
    if (uc.lpszExtraInfo && uc.dwExtraInfoLength) requestPath.append(uc.lpszExtraInfo, uc.dwExtraInfoLength);
    HINTERNET hRequest = WinHttpOpenRequest(hConnect, wMethod.c_str(), requestPath.c_str(), nullptr,
                                            WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, flags);
    if (!hRequest) {
        result.winError = GetLastError();
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        result.error = "WinHttpOpenRequest failed";
        return result;
    }

    DWORD redirectPolicy = WINHTTP_OPTION_REDIRECT_POLICY_NEVER;
    WinHttpSetOption(hRequest, WINHTTP_OPTION_REDIRECT_POLICY, &redirectPolicy, sizeof(redirectPolicy));

    for (const auto& h : headers) {
        WinHttpAddRequestHeaders(hRequest, h.c_str(), static_cast<DWORD>(-1), WINHTTP_ADDREQ_FLAG_ADD);
    }

    LPVOID bodyPtr = body.empty() ? WINHTTP_NO_REQUEST_DATA : const_cast<char*>(body.data());
    DWORD bodyLen = static_cast<DWORD>(body.size());

    if (!WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0, bodyPtr, bodyLen, bodyLen, 0) ||
        !WinHttpReceiveResponse(hRequest, nullptr)) {
        DWORD err = GetLastError();
        result.winError = err;
        WinHttpCloseHandle(hRequest);
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        result.error = "HTTP request failed (WinHTTP error " + std::to_string(err) + ")";
        return result;
    }

    DWORD status = 0;
    DWORD statusSize = sizeof(status);
    WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                        WINHTTP_HEADER_NAME_BY_INDEX, &status, &statusSize, WINHTTP_NO_HEADER_INDEX);
    result.statusCode = static_cast<int>(status);

    wchar_t contentType[256]{};
    DWORD contentTypeSize = sizeof(contentType);
    WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_CONTENT_TYPE, WINHTTP_HEADER_NAME_BY_INDEX,
                        contentType, &contentTypeSize, WINHTTP_NO_HEADER_INDEX);
    bool streaming = std::wstring(contentType).find(L"text/event-stream") != std::wstring::npos;
    ResponseStream stream;
    stream.progress = progress;
    size_t totalBytes = 0;
    DWORD avail = 0;
    for (;;) {
        if (!WinHttpQueryDataAvailable(hRequest, &avail)) {
            result.winError = GetLastError();
            result.error = "HTTP read failed (WinHTTP error " + std::to_string(result.winError) + ")";
            break;
        }
        if (avail == 0) break;
        if (totalBytes + avail > 8 * 1024 * 1024) {
            result.error = "API response exceeds 8 MB";
            break;
        }
        std::string chunk(avail, '\0');
        DWORD readBytes = 0;
        if (WinHttpReadData(hRequest, &chunk[0], avail, &readBytes) && readBytes > 0) {
            chunk.resize(readBytes);
            totalBytes += readBytes;
            if (streaming) stream.append(chunk);
            else result.body += chunk;
        } else {
            result.winError = GetLastError();
            result.error = "HTTP read failed (WinHTTP error " + std::to_string(result.winError) + ")";
            break;
        }
    }
    if (streaming) {
        stream.append("\n\n");
        result.body = stream.response;
        if (result.error.empty()) result.error = stream.error;
        if (result.error.empty() && result.body.empty()) result.error = "Response stream did not complete";
    }

    WinHttpCloseHandle(hRequest);
    WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    return result;
}

std::string normalizeBaseUrl(std::string url) {
    while (!url.empty() && url.back() == '/') {
        url.pop_back();
    }
    return url;
}

bool isXingchiUrl(const std::string& url) {
    size_t hostStart = url.find("://");
    if (hostStart == std::string::npos) {
        return false;
    }
    hostStart += 3;
    size_t hostEnd = url.find_first_of("/:?#", hostStart);
    std::string host = url.substr(hostStart, hostEnd - hostStart);
    std::transform(host.begin(), host.end(), host.begin(), [](unsigned char c) { return std::tolower(c); });
    return host == "api.xingchiapi.com";
}

}

extern "C" {

SOLVER_API int ys_http_get(const char* url, char* outBuf, int outBufSize) {
    if (!url || !*url) {
        writeOutput("Empty URL", outBuf, outBufSize);
        return -1;
    }
    HttpResponse resp = executeHttp("GET", url, {}, "");
    if (!resp.error.empty()) {
        writeOutput(resp.error, outBuf, outBufSize);
        return -1;
    }
    if (resp.statusCode < 200 || resp.statusCode >= 300) {
        writeOutput("HTTP " + std::to_string(resp.statusCode) + ": " + resp.body, outBuf, outBufSize);
        return -1;
    }
    writeOutput(resp.body, outBuf, outBufSize);
    return 0;
}

SOLVER_API int ys_solve_task_observed(
    const char* provider,
    const char* baseUrl,
    const char* apiKey,
    const char* model,
    const char* systemPromptUtf8,
    const char* promptUtf8,
    const char* imageBase64Utf8,
    double temperature,
    char* outBuf,
    int outBufSize,
    YsProgress progress) {
    std::string prov = provider ? provider : "openai";
    std::string base = normalizeBaseUrl(baseUrl ? baseUrl : "");
    std::string key = apiKey ? apiKey : "";
    std::string mdl = model ? model : "";
    std::string prompt = promptUtf8 ? promptUtf8 : "";
    std::string extraSys = systemPromptUtf8 ? systemPromptUtf8 : "";
    std::string imgB64 = imageBase64Utf8 ? imageBase64Utf8 : "";

    if (mdl.empty() || prompt.empty()) {
        writeOutput("Model and prompt must not be empty.", outBuf, outBufSize);
        return -1;
    }

    if (temperature < 0.0) temperature = 0.0;
    if (temperature > 2.0) temperature = 2.0;

    char tempBuf[32];
    snprintf(tempBuf, sizeof(tempBuf), "%.2f", temperature);
    std::string tempStr(tempBuf);

    std::string endpoint;
    std::string textPayload;
    std::string visionPayload;
    bool useResponses = false;
    bool codexClient = false;
    std::vector<std::wstring> headers;
    headers.push_back(L"Content-Type: application/json; charset=utf-8");

    std::string sysPrompt =
        "You solve Russian school interactive tasks from Yandex Uchebnik. "
        "Return ONLY valid JSON without markdown matching the requested schema.";
    if (!extraSys.empty()) {
        sysPrompt += "\n" + extraSys;
    }

    if (prov == "gemini") {
        if (base.empty()) {
            base = "https://generativelanguage.googleapis.com/v1beta";
        }
        endpoint = base + "/models/" + mdl + ":generateContent?key=" + key;
        textPayload = "{\"contents\":[{\"parts\":[{\"text\":\"" +
                      escapeJsonString(sysPrompt + "\n\n" + prompt) +
                      "\"}]}],\"generationConfig\":{\"temperature\":" + tempStr + "}}";
        if (!imgB64.empty()) {
            visionPayload = "{\"contents\":[{\"parts\":[{\"text\":\"" +
                            escapeJsonString(sysPrompt + "\n\n" + prompt) +
                            "\"},{\"inlineData\":{\"mimeType\":\"image/jpeg\",\"data\":\"" +
                            escapeJsonString(imgB64) +
                            "\"}}]}],\"generationConfig\":{\"temperature\":" + tempStr + "}}";
        }
    } else {
        if (base.empty()) {
            base = "https://api.openai.com/v1";
        }
        codexClient = isXingchiUrl(base);
        useResponses = codexClient || base.ends_with("/responses");
        if (!key.empty()) {
            headers.push_back(L"Authorization: Bearer " + utf8ToWide(key));
        }
        if (useResponses) {
            if (base.ends_with("/chat/completions")) {
                base.resize(base.size() - std::strlen("/chat/completions"));
            }
            endpoint = base.ends_with("/responses") ? base : base + "/responses";
            headers.push_back(progress ? L"Accept: text/event-stream, application/json" : L"Accept: application/json");
            if (codexClient) {
                headers.push_back(L"originator: codex_cli_rs");
            }
            std::string request = "{\"model\":\"" + escapeJsonString(mdl) +
                                  "\",\"store\":false,\"stream\":" + (progress ? "true,\"reasoning\":{\"summary\":\"auto\"}" : "false");
            if (!codexClient) {
                request += ",\"temperature\":" + tempStr;
            }
            request += ",\"instructions\":\"" + escapeJsonString(sysPrompt) +
                       "\",\"input\":[{\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"" +
                       escapeJsonString(prompt) + "\"}";
            textPayload = request + "]}]}";
            if (!imgB64.empty()) {
                visionPayload = request + ",{\"type\":\"input_image\",\"image_url\":\"data:image/jpeg;base64," +
                                escapeJsonString(imgB64) + "\"}]}]}";
            }
        } else {
            endpoint = base.ends_with("/chat/completions") ? base : base + "/chat/completions";
            headers.push_back(L"HTTP-Referer: https://education.yandex.ru");
            headers.push_back(L"X-Title: YandexUchebnikSolver");
            textPayload = "{\"model\":\"" + escapeJsonString(mdl) +
                          "\",\"temperature\":" + tempStr +
                          ",\"messages\":[{\"role\":\"system\",\"content\":\"" +
                          escapeJsonString(sysPrompt) + "\"},{\"role\":\"user\",\"content\":\"" +
                          escapeJsonString(prompt) + "\"}]}";
            if (!imgB64.empty()) {
                visionPayload = "{\"model\":\"" + escapeJsonString(mdl) +
                                "\",\"temperature\":" + tempStr +
                                ",\"messages\":[{\"role\":\"system\",\"content\":\"" +
                                escapeJsonString(sysPrompt) +
                                "\"},{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"" +
                                escapeJsonString(prompt) +
                                "\"},{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/jpeg;base64," +
                                escapeJsonString(imgB64) + "\"}}]}]}";
            }
        }
    }

    const wchar_t* userAgent = codexClient ? L"codex_cli_rs" : L"YandexUchebnikSolver/1.0";
    auto send = [&](const std::string& payload, int timeout) {
        if (progress) progress("request", endpoint.c_str());
        ULONGLONG started = GetTickCount64();
        HttpResponse response = executeHttp("POST", endpoint, headers, payload, timeout, userAgent, progress);
        if (progress) {
            std::string diagnostic = "{\"status\":" + std::to_string(response.statusCode) +
                ",\"milliseconds\":" + std::to_string(GetTickCount64() - started) +
                ",\"winError\":" + std::to_string(response.winError) + "}";
            progress("http_complete", diagnostic.c_str());
        }
        return response;
    };
    HttpResponse resp = imgB64.empty()
        ? send(textPayload, 120000)
        : send(visionPayload, 120000);
    if (useResponses && progress && (resp.statusCode == 400 || resp.statusCode == 422) &&
        (resp.body.find("summary") != std::string::npos || resp.body.find("reasoning") != std::string::npos)) {
        progress("stage", "summary_unsupported");
        for (std::string* payload : { &textPayload, &visionPayload }) {
            std::string option = ",\"reasoning\":{\"summary\":\"auto\"}";
            size_t pos = payload->find(option);
            if (pos != std::string::npos) payload->erase(pos, option.size());
        }
        resp = send(imgB64.empty() ? textPayload : visionPayload, 120000);
    }
    if (!imgB64.empty() && (resp.statusCode == 400 || resp.statusCode == 422)) {
        if (progress) progress("stage", "text_retry");
        resp = send(textPayload, 120000);
    }
    if (!resp.error.empty()) {
        writeOutput(resp.error, outBuf, outBufSize);
        return -1;
    }

    if (resp.statusCode < 200 || resp.statusCode >= 300) {
        std::string errMsg;
        if (findJsonStringFieldAfter(resp.body, "\"error\"", "message", errMsg)) {
            writeOutput("API HTTP " + std::to_string(resp.statusCode) + ": " + errMsg, outBuf, outBufSize);
        } else {
            writeOutput("API HTTP " + std::to_string(resp.statusCode) + ": " + resp.body, outBuf, outBufSize);
        }
        return -1;
    }

    std::string content;
    bool ok = false;
    if (prov == "gemini") {
        ok = findJsonStringFieldAfter(resp.body, "\"candidates\"", "text", content);
    } else if (useResponses) {
        ok = extractResponseText(resp.body, content);
        if (progress) {
            std::string summary;
            if (extractTypedResponseText(resp.body, summary, "summary_text")) progress("summary", summary.c_str());
        }
    } else {
        ok = findJsonStringFieldAfter(resp.body, "\"choices\"", "content", content);
    }

    if (!ok || content.empty()) {
        writeOutput("Failed to parse LLM response: missing completed answer", outBuf, outBufSize);
        return -1;
    }

    if (content.size() >= static_cast<size_t>(outBufSize)) {
        writeOutput("API answer exceeds output buffer", outBuf, outBufSize);
        return -1;
    }
    writeOutput(stripMarkdownFences(content), outBuf, outBufSize);
    return 0;
}

SOLVER_API int ys_solve_task_vision(
    const char* provider, const char* baseUrl, const char* apiKey, const char* model,
    const char* systemPromptUtf8, const char* promptUtf8, const char* imageBase64Utf8,
    double temperature, char* outBuf, int outBufSize) {
    return ys_solve_task_observed(provider, baseUrl, apiKey, model, systemPromptUtf8,
        promptUtf8, imageBase64Utf8, temperature, outBuf, outBufSize, nullptr);
}

SOLVER_API int ys_solve_task_ex(
    const char* provider,
    const char* baseUrl,
    const char* apiKey,
    const char* model,
    const char* systemPromptUtf8,
    const char* promptUtf8,
    double temperature,
    char* outBuf,
    int outBufSize) {
    return ys_solve_task_vision(provider, baseUrl, apiKey, model, systemPromptUtf8, promptUtf8, "", temperature, outBuf, outBufSize);
}

SOLVER_API int ys_solve_task(
    const char* provider,
    const char* baseUrl,
    const char* apiKey,
    const char* model,
    const char* promptUtf8,
    char* outBuf,
    int outBufSize) {
    return ys_solve_task_ex(provider, baseUrl, apiKey, model, "", promptUtf8, 0.1, outBuf, outBufSize);
}

}
