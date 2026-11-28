using System;
using System.IO;
using System.Reflection;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    internal static class NativeSolverBridge
    {
        private const string DllName = "SolverCore.dll";
        private const int BufferSize = 262144;
        private static readonly HttpGetFunction NativeHttpGet;
        private static readonly SolveTaskFunction NativeSolveTask;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int HttpGetFunction(
            byte[] url,
            [Out] byte[] outBuf,
            int outBufSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RequestProgress(IntPtr eventType, IntPtr textUtf8);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SolveTaskFunction(
            byte[] provider,
            byte[] baseUrl,
            byte[] apiKey,
            byte[] model,
            byte[] systemPromptUtf8,
            byte[] promptUtf8,
            byte[] imageBase64Utf8,
            double temperature,
            [Out] byte[] outBuf,
            int outBufSize,
            RequestProgress progress);

        static NativeSolverBridge()
        {
            IntPtr library = EnsureNativeLibraryLoaded();
            IntPtr httpGet = GetProcAddress(library, "ys_http_get");
            IntPtr solveTask = GetProcAddress(library, "ys_solve_task_observed");
            if (httpGet == IntPtr.Zero || solveTask == IntPtr.Zero)
                throw new InvalidOperationException("Встроенная SolverCore.dll не содержит необходимых функций. Скачайте полную сборку.");
            NativeHttpGet = (HttpGetFunction)Marshal.GetDelegateForFunctionPointer(httpGet, typeof(HttpGetFunction));
            NativeSolveTask = (SolveTaskFunction)Marshal.GetDelegateForFunctionPointer(solveTask, typeof(SolveTaskFunction));
        }

        private static IntPtr EnsureNativeLibraryLoaded()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(DllName))
            {
                if (stream == null) throw new InvalidOperationException("В приложении отсутствует SolverCore.dll. Скачайте полную сборку.");
                byte[] bytes;
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                }
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                string extractDir = Path.Combine(Path.GetTempPath(), "EduToolsNative", hash);
                Directory.CreateDirectory(extractDir);
                string path = Path.Combine(extractDir, DllName);
                bool matches = false;
                if (File.Exists(path))
                {
                    using (var sha = SHA256.Create())
                    using (var file = File.OpenRead(path))
                        matches = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") == hash;
                }
                if (!matches) File.WriteAllBytes(path, bytes);
                IntPtr library = LoadLibrary(path);
                if (library == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось загрузить встроенную SolverCore.dll.");
                return library;
            }
        }

        private static byte[] ToUtf8Z(string value)
        {
            byte[] raw = Encoding.UTF8.GetBytes(value ?? string.Empty);
            byte[] z = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, z, 0, raw.Length);
            return z;
        }

        private static string FromUtf8Z(byte[] buf)
        {
            int len = Array.IndexOf(buf, (byte)0);
            if (len < 0)
            {
                len = buf.Length;
            }
            return Encoding.UTF8.GetString(buf, 0, len);
        }

        public static string HttpGet(string url)
        {
            byte[] outBuf = new byte[BufferSize];
            int rc = NativeHttpGet(ToUtf8Z(url), outBuf, outBuf.Length);
            string text = FromUtf8Z(outBuf);
            if (rc != 0)
            {
                throw new InvalidOperationException(text);
            }
            return text;
        }

        public static string SolveTask(
            string providerUiName,
            string baseUrl,
            string apiKey,
            string model,
            string systemPrompt,
            string prompt,
            double temperature,
            string imageBase64 = null,
            Action<string, string> progress = null,
            Action<ApiDiagnostic> completed = null)
        {
            string nativeProvider = providerUiName == "Google Gemini" ? "gemini" : "openai";
            var diagnostic = new ApiDiagnostic
            {
                Provider = ApiDiagnostic.Redact(providerUiName, apiKey),
                Model = ApiDiagnostic.Redact(model, apiKey),
                Address = "Запрос не отправлен"
            };
            var json = new JavaScriptSerializer();
            RequestProgress observer = (eventPtr, textPtr) =>
            {
                string kind = Marshal.PtrToStringAnsi(eventPtr);
                int length = 0;
                while (Marshal.ReadByte(textPtr, length) != 0) length++;
                byte[] bytes = new byte[length];
                Marshal.Copy(textPtr, bytes, 0, length);
                string value = Encoding.UTF8.GetString(bytes);
                if (kind == "request")
                {
                    diagnostic.Address = ApiDiagnostic.SafeAddress(value, apiKey);
                    diagnostic.Attempts++;
                    value = diagnostic.Address;
                }
                else if (kind == "http_complete")
                {
                    var fields = json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(value);
                    diagnostic.Status = Convert.ToInt32(fields["status"]);
                    diagnostic.Milliseconds += Convert.ToInt64(fields["milliseconds"]);
                    diagnostic.WinError = Convert.ToInt32(fields["winError"]);
                }
                if (progress != null) progress(kind, ApiDiagnostic.Redact(value, apiKey));
            };
            byte[] outBuf = new byte[BufferSize];
            int rc = NativeSolveTask(
                ToUtf8Z(nativeProvider),
                ToUtf8Z(baseUrl),
                ToUtf8Z(apiKey),
                ToUtf8Z(model),
                ToUtf8Z(systemPrompt),
                ToUtf8Z(prompt),
                ToUtf8Z(imageBase64 ?? string.Empty),
                temperature,
                outBuf,
                outBuf.Length,
                observer);
            GC.KeepAlive(observer);
            string text = FromUtf8Z(outBuf);
            diagnostic.Result = rc == 0 ? "API ответил успешно." : ApiDiagnostic.ExplainError(diagnostic.Status, diagnostic.WinError, text);
            if (completed != null) completed(diagnostic);
            if (rc != 0)
            {
                throw new InvalidOperationException(diagnostic.Result);
            }
            return text;
        }
    }
}
