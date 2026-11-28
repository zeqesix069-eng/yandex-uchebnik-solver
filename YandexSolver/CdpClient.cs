using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    public sealed class CdpClient : IDisposable
    {
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
        private readonly SemaphoreSlim _commandGate = new SemaphoreSlim(1, 1);
        private ClientWebSocket _socket;
        private int _nextId;

        public PageHighlights Highlights { get; private set; }

        public CdpClient()
        {
            Highlights = new PageHighlights(this);
        }

        public bool IsConnected
        {
            get { return _socket != null && _socket.State == WebSocketState.Open; }
        }

        public static string FindTargetWebSocketUrl(int port)
        {
            string raw = NativeSolverBridge.HttpGet(string.Format("http://127.0.0.1:{0}/json", port));
            var serializer = new JavaScriptSerializer();
            object[] targets = serializer.Deserialize<object[]>(raw);
            if (targets == null || targets.Length == 0)
            {
                throw new InvalidOperationException("В браузере не найдено ни одной вкладки.");
            }

            string fallbackWs = null;
            foreach (object item in targets)
            {
                var dict = item as Dictionary<string, object>;
                if (dict == null)
                {
                    continue;
                }

                string type = dict.ContainsKey("type") ? Convert.ToString(dict["type"]) : string.Empty;
                if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string url = dict.ContainsKey("url") ? Convert.ToString(dict["url"]) : string.Empty;
                string ws = dict.ContainsKey("webSocketDebuggerUrl") ? Convert.ToString(dict["webSocketDebuggerUrl"]) : string.Empty;
                if (string.IsNullOrEmpty(ws))
                {
                    continue;
                }

                if (url.IndexOf("education.yandex.ru", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return ws;
                }

                if (fallbackWs == null)
                {
                    fallbackWs = ws;
                }
            }

            if (fallbackWs == null)
            {
                throw new InvalidOperationException("Не найдена доступная вкладка CDP.");
            }

            return fallbackWs;
        }

        public async Task ConnectAsync(string wsUrl, CancellationToken ct)
        {
            Disconnect();
            _socket = new ClientWebSocket();
            await _socket.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
        }

        public void Disconnect()
        {
            Highlights.Reset();
            if (_socket != null)
            {
                try
                {
                    _socket.Dispose();
                }
                catch
                {
                }
                _socket = null;
            }
        }

        public Task<object> EvaluateAsync(string expression, CancellationToken ct)
        {
            return EvaluateAsync(expression, null, ct);
        }

        public async Task<object> EvaluateAsync(string expression, int? contextId, CancellationToken ct)
        {
            var evalParams = new Dictionary<string, object>
            {
                { "expression", expression },
                { "returnByValue", true },
                { "awaitPromise", true }
            };
            if (contextId.HasValue)
            {
                evalParams["contextId"] = contextId.Value;
            }

            Dictionary<string, object> resultWrapper = await SendCommandAsync("Runtime.evaluate", evalParams, ct).ConfigureAwait(false);
            if (resultWrapper == null)
            {
                return null;
            }

            if (resultWrapper.ContainsKey("exceptionDetails"))
            {
                throw new InvalidOperationException("JS error: " + _json.Serialize(resultWrapper["exceptionDetails"]));
            }

            var inner = resultWrapper.ContainsKey("result") ? resultWrapper["result"] as Dictionary<string, object> : null;
            if (inner == null || !inner.ContainsKey("value"))
            {
                return null;
            }

            return inner["value"];
        }

        public async Task<List<int>> GetChildFrameContextIdsAsync(CancellationToken ct)
        {
            var contexts = new List<int>();
            try
            {
                Dictionary<string, object> treeRes = await SendCommandAsync("Page.getFrameTree", new Dictionary<string, object>(), ct).ConfigureAwait(false);
                if (treeRes == null || !treeRes.ContainsKey("frameTree"))
                {
                    return contexts;
                }

                var frameIds = new List<string>();
                CollectChildFrameIds(treeRes["frameTree"] as Dictionary<string, object>, true, frameIds);
                foreach (string frameId in frameIds)
                {
                    try
                    {
                        var isoParams = new Dictionary<string, object>
                        {
                            { "frameId", frameId },
                            { "worldName", "ys_iso" },
                            { "grantUniveralAccess", true }
                        };
                        Dictionary<string, object> isoRes = await SendCommandAsync("Page.createIsolatedWorld", isoParams, ct).ConfigureAwait(false);
                        if (isoRes != null && isoRes.ContainsKey("executionContextId"))
                        {
                            contexts.Add(Convert.ToInt32(isoRes["executionContextId"]));
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return contexts;
        }

        private static void CollectChildFrameIds(Dictionary<string, object> node, bool isRoot, List<string> outIds)
        {
            if (node == null) return;
            if (!isRoot && node.ContainsKey("frame"))
            {
                var frame = node["frame"] as Dictionary<string, object>;
                if (frame != null && frame.ContainsKey("id"))
                {
                    outIds.Add(Convert.ToString(frame["id"]));
                }
            }
            if (node.ContainsKey("childFrames") && node["childFrames"] is ArrayList)
            {
                foreach (object child in (ArrayList)node["childFrames"])
                {
                    CollectChildFrameIds(child as Dictionary<string, object>, false, outIds);
                }
            }
        }

        public async Task<string> CaptureScreenshotBase64Async(CancellationToken ct)
        {
            var p = new Dictionary<string, object>
            {
                { "format", "jpeg" },
                { "quality", 75 }
            };
            return await Highlights.CaptureAsync(p, ct).ConfigureAwait(false);
        }

        public async Task<string> CaptureClipBase64Async(double x, double y, double width, double height, CancellationToken ct)
        {
            var p = new Dictionary<string, object>
            {
                { "format", "png" },
                { "clip", new Dictionary<string, object>
                    {
                        { "x", Math.Max(0, x) },
                        { "y", Math.Max(0, y) },
                        { "width", Math.Max(1, width) },
                        { "height", Math.Max(1, height) },
                        { "scale", 2 }
                    }
                }
            };
            return await Highlights.CaptureAsync(p, ct).ConfigureAwait(false);
        }

        public async Task<string> CaptureElementScreenshotBase64Async(string expression, int? contextId, CancellationToken ct)
        {
            object canvas = await EvaluateAsync(@"(function(image) {
                if (!image || !image.complete || !image.naturalWidth) return '';
                try {
                    var canvas = document.createElement('canvas');
                    canvas.width = image.naturalWidth;
                    canvas.height = image.naturalHeight;
                    var drawing = canvas.getContext('2d');
                    drawing.fillStyle = '#ffffff';
                    drawing.fillRect(0, 0, canvas.width, canvas.height);
                    drawing.drawImage(image, 0, 0);
                    return canvas.toDataURL('image/jpeg', 0.85).split(',')[1];
                } catch (e) { return ''; }
            })(" + expression + ")", contextId, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(Convert.ToString(canvas))) return Convert.ToString(canvas);
            string group = "edutools-capture-" + Guid.NewGuid().ToString("N");
            Task<string> capture = CaptureElementCoreAsync(expression, contextId, group, ct);
            await Task.WhenAny(capture).ConfigureAwait(false);
            if (IsConnected)
            {
                using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    await SendCommandAsync("Runtime.releaseObjectGroup", new Dictionary<string, object> { { "objectGroup", group } }, cleanup.Token).ConfigureAwait(false);
            }
            return await capture.ConfigureAwait(false);
        }

        private async Task<string> CaptureElementCoreAsync(string expression, int? contextId, string group, CancellationToken ct)
        {
            var parameters = new Dictionary<string, object>
            {
                { "expression", expression }, { "returnByValue", false }, { "objectGroup", group }
            };
            if (contextId.HasValue) parameters["contextId"] = contextId.Value;
            Dictionary<string, object> evaluation = await SendCommandAsync("Runtime.evaluate", parameters, ct).ConfigureAwait(false);
            if (evaluation.ContainsKey("exceptionDetails"))
                throw new InvalidOperationException("Не удалось прочитать картинку: " + _json.Serialize(evaluation["exceptionDetails"]));
            var image = evaluation["result"] as Dictionary<string, object>;
            if (image == null || !image.ContainsKey("objectId")) return string.Empty;
            Dictionary<string, object> layout = await SendCommandAsync("DOM.getBoxModel", new Dictionary<string, object> { { "objectId", image["objectId"] } }, ct).ConfigureAwait(false);
            var model = layout["model"] as Dictionary<string, object>;
            var quad = model["content"] as ArrayList;
            Dictionary<string, object> metrics = await SendCommandAsync("Page.getLayoutMetrics", new Dictionary<string, object>(), ct).ConfigureAwait(false);
            var viewport = metrics["cssLayoutViewport"] as Dictionary<string, object>;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            for (int i = 0; i < 8; i += 2)
            {
                double x = Convert.ToDouble(quad[i]), y = Convert.ToDouble(quad[i + 1]);
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
            return await Highlights.CaptureAsync(new Dictionary<string, object>
            {
                { "format", "jpeg" }, { "quality", 85 }, { "captureBeyondViewport", true },
                { "clip", new Dictionary<string, object>
                    {
                        { "x", left + Convert.ToDouble(viewport["pageX"]) }, { "y", top + Convert.ToDouble(viewport["pageY"]) },
                        { "width", right - left }, { "height", bottom - top }, { "scale", 1 }
                    }
                }
            }, ct).ConfigureAwait(false);
        }

        public async Task ClickElementAsync(string expression, int? contextId, CancellationToken ct)
        {
            string group = "edutools-click-" + Guid.NewGuid().ToString("N");
            Task click = ClickElementCoreAsync(expression, contextId, group, ct);
            await Task.WhenAny(click).ConfigureAwait(false);
            if (IsConnected)
            {
                using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    await SendCommandAsync("Runtime.releaseObjectGroup", new Dictionary<string, object> { { "objectGroup", group } }, cleanup.Token).ConfigureAwait(false);
            }
            await click.ConfigureAwait(false);
        }

        private async Task ClickElementCoreAsync(string expression, int? contextId, string group, CancellationToken ct)
        {
            var parameters = new Dictionary<string, object>
            {
                { "expression", expression }, { "returnByValue", false }, { "awaitPromise", true }, { "objectGroup", group }
            };
            if (contextId.HasValue) parameters["contextId"] = contextId.Value;
            Dictionary<string, object> evaluation = await SendCommandAsync("Runtime.evaluate", parameters, ct).ConfigureAwait(false);
            if (evaluation.ContainsKey("exceptionDetails"))
                throw new InvalidOperationException("Не удалось найти область для клика: " + _json.Serialize(evaluation["exceptionDetails"]));
            var element = evaluation["result"] as Dictionary<string, object>;
            if (element == null || !element.ContainsKey("objectId"))
                throw new InvalidOperationException("Область для клика больше не найдена на странице.");
            string objectId = Convert.ToString(element["objectId"]);
            var node = new Dictionary<string, object> { { "objectId", objectId } };
            await SendCommandAsync("DOM.scrollIntoViewIfNeeded", node, ct).ConfigureAwait(false);
            Dictionary<string, object> layout = await SendCommandAsync("DOM.getContentQuads", node, ct).ConfigureAwait(false);
            var quads = layout["quads"] as ArrayList;
            if (quads == null || quads.Count == 0)
                throw new InvalidOperationException("У области нет доступного места для клика.");
            var quad = quads[0] as ArrayList;
            if (quad == null || quad.Count != 8)
                throw new InvalidOperationException("Не удалось определить положение области.");
            double x = 0, y = 0;
            for (int i = 0; i < 8; i += 2)
            {
                x += Convert.ToDouble(quad[i]) / 4;
                y += Convert.ToDouble(quad[i + 1]) / 4;
            }
            int clickX = (int)Math.Round(x), clickY = (int)Math.Round(y);
            Dictionary<string, object> metrics = await SendCommandAsync("Page.getLayoutMetrics", new Dictionary<string, object>(), ct).ConfigureAwait(false);
            var viewport = metrics["cssLayoutViewport"] as Dictionary<string, object>;
            Dictionary<string, object> hit = await SendCommandAsync("DOM.getNodeForLocation", new Dictionary<string, object>
            {
                { "x", (int)Math.Round(x + Convert.ToDouble(viewport["pageX"])) },
                { "y", (int)Math.Round(y + Convert.ToDouble(viewport["pageY"])) }
            }, ct).ConfigureAwait(false);
            var resolve = new Dictionary<string, object> { { "backendNodeId", hit["backendNodeId"] }, { "objectGroup", group } };
            if (contextId.HasValue) resolve["executionContextId"] = contextId.Value;
            Dictionary<string, object> resolved = await SendCommandAsync("DOM.resolveNode", resolve, ct).ConfigureAwait(false);
            var hitObject = resolved["object"] as Dictionary<string, object>;
            Dictionary<string, object> check = await SendCommandAsync("Runtime.callFunctionOn", new Dictionary<string, object>
            {
                { "objectId", objectId },
                { "functionDeclaration", "function(node){return this.isConnected && (this===node || this.contains(node));}" },
                { "arguments", new object[] { new Dictionary<string, object> { { "objectId", hitObject["objectId"] } } } },
                { "returnByValue", true }
            }, ct).ConfigureAwait(false);
            var result = check["result"] as Dictionary<string, object>;
            if (check.ContainsKey("exceptionDetails") || result == null || !result.ContainsKey("value") || !Convert.ToBoolean(result["value"]))
                throw new InvalidOperationException("Область перекрыта другим элементом. Клик отменён.");
            await ClickAtAsync(clickX, clickY, ct).ConfigureAwait(false);
        }

        public async Task ClickAtAsync(int x, int y, CancellationToken ct)
        {
            await DispatchMouseAsync("mouseMoved", x, y, "none", 0, ct).ConfigureAwait(false);
            await Task.Delay(20, ct).ConfigureAwait(false);
            await DispatchMouseAsync("mousePressed", x, y, "left", 1, ct).ConfigureAwait(false);
            await Task.Delay(30, ct).ConfigureAwait(false);
            await DispatchMouseAsync("mouseReleased", x, y, "left", 1, ct).ConfigureAwait(false);
        }

        public async Task DragAsync(int fromX, int fromY, int toX, int toY, CancellationToken ct)
        {
            await DispatchMouseAsync("mouseMoved", fromX, fromY, "none", 0, ct).ConfigureAwait(false);
            await Task.Delay(30, ct).ConfigureAwait(false);
            await DispatchMouseAsync("mousePressed", fromX, fromY, "left", 1, ct).ConfigureAwait(false);
            await Task.Delay(40, ct).ConfigureAwait(false);
            const int steps = 10;
            for (int i = 1; i <= steps; i++)
            {
                int x = fromX + (toX - fromX) * i / steps;
                int y = fromY + (toY - fromY) * i / steps;
                await DispatchMouseAsync("mouseMoved", x, y, "left", 1, ct).ConfigureAwait(false);
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
            await Task.Delay(40, ct).ConfigureAwait(false);
            await DispatchMouseAsync("mouseReleased", toX, toY, "left", 1, ct).ConfigureAwait(false);
        }

        private Task DispatchMouseAsync(string type, int x, int y, string button, int clickCount, CancellationToken ct)
        {
            int buttons = (button == "left" && type != "mouseReleased") ? 1 : 0;
            var p = new Dictionary<string, object>
            {
                { "type", type },
                { "x", x },
                { "y", y },
                { "button", button },
                { "buttons", buttons },
                { "clickCount", clickCount }
            };
            return SendCommandAsync("Input.dispatchMouseEvent", p, ct);
        }

        public async Task<Dictionary<string, object>> SendCommandAsync(string method, Dictionary<string, object> parameters, CancellationToken ct)
        {
            await _commandGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await ExchangeAsync(method, parameters, ct).ConfigureAwait(false);
            }
            finally
            {
                _commandGate.Release();
            }
        }

        private async Task<Dictionary<string, object>> ExchangeAsync(string method, Dictionary<string, object> parameters, CancellationToken ct)
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("Нет подключения к браузеру.");
            }

            int id = Interlocked.Increment(ref _nextId);
            var payload = new Dictionary<string, object>
            {
                { "id", id },
                { "method", method },
                { "params", parameters ?? new Dictionary<string, object>() }
            };

            string reqText = _json.Serialize(payload);
            byte[] reqBytes = Encoding.UTF8.GetBytes(reqText);
            await _socket.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

            while (true)
            {
                string msg = await ReceiveTextAsync(ct).ConfigureAwait(false);
                var doc = _json.Deserialize<Dictionary<string, object>>(msg);
                if (doc == null || !doc.ContainsKey("id"))
                {
                    continue;
                }

                if (Convert.ToInt32(doc["id"]) != id)
                {
                    continue;
                }

                if (doc.ContainsKey("error"))
                {
                    throw new InvalidOperationException("CDP error: " + _json.Serialize(doc["error"]));
                }

                return doc.ContainsKey("result") ? doc["result"] as Dictionary<string, object> : null;
            }
        }

        private async Task<string> ReceiveTextAsync(CancellationToken ct)
        {
            var buffer = new byte[16384];
            using (var ms = new MemoryStream())
            {
                while (true)
                {
                    WebSocketReceiveResult res = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        throw new InvalidOperationException("Соединение с браузером закрыто.");
                    }
                    ms.Write(buffer, 0, res.Count);
                    if (res.EndOfMessage)
                    {
                        break;
                    }
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
