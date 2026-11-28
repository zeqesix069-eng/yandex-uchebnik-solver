using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    public sealed class PageHighlights
    {
        private readonly CdpClient _cdp;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private int? _contextId;

        private const string ShowScript = @"(function(markers) {
            if (window.__edutoolsHighlights) window.__edutoolsHighlights.clear();
            var entries = markers.map(function(marker) {
                return { element: document.querySelector(marker.Selector), kind: marker.Kind, index: marker.Index };
            }).filter(function(entry) { return !!entry.element; });
            if (!entries.length) return 0;
            var host = document.createElement('edutools-highlights');
            host.id = 'edutools-highlights';
            host.setAttribute('aria-hidden', 'true');
            host.style.cssText = 'all:initial!important;position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;display:block!important;pointer-events:none!important;z-index:2147483647!important;';
            var shadow = host.attachShadow({ mode: 'open' });
            var style = document.createElement('style');
            style.textContent = '.frame{position:absolute;box-sizing:border-box;border:2px solid var(--ink);border-radius:4px;pointer-events:none!important}.point{border-style:dashed;border-radius:50%}.badge{position:absolute;z-index:1;box-sizing:border-box;height:20px;padding:1px 5px;border-radius:3px;background:var(--ink);color:white;font:600 12px/18px Segoe UI,Arial,sans-serif;white-space:nowrap;pointer-events:none!important;user-select:none}.control{--ink:#1d4ed8}.card{--ink:#92400e}.target{--ink:#166534}.region{--ink:#1d4ed8}';
            shadow.appendChild(style);
            entries.forEach(function(entry) {
                var frame = document.createElement('div');
                frame.className = 'frame ' + entry.kind;
                frame.dataset.kind = entry.kind;
                frame.dataset.index = entry.index;
                var badge = document.createElement('span');
                badge.className = 'badge';
                badge.textContent = (entry.kind === 'card' ? 'Карточка ' : entry.kind === 'target' ? 'Место ' : entry.kind === 'region' ? 'Область ' : 'Поле ') + (entry.index + 1);
                frame.appendChild(badge);
                shadow.appendChild(frame);
                entry.frame = frame;
                entry.badge = badge;
            });
            document.documentElement.appendChild(host);
            entries.forEach(function(entry) { entry.labelWidth = entry.badge.offsetWidth; });
            var address = location.href;
            var frameId = 0;
            var cleared = false;
            var overlay = { clear: clear, setVisible: function(visible) {
                host.style.setProperty('visibility', visible ? 'visible' : 'hidden', 'important');
                return true;
            } };
            window.__edutoolsHighlights = overlay;
            function clear() {
                if (cleared) return;
                cleared = true;
                cancelAnimationFrame(frameId);
                window.removeEventListener('pagehide', clear);
                host.remove();
                if (window.__edutoolsHighlights === overlay) delete window.__edutoolsHighlights;
            }
            function render() {
                if (location.href !== address || !host.isConnected || !entries.some(function(entry) { return entry.element.isConnected; })) {
                    clear();
                    return;
                }
                var labels = [];
                var geometry = entries.map(function(entry) {
                    var element = entry.element;
                    var r = element.getBoundingClientRect();
                    var computed = window.getComputedStyle(element);
                    var point = entry.kind === 'target' && (r.width === 0 || r.height === 0);
                    var visible = element.isConnected && element.getClientRects().length && computed.visibility !== 'hidden' && computed.display !== 'none' && (point || (r.width > 0 && r.height > 0)) && r.right >= 0 && r.bottom >= 0 && r.left < window.innerWidth && r.top < window.innerHeight;
                    return { rect: r, point: point, visible: visible };
                });
                entries.forEach(function(entry, i) {
                    var r = geometry[i].rect;
                    var point = geometry[i].point;
                    entry.frame.style.display = geometry[i].visible ? 'block' : 'none';
                    if (!geometry[i].visible) return;
                    var x = point ? r.left + r.width / 2 - 12 : r.left;
                    var y = point ? r.top + r.height / 2 - 12 : r.top;
                    entry.frame.classList.toggle('point', point);
                    entry.frame.style.left = x + 'px';
                    entry.frame.style.top = y + 'px';
                    entry.frame.style.width = (point ? 24 : r.width) + 'px';
                    entry.frame.style.height = (point ? 24 : r.height) + 'px';
                    var labelWidth = entry.labelWidth;
                    var labelX = Math.max(0, Math.min(x, window.innerWidth - labelWidth));
                    var labelY = Math.max(0, Math.min(y - 21, window.innerHeight - 21));
                    function overlaps(top) {
                        return labels.some(function(label) { return labelX < label.x + label.width + 2 && labelX + labelWidth + 2 > label.x && top < label.y + 21 && top + 21 > label.y; });
                    }
                    var preferredY = labelY;
                    while (overlaps(labelY) && labelY + 42 <= window.innerHeight) labelY += 21;
                    if (overlaps(labelY)) {
                        labelY = preferredY;
                        while (overlaps(labelY) && labelY >= 21) labelY -= 21;
                    }
                    labels.push({ x: labelX, y: labelY, width: labelWidth });
                    entry.badge.style.left = (labelX - x) + 'px';
                    entry.badge.style.top = (labelY - y) + 'px';
                });
                frameId = requestAnimationFrame(render);
            }
            window.addEventListener('pagehide', clear);
            render();
            return entries.length;
        })";

        public bool IsVisible { get; private set; }

        internal PageHighlights(CdpClient cdp)
        {
            _cdp = cdp;
        }

        public async Task<int> ShowAsync(PageTaskState state, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ClearAsync(ct).ConfigureAwait(false);
                _contextId = state.TargetContextId;
                string markers = new JavaScriptSerializer().Serialize(state.Markers);
                object result = await EvaluateAsync(ShowScript + "(" + markers + ")", ct).ConfigureAwait(false);
                int count = Convert.ToInt32(result);
                IsVisible = count > 0;
                return count;
            }
            finally { _gate.Release(); }
        }

        public async Task HideAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try { await ClearAsync(ct).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private async Task ClearAsync(CancellationToken ct)
        {
            if (IsVisible && _cdp.IsConnected)
                await EvaluateAsync("(function(){if(window.__edutoolsHighlights)window.__edutoolsHighlights.clear();return true;})()", ct).ConfigureAwait(false);
            Reset();
        }

        internal void Reset()
        {
            IsVisible = false;
            _contextId = null;
        }

        internal async Task<string> CaptureAsync(Dictionary<string, object> parameters, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bool hidden = await SetVisibilityAsync(false, ct).ConfigureAwait(false);
                Task<Dictionary<string, object>> capture = _cdp.SendCommandAsync("Page.captureScreenshot", parameters, ct);
                await Task.WhenAny(capture).ConfigureAwait(false);
                if (hidden && _cdp.IsConnected)
                {
                    using (var restore = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        await SetVisibilityAsync(true, restore.Token).ConfigureAwait(false);
                }
                Dictionary<string, object> result = await capture.ConfigureAwait(false);
                return result != null && result.ContainsKey("data") ? Convert.ToString(result["data"]) : string.Empty;
            }
            finally { _gate.Release(); }
        }

        private async Task<bool> SetVisibilityAsync(bool visible, CancellationToken ct)
        {
            if (!IsVisible || !_cdp.IsConnected) return false;
            object result = await EvaluateAsync("!!window.__edutoolsHighlights && window.__edutoolsHighlights.setVisible(" + (visible ? "true" : "false") + ")", ct).ConfigureAwait(false);
            if (!Convert.ToBoolean(result)) IsVisible = false;
            return Convert.ToBoolean(result);
        }

        private async Task<object> EvaluateAsync(string script, CancellationToken ct)
        {
            try
            {
                return await _cdp.EvaluateAsync(script, _contextId, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException error)
            {
                if (!error.Message.Contains("Cannot find context") && !error.Message.Contains("Execution context was destroyed")) throw;
                IsVisible = false;
                _contextId = null;
                return false;
            }
        }
    }
}
