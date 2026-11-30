using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    public sealed class PageTaskState
    {
        public string Url { get; set; }
        public string QuestionText { get; set; }
        public bool HasSubmit { get; set; }
        public bool HasNext { get; set; }
        public bool HasFinish { get; set; }
        public bool HasRetry { get; set; }
        public bool IsCorrectBanner { get; set; }
        public bool IsErrorBanner { get; set; }
        public int? TargetContextId { get; set; }
        public List<TaskControl> Controls { get; set; }
        public List<DragNode> DragItems { get; set; }
        public List<DragNode> DropTargets { get; set; }
        public List<TaskMarker> Markers { get; set; }
        public bool IsReorderList { get; set; }
        public bool IsDragImage { get; set; }
        public bool IsDragInProgress { get; set; }
        public string DragImageSource { get; set; }
        public bool IsImageChoice { get; set; }
        public string ImageChoiceSource { get; set; }
        public bool IsProgramTask { get; set; }
        public bool CanRunProgram { get; set; }
        public bool CanSubmitProgram { get; set; }
        public bool ProgramTestsFailed { get; set; }
        public string ProgramExample { get; set; }
        public bool HasVisuals { get; set; }
        public string ScreenshotBase64 { get; set; }

        public PageTaskState()
        {
            Controls = new List<TaskControl>();
            DragItems = new List<DragNode>();
            DropTargets = new List<DragNode>();
            Markers = new List<TaskMarker>();
        }
    }

    public sealed class TaskMarker
    {
        public string Kind { get; set; }
        public int Index { get; set; }
        public string Selector { get; set; }
    }

    public sealed class DragNode
    {
        public int Index { get; set; }
        public string Label { get; set; }
        public string Key { get; set; }
        public int? TargetIndex { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
    }

    public sealed class TaskControl
    {
        public int Index { get; set; }
        public string Kind { get; set; }
        public string Label { get; set; }
        public string Value { get; set; }
        public bool Checked { get; set; }
    }

    public sealed partial class LessonAutomation
    {
        private readonly CdpClient _cdp;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

        private const string MarkerScript = @"function marker(el, kind, index) {
            var path = [];
            for (var node = el; node && node.nodeType === 1; node = node.parentElement) {
                var position = 1;
                for (var sibling = node.previousElementSibling; sibling; sibling = sibling.previousElementSibling) position++;
                path.unshift(node.tagName.toLowerCase() + ':nth-child(' + position + ')');
            }
            return { kind: kind, index: index, selector: path.join(' > ') };
        }";

        private const string DragImageScript = @"(function(includeImages) {" + MarkerScript + @"
            function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
            function visible(el, allowPoint) {
                if (!el || !el.getClientRects().length) return false;
                var r = el.getBoundingClientRect();
                var st = window.getComputedStyle(el);
                return (allowPoint || (r.width > 0 && r.height > 0)) && st.display !== 'none' && st.visibility !== 'hidden';
            }
            function toPng2x(img, sx, sy, sw, sh) {
                if (!includeImages || !img || !img.complete || !img.naturalWidth || sw <= 0 || sh <= 0) return '';
                try {
                    var c = document.createElement('canvas');
                    c.width = Math.max(20, Math.round(sw * 2));
                    c.height = Math.max(20, Math.round(sh * 2));
                    var ctx = c.getContext('2d');
                    ctx.fillStyle = '#ffffff';
                    ctx.fillRect(0, 0, c.width, c.height);
                    ctx.drawImage(img, sx, sy, sw, sh, 0, 0, c.width, c.height);
                    return c.toDataURL('image/png');
                } catch (e) { return ''; }
            }
            var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
            var container = root.querySelector('.marker-dragimage');
            if (!visible(container, false)) return JSON.stringify({ hasDragImage: false });
            var bg = container.querySelector('img.marker-dragimage__background');
            var bgRect = bg ? bg.getBoundingClientRect() : container.getBoundingClientRect();
            var scaleX = bg && bgRect.width > 0 ? bg.naturalWidth / bgRect.width : 1;
            var scaleY = bg && bgRect.height > 0 ? bg.naturalHeight / bgRect.height : 1;
            function crop(x, y, w, h) {
                var sx = Math.max(0, (x - bgRect.left) * scaleX);
                var sy = Math.max(0, (y - bgRect.top) * scaleY);
                var sw = Math.min(bg ? bg.naturalWidth - sx : 0, w * scaleX);
                var sh = Math.min(bg ? bg.naturalHeight - sy : 0, h * scaleY);
                return toPng2x(bg, sx, sy, sw, sh);
            }
            var targets = [];
            var markers = [];
            var fields = container.querySelectorAll('.marker-dragimage__field');
            for (var j = 0; j < fields.length; j++) {
                var f = fields[j];
                if (!visible(f, true)) continue;
                var fr = f.getBoundingClientRect();
                var cx = Math.round(fr.left + fr.width / 2);
                var cy = Math.round(fr.top + fr.height / 2);
                targets.push({ index: targets.length, x: cx, y: cy, label: clean(f.getAttribute('aria-label') || f.innerText),
                    key: f.getAttribute('style') || '', img: '', group: -1, row: 0 });
                markers.push(marker(f, 'target', targets.length - 1));
            }
            var columns = [];
            targets.slice().sort(function(a, b) { return a.x - b.x; }).forEach(function(t) {
                var column = columns.length ? columns[columns.length - 1] : null;
                if (!column || Math.abs(t.x - column[0].x) > 32) { column = []; columns.push(column); }
                column.push(t);
            });
            var grouped = columns.length >= 2 && columns.every(function(c) { return c.length >= 2; });
            var groups = [];
            if (grouped) {
                for (var g = 0; g < columns.length; g++) {
                    var col = columns[g];
                    col.sort(function(a, b) { return a.y - b.y; });
                    var x = col.reduce(function(sum, t) { return sum + t.x; }, 0) / col.length;
                    var gap = g + 1 < columns.length ? columns[g + 1][0].x - x : x - columns[g - 1][0].x;
                    var width = Math.min(300, gap);
                    groups.push({ index: g, img: crop(x - width / 2, col[0].y - 100, width, 85) });
                    for (var row = 0; row < col.length; row++) { col[row].group = g; col[row].row = row; }
                }
            } else {
                for (var t = 0; t < targets.length; t++) targets[t].img = crop(targets[t].x - 180, targets[t].y - 35, 300, 70);
            }
            var items = [];
            var dragging = false;
            var choices = container.querySelectorAll('.marker-dragimage__choice');
            for (var i = 0; i < choices.length; i++) {
                var choice = choices[i];
                if (choice.closest('.marker-dragimage__source, .marker-dragimage__preview') ||
                    choice.parentElement.closest('.marker-dragimage__choice') || !visible(choice, false)) continue;
                var r = choice.getBoundingClientRect();
                var im = choice.tagName.toLowerCase() === 'img' ? choice : choice.querySelector('img');
                var text = clean(choice.innerText || choice.textContent);
                var label = text || clean(choice.getAttribute('aria-label') || (im ? im.alt : ''));
                var key = text ? 'text:' + text : 'image:' + (im ? im.getAttribute('src') : '');
                var x = Math.round(r.left + r.width / 2);
                var y = Math.round(r.top + r.height / 2);
                var targetIndex = null;
                if (choice.classList.contains('marker-dragimage__choice_in-answer')) {
                    var nearest = 25;
                    for (var k = 0; k < targets.length; k++) {
                        var distance = Math.hypot(x - targets[k].x, y - targets[k].y);
                        if (distance < nearest) { nearest = distance; targetIndex = targets[k].index; }
                    }
                }
                dragging = dragging || choice.classList.contains('marker-dragimage__choice_dragging');
                items.push({ index: items.length, key: key, label: label, x: x, y: y, targetIndex: targetIndex,
                    img: label ? '' : toPng2x(im, 0, 0, im ? im.naturalWidth : 0, im ? im.naturalHeight : 0) });
                markers.push(marker(choice, 'card', items.length - 1));
            }
            return JSON.stringify({ hasDragImage: true, dragging: dragging, items: items, targets: targets, groups: groups, markers: markers,
                source: JSON.stringify([location.href, bg ? bg.getAttribute('src') : '', targets.map(function(t) { return t.key; })]) });
        })";

        private const string ImageChoiceScript = @"(function() {" + MarkerScript + @"
            var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
            var controls = [], markers = [], sources = [];
            function visible(el) {
                if (!el || !el.getClientRects().length) return false;
                var r = el.getBoundingClientRect(), style = getComputedStyle(el);
                return r.width > 0 && r.height > 0 && style.display !== 'none' && style.visibility !== 'hidden';
            }
            Array.from(root.querySelectorAll('.MarkerChooseImage')).forEach(function(container) {
                if (!visible(container)) return;
                var background = container.querySelector('.MarkerChooseImage-Background');
                if (!background || !background.complete || !background.naturalWidth || !visible(background)) return;
                var image = background.getBoundingClientRect();
                var areas = [];
                Array.from(container.querySelectorAll('.MarkerChooseImage-HitArea')).forEach(function(area) {
                    var input = area.querySelector('input[type=checkbox]');
                    if (!input || !visible(area)) return;
                    var r = area.getBoundingClientRect();
                    var box = [Math.round((r.left - image.left) / image.width * 1000) / 10, Math.round((r.top - image.top) / image.height * 1000) / 10,
                        Math.round(r.width / image.width * 1000) / 10, Math.round(r.height / image.height * 1000) / 10];
                    var index = controls.length;
                    controls.push({ index: index, kind: 'checkbox', label: 'Область ' + (index + 1) + ' (x=' + box[0] + '%, y=' + box[1] + '%, ширина=' + box[2] + '%, высота=' + box[3] + '%)', value: input.value, checked: input.checked === true });
                    markers.push(marker(area, 'region', index));
                    var geometry = ['left', 'top', 'right', 'bottom', 'width', 'height', 'transform'].map(function(name) { return area.style.getPropertyValue(name); });
                    areas.push([input.value, geometry, input.disabled, input.readOnly,
                        area.classList.contains('HitArea_disabled'), area.classList.contains('HitArea_readOnly')]);
                });
                if (areas.length) sources.push([background.currentSrc || background.src, background.naturalWidth, background.naturalHeight, areas]);
            });
            return JSON.stringify({ source: JSON.stringify([location.href, sources]), controls: controls, markers: markers });
        })()";

        public string LastLlmResponse { get; private set; }

        public LessonAutomation(CdpClient cdp)
        {
            _cdp = cdp;
        }

        private async Task ExpandSpoilersAsync(CancellationToken ct)
        {
            const string expandScript = @"(function() {
                function clean(s) { return (s || '').replace(/\s+/g, ' ').trim().toLowerCase(); }
                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0) return false;
                    var st = window.getComputedStyle(el);
                    return st.visibility !== 'hidden' && st.display !== 'none';
                }
                var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                var clicked = 0;
                var summaries = root.querySelectorAll('details:not([open]) > summary');
                for (var i = 0; i < summaries.length && clicked < 8; i++) {
                    if (isVisible(summaries[i])) { summaries[i].click(); clicked++; }
                }
                var ariaCollapsed = root.querySelectorAll('[aria-expanded=""false""]');
                for (var j = 0; j < ariaCollapsed.length && clicked < 8; j++) {
                    var el = ariaCollapsed[j];
                    if (!isVisible(el)) continue;
                    var hp = (el.getAttribute('aria-haspopup') || '').toLowerCase();
                    var role = (el.getAttribute('role') || '').toLowerCase();
                    var cls = String(el.className || '');
                    if (hp || role === 'combobox' || /select|dropdown/i.test(cls)) continue;
                    var txt = clean(el.innerText);
                    if (!txt || txt === '?' || txt.length > 140) continue;
                    el.click();
                    clicked++;
                }
                var hints = root.querySelectorAll('button, [role=""button""]');
                for (var k = 0; k < hints.length && clicked < 8; k++) {
                    var b = hints[k];
                    if (!isVisible(b) || b.disabled) continue;
                    var t = clean(b.innerText);
                    if (t === 'подсказка' || t === 'показать подсказку') {
                        b.click();
                        clicked++;
                    }
                }
                return clicked;
            })()";

            try
            {
                object res = await _cdp.EvaluateAsync(expandScript, ct).ConfigureAwait(false);
                if (res != null && Convert.ToInt32(res) > 0)
                {
                    await Task.Delay(180, ct).ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }

        public async Task<PageTaskState> ExtractStateAsync(CancellationToken ct, bool expandSpoilers = true)
        {
            if (expandSpoilers) await ExpandSpoilersAsync(ct).ConfigureAwait(false);

            const string script = @"(function() {" + MarkerScript + ProgramEditorScript + @"
                function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0) return false;
                    var st = window.getComputedStyle(el);
                    return st.visibility !== 'hidden' && st.display !== 'none';
                }
                var main = document.querySelector('main') || document.body;
                var blocks = document.querySelector('.problem__block-list') || main;
                var hasDragImage = isVisible(blocks.querySelector('.marker-dragimage'));
                var hasImageChoice = Array.from(blocks.querySelectorAll('.MarkerChooseImage')).some(isVisible);
                var qText = clean(blocks ? blocks.innerText : '');
                var bodyText = clean(document.body ? document.body.innerText : '');
                var program = readProgramTask();
                if (program) return JSON.stringify(program);

                var buttons = Array.prototype.slice.call(document.querySelectorAll('button, a[role=""button""]'));
                var hasSubmit = false, hasNext = false, hasFinish = false, hasRetry = false;
                for (var i = 0; i < buttons.length; i++) {
                    var b = buttons[i];
                    if (!isVisible(b)) continue;
                    var t = clean(b.innerText).toLowerCase();
                    if (t === 'ответить' || t === 'проверить') hasSubmit = true;
                    else if (!b.disabled && (t === 'дальше' || t === 'далее' || t === 'продолжить')) hasNext = true;
                    else if (!b.disabled && t.indexOf('завершить') >= 0) hasFinish = true;
                    else if (!b.disabled && (t === 'ещё раз' || t === 'еще раз')) hasRetry = true;
                }

                var controls = [];
                var markers = [];
                var cmEls = document.querySelectorAll('.CodeMirror');
                for (var c = 0; c < cmEls.length; c++) {
                    var cmNode = cmEls[c];
                    if (!isVisible(cmNode) || !cmNode.CodeMirror) continue;
                    controls.push({
                        index: controls.length,
                        kind: 'code',
                        label: 'CodeMirror editor',
                        value: cmNode.CodeMirror.getValue() || '',
                        checked: false
                    });
                    markers.push(marker(cmNode, 'control', controls.length - 1));
                }

                var pickedEls = [];
                function isDup(el) {
                    var er = el.getBoundingClientRect();
                    for (var p = 0; p < pickedEls.length; p++) {
                        var prev = pickedEls[p];
                        if (prev.contains(el) || el.contains(prev)) return true;
                        var pr = prev.getBoundingClientRect();
                        if (Math.abs((er.left + er.width / 2) - (pr.left + pr.width / 2)) < 10 && Math.abs((er.top + er.height / 2) - (pr.top + pr.height / 2)) < 10) return true;
                    }
                    return false;
                }
                var ySelects = document.querySelectorAll('.problem__block-list .select, main .select');
                for (var ys = 0; ys < ySelects.length; ys++) {
                    var sb = ySelects[ys];
                    if (!isVisible(sb) || !sb.querySelector('.select__control') || isDup(sb)) continue;
                    pickedEls.push(sb);
                    var wrap = sb.closest('.inline-input') || sb;
                    var rowLbl = '';
                    var prev = wrap.previousSibling;
                    while (prev) {
                        if (prev.nodeType === 3) {
                            var nv = clean(prev.nodeValue);
                            if (nv) { rowLbl = nv; break; }
                        } else if (prev.nodeType === 1) {
                            if (prev.tagName.toLowerCase() === 'br') break;
                            var pt = clean(prev.innerText);
                            if (pt) { rowLbl = pt + (rowLbl ? ' ' + rowLbl : ''); }
                        }
                        prev = prev.previousSibling;
                    }
                    var optNodes = sb.querySelectorAll('ol.A11yHidden li');
                    var optList = [];
                    for (var oi = 0; oi < optNodes.length; oi++) {
                        var ot = clean(optNodes[oi].innerText);
                        if (ot) optList.push(ot);
                    }
                    var fullLbl = (rowLbl + (optList.length ? ' [options: ' + optList.join(' | ') + ']' : '')).trim();
                    var selSpan = sb.querySelector('.selected');
                    controls.push({
                        index: controls.length,
                        kind: 'dropdown',
                        label: fullLbl.slice(0, 350),
                        value: clean(selSpan ? selSpan.innerText : '') || '?',
                        checked: false
                    });
                    markers.push(marker(sb, 'control', controls.length - 1));
                }

                var taskRoot = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                var rawEls = taskRoot.querySelectorAll('input, textarea, select, [role=""radio""], [role=""checkbox""], [role=""combobox""], [aria-haspopup=""listbox""], [aria-haspopup=""menu""], [aria-expanded], button.Select2-Button');
                var hasNamedDrops = taskRoot.querySelectorAll('[aria-label=""Выберите вариант""]').length >= 2;
                for (var j = 0; j < rawEls.length; j++) {
                    var el = rawEls[j];
                    if (el.closest('.CodeMirror, .marker-dragimage, .MarkerChooseImage, [role=""listbox""], [role=""menu""], [role=""option""], header, nav, footer, .A11yHidden')) continue;
                    if (!isVisible(el)) continue;
                    if (isDup(el)) continue;
                    var tag = el.tagName.toLowerCase();
                    var roleAttr = (el.getAttribute('role') || '').toLowerCase();
                    var hasPopup = (el.getAttribute('aria-haspopup') || '').toLowerCase();
                    var cls = String(el.className || '');
                    var isDrop = tag === 'select' || roleAttr === 'combobox' || hasPopup === 'listbox' || hasPopup === 'menu' || el.hasAttribute('aria-expanded') || /select2-button/i.test(cls);
                    if (hasNamedDrops && isDrop && clean(el.getAttribute('aria-label') || '').toLowerCase() !== 'выберите вариант') continue;
                    var type = (isDrop ? 'dropdown' : (el.getAttribute('type') || roleAttr || tag)).toLowerCase();
                    if (!isDrop && (type === 'hidden' || type === 'submit' || type === 'button')) continue;
                    pickedEls.push(el);
                    var ariaLbl = clean(el.getAttribute('aria-label') || '');
                    if (ariaLbl.toLowerCase() === 'выберите вариант') ariaLbl = '';
                    var selfTxt = clean(el.innerText);
                    var closestLbl = el.closest('label');
                    var closestLblTxt = closestLbl ? clean(closestLbl.innerText) : '';
                    var forLblTxt = '';
                    if (el.id) {
                        var forLbl = document.querySelector('label[for=""' + el.id.replace(/""/g, '\\""') + '""]');
                        if (forLbl) forLblTxt = clean(forLbl.innerText);
                    }
                    var rowContainer = el.closest('p, li, tr, [class*=""row"" i], [class*=""line"" i]');
                    var rowTxtCand = (rowContainer && clean(rowContainer.innerText).length <= 200) ? clean(rowContainer.innerText) : '';
                    var parentTxtCand = (el.parentElement && clean(el.parentElement.innerText).length <= 200) ? clean(el.parentElement.innerText) : '';
                    var nextTxt = (el.nextElementSibling && !el.nextElementSibling.querySelector('input, textarea, select, [role=""radio""], [role=""checkbox""]')) ? clean(el.nextElementSibling.innerText) : '';
                    var prevTxt = (el.previousElementSibling && !el.previousElementSibling.querySelector('input, textarea, select, [role=""radio""], [role=""checkbox""]')) ? clean(el.previousElementSibling.innerText) : '';
                    var label = clean(ariaLbl || selfTxt || closestLblTxt || forLblTxt || nextTxt || prevTxt || rowTxtCand || parentTxtCand || el.placeholder || '');
                    var td = el.closest('td, th');
                    if (td) {
                        var tr = td.closest('tr');
                        var tbl = td.closest('table');
                        var colHdr = '';
                        if (tbl && tbl.rows && tbl.rows.length > 0 && tbl.rows[0].cells && tbl.rows[0].cells[td.cellIndex]) {
                            colHdr = clean(tbl.rows[0].cells[td.cellIndex].innerText);
                        }
                        var rowTxt = tr ? clean(tr.innerText) : '';
                        label = clean((colHdr ? colHdr + ' | ' : '') + rowTxt + (label ? ' | ' + label : ''));
                    }
                    var selEl = (tag === 'select') ? el : (el.querySelector ? el.querySelector('select') : null);
                    if (selEl && selEl.options) {
                        var opts = Array.prototype.slice.call(selEl.options).map(function(o) { return clean(o.text); }).filter(Boolean);
                        label = (label + ' [options: ' + opts.join(' | ') + ']').trim();
                    }
                    controls.push({
                        index: controls.length,
                        kind: type,
                        label: label.slice(0, 350),
                        value: el.value || clean(el.innerText) || '',
                        checked: !!(el.checked || el.getAttribute('aria-checked') === 'true')
                    });
                    markers.push(marker(closestLbl || el, 'control', controls.length - 1));
                }

                if (controls.length === 0 && !hasDragImage && !hasImageChoice) {
                    var dropRoot = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                    var cand = dropRoot.querySelectorAll('button, [role=""button""], [tabindex], div, span');
                    var ignoreBtns = ['ответить', 'проверить', 'дальше', 'далее', 'продолжить', 'завершить', 'ещё раз', 'еще раз', 'сбросить', 'закрыть', 'подсказка', 'продолжение', 'закрыть подсказку'];
                    for (var d = 0; d < cand.length; d++) {
                        var cel = cand[d];
                        if (!isVisible(cel) || cel.disabled) continue;
                        if (cel.closest('header, nav, footer')) continue;
                        var ctag = cel.tagName.toLowerCase();
                        var crole = (cel.getAttribute('role') || '').toLowerCase();
                        if ((ctag === 'div' || ctag === 'span') && crole !== 'button' && !cel.hasAttribute('tabindex')) {
                            var cst = window.getComputedStyle(cel);
                            if (cst.cursor !== 'pointer' && !cel.querySelector('svg')) continue;
                            if (cel.querySelector('button, input, select, textarea, [role=""button""], [tabindex]')) continue;
                        }
                        var cr = cel.getBoundingClientRect();
                        if (cr.width < 24 || cr.width > 340 || cr.height < 18 || cr.height > 64) continue;
                        var ctxt = clean(cel.innerText);
                        var clow = ctxt.toLowerCase();
                        if (!ctxt || ctxt.length > 45) continue;
                        var isIgnored = false;
                        for (var ig = 0; ig < ignoreBtns.length; ig++) {
                            if (clow === ignoreBtns[ig] || clow.indexOf(ignoreBtns[ig]) >= 0) { isIgnored = true; break; }
                        }
                        if (isIgnored) continue;
                        var clblEl = cel.closest('label') || cel.previousElementSibling || (cel.parentElement && clean(cel.parentElement.innerText).length <= 200 ? cel.parentElement : null);
                        var clbl = clean(cel.getAttribute('aria-label') || (clblEl ? clblEl.innerText : '') || '');
                        controls.push({
                            index: controls.length,
                            kind: 'dropdown',
                            label: clbl.slice(0, 350),
                            value: ctxt,
                            checked: false
                        });
                        markers.push(marker(cel, 'control', controls.length - 1));
                    }
                }

                var hasVisuals = false;
                var visRoot = document.querySelector('.problem__block-list') || main;
                var visEls = visRoot ? visRoot.querySelectorAll('img, svg, canvas, video, math') : [];
                for (var v = 0; v < visEls.length; v++) {
                    var vr = visEls[v].getBoundingClientRect();
                    if (vr.width > 64 && vr.height > 64) { hasVisuals = true; break; }
                }

                var isErr = hasRetry || bodyText.indexOf('Попробуй ещё') >= 0 || bodyText.indexOf('Неправильно') >= 0 || bodyText.indexOf('Ответ неверный') >= 0 || bodyText.indexOf('Ошибка') >= 0 || bodyText.indexOf('Посмотри ответ') >= 0 || !!document.querySelector('.marker_theme_incorrect');
                var isCorr = !isErr && (bodyText.indexOf('Этот ответ правильный') >= 0 || bodyText.indexOf('Правильно') >= 0);
                return JSON.stringify({
                    url: location.href,
                    questionText: qText.slice(0, 6000),
                    hasSubmit: hasSubmit,
                    hasNext: hasNext,
                    hasFinish: hasFinish,
                    hasRetry: hasRetry,
                    hasVisuals: hasVisuals,
                    isDragImage: hasDragImage,
                    isImageChoice: hasImageChoice,
                    isCorrectBanner: isCorr,
                    isErrorBanner: isErr,
                    controls: controls,
                    markers: markers,
                    dragItems: [],
                    dropTargets: []
                });
            })()";

            object raw = await _cdp.EvaluateAsync(script, ct).ConfigureAwait(false);
            string json = Convert.ToString(raw);
            var dict = _json.Deserialize<Dictionary<string, object>>(json);

            var state = new PageTaskState
            {
                Url = GetString(dict, "url"),
                QuestionText = GetString(dict, "questionText"),
                HasSubmit = GetBool(dict, "hasSubmit"),
                HasNext = GetBool(dict, "hasNext"),
                HasFinish = GetBool(dict, "hasFinish"),
                HasRetry = GetBool(dict, "hasRetry"),
                HasVisuals = GetBool(dict, "hasVisuals"),
                IsDragImage = GetBool(dict, "isDragImage"),
                IsImageChoice = GetBool(dict, "isImageChoice"),
                IsProgramTask = GetBool(dict, "isProgramTask"),
                CanRunProgram = GetBool(dict, "canRunProgram"),
                CanSubmitProgram = GetBool(dict, "canSubmitProgram"),
                ProgramTestsFailed = GetBool(dict, "programTestsFailed"),
                ProgramExample = GetString(dict, "programExample"),
                IsCorrectBanner = GetBool(dict, "isCorrectBanner"),
                IsErrorBanner = GetBool(dict, "isErrorBanner")
            };
            state.Markers = ReadMarkers(dict);

            state.Controls = ReadControls(dict);

            if (!state.IsProgramTask && !state.IsDragImage && !state.IsImageChoice &&
                (state.Controls.Count == 0 || !state.HasSubmit))
            {
                List<int> childContexts = await _cdp.GetChildFrameContextIdsAsync(ct).ConfigureAwait(false);
                foreach (int ctxId in childContexts)
                {
                    try
                    {
                        object frameRaw = await _cdp.EvaluateAsync(script, ctxId, ct).ConfigureAwait(false);
                        string frameJson = Convert.ToString(frameRaw);
                        var frameDict = _json.Deserialize<Dictionary<string, object>>(frameJson);
                        if (frameDict != null && frameDict.ContainsKey("controls") && frameDict["controls"] is ArrayList)
                        {
                            var frameControls = (ArrayList)frameDict["controls"];
                            bool frameProgram = GetBool(frameDict, "isProgramTask");
                            if (frameProgram || (state.Controls.Count == 0 &&
                                (frameControls.Count > 0 || GetBool(frameDict, "isDragImage") || GetBool(frameDict, "isImageChoice"))))
                            {
                                state.TargetContextId = ctxId;
                                state.IsDragImage = GetBool(frameDict, "isDragImage");
                                state.IsImageChoice = GetBool(frameDict, "isImageChoice");
                                state.Markers = ReadMarkers(frameDict);
                                state.Controls = ReadControls(frameDict);
                                if (frameProgram)
                                {
                                    state.IsProgramTask = true;
                                    state.CanRunProgram = GetBool(frameDict, "canRunProgram");
                                    state.CanSubmitProgram = GetBool(frameDict, "canSubmitProgram");
                                    state.ProgramTestsFailed = GetBool(frameDict, "programTestsFailed");
                                    state.ProgramExample = GetString(frameDict, "programExample");
                                    state.HasSubmit = GetBool(frameDict, "hasSubmit");
                                    state.IsCorrectBanner = GetBool(frameDict, "isCorrectBanner");
                                    state.IsErrorBanner = GetBool(frameDict, "isErrorBanner");
                                    string frameQuestion = GetString(frameDict, "questionText");
                                    if (frameQuestion.Length != 0)
                                        state.QuestionText = frameQuestion;
                                }
                                if (state.IsImageChoice)
                                {
                                    state.HasSubmit = state.HasSubmit || GetBool(frameDict, "hasSubmit");
                                    state.HasVisuals = true;
                                    state.QuestionText = GetString(frameDict, "questionText");
                                }
                                break;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (state.IsImageChoice)
            {
                PageTaskState imageChoice = await ReadImageChoiceAsync(state.TargetContextId, ct).ConfigureAwait(false);
                state.Controls = imageChoice.Controls;
                state.Markers = imageChoice.Markers;
                state.ImageChoiceSource = imageChoice.ImageChoiceSource;
                state.HasVisuals = true;
            }

            if (state.IsDragImage && state.HasSubmit)
            {
                PageTaskState dragImage = await ReadDragImageAsync(state.TargetContextId, true, ct).ConfigureAwait(false);
                state.DragItems = dragImage.DragItems;
                state.DropTargets = dragImage.DropTargets;
                state.DragImageSource = dragImage.DragImageSource;
                state.IsDragInProgress = dragImage.IsDragInProgress;
                state.Markers.AddRange(dragImage.Markers);
            }

            if (state.Controls.Count == 0 && state.HasSubmit && state.DragItems.Count == 0 && !state.IsImageChoice)
            {
                const string dragScript = @"(function() {" + MarkerScript + @"
                    function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                    function isVisible(el) {
                        if (!el) return false;
                        var r = el.getBoundingClientRect();
                        return r.width > 12 && r.height > 12;
                    }
                    var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                    var dragItems = [];
                    var dropTargets = [];
                    var markers = [];
                    var all = root.querySelectorAll('div, span, li');
                    for (var i = 0; i < all.length; i++) {
                        var el = all[i];
                        if (!isVisible(el)) continue;
                        var st = window.getComputedStyle(el);
                        var r = el.getBoundingClientRect();
                        var txt = clean(el.innerText);
                        if ((el.getAttribute('draggable') === 'true' || st.cursor === 'grab' || st.cursor === '-webkit-grab') && txt && txt.length <= 120 && r.width < 450 && r.height < 120) {
                            dragItems.push({ index: dragItems.length, label: txt, x: Math.round(r.x + r.width / 2), y: Math.round(r.y + r.height / 2) });
                            markers.push(marker(el, 'card', dragItems.length - 1));
                        } else if ((el.getAttribute('data-droppable') || (el.className && String(el.className).toLowerCase().indexOf('drop') >= 0) || (el.className && String(el.className).toLowerCase().indexOf('bucket') >= 0) || (el.className && String(el.className).toLowerCase().indexOf('column') >= 0)) && r.height >= 40 && r.width >= 60) {
                            dropTargets.push({ index: dropTargets.length, label: txt.slice(0, 80) || ('slot_' + dropTargets.length), x: Math.round(r.x + r.width / 2), y: Math.round(r.y + r.height / 2) });
                            markers.push(marker(el, 'target', dropTargets.length - 1));
                        }
                    }
                    return JSON.stringify({ dragItems: dragItems, dropTargets: dropTargets, markers: markers });
                })()";

                try
                {
                    object dragRaw = await _cdp.EvaluateAsync(dragScript, state.TargetContextId, ct).ConfigureAwait(false);
                    var dragDict = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(dragRaw));
                    if (dragDict != null)
                    {
                        state.Markers = ReadMarkers(dragDict);
                        if (dragDict.ContainsKey("dragItems") && dragDict["dragItems"] is ArrayList)
                        {
                            foreach (object item in (ArrayList)dragDict["dragItems"])
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                state.DragItems.Add(new DragNode
                                {
                                    Index = Convert.ToInt32(d["index"]),
                                    Label = GetString(d, "label"),
                                    X = Convert.ToInt32(d["x"]),
                                    Y = Convert.ToInt32(d["y"])
                                });
                            }
                        }
                        if (dragDict.ContainsKey("dropTargets") && dragDict["dropTargets"] is ArrayList)
                        {
                            foreach (object item in (ArrayList)dragDict["dropTargets"])
                            {
                                var d = item as Dictionary<string, object>;
                                if (d == null) continue;
                                state.DropTargets.Add(new DragNode
                                {
                                    Index = Convert.ToInt32(d["index"]),
                                    Label = GetString(d, "label"),
                                    X = Convert.ToInt32(d["x"]),
                                    Y = Convert.ToInt32(d["y"])
                                });
                            }
                        }
                    }

                    if (state.DragItems.Count >= 2)
                    {
                        bool sameAsItems = state.DropTargets.Count == state.DragItems.Count;
                        if (sameAsItems)
                        {
                            for (int i = 0; i < state.DragItems.Count; i++)
                            {
                                DragNode di = state.DragItems[i];
                                DragNode dt = state.DropTargets[i];
                                bool closePos = Math.Abs(di.X - dt.X) <= 20 && Math.Abs(di.Y - dt.Y) <= 20;
                                bool sameText = string.Equals(di.Label, dt.Label, StringComparison.OrdinalIgnoreCase);
                                if (!closePos && !sameText)
                                {
                                    sameAsItems = false;
                                    break;
                                }
                            }
                        }

                        if (state.DropTargets.Count == 0 || sameAsItems)
                        {
                            state.IsReorderList = true;
                            state.DropTargets.Clear();
                            state.Markers.RemoveAll(m => m.Kind == "target");
                        }
                    }
                }
                catch
                {
                }
            }

            if (state.DragItems.Count == 0 && state.HasSubmit &&
                (state.Controls.Count == 0 || (state.Controls.Count >= 4 && state.Controls.Count % 2 == 0 && !state.Controls.Exists(c => c.Kind == "checkbox" || c.Kind == "text" || c.Kind == "number" || c.Kind == "textarea" || c.Kind == "code" || c.Kind == "select"))))
            {
                const string matchScript = @"(function() {" + MarkerScript + @"
                    function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                    function isVisible(el) {
                        if (!el) return false;
                        var r = el.getBoundingClientRect();
                        return r.width > 0 && r.height > 0;
                    }
                    function getCardText(el) {
                        var cur = el;
                        for (var step = 0; step < 4 && cur; step++) {
                            var t = clean(cur.innerText);
                            if (t && t.length <= 120) return t;
                            cur = cur.parentElement;
                        }
                        return '';
                    }
                    function splitColumns(nodes) {
                        if (nodes.length < 4 || nodes.length % 2 !== 0) return null;
                        var minX = 99999, maxX = -99999;
                        for (var i = 0; i < nodes.length; i++) {
                            if (nodes[i].x < minX) minX = nodes[i].x;
                            if (nodes[i].x > maxX) maxX = nodes[i].x;
                        }
                        if (maxX - minX < 60) return null;
                        var midX = (minX + maxX) / 2;
                        var left = [], right = [];
                        for (var j = 0; j < nodes.length; j++) {
                            if (nodes[j].x < midX) left.push(nodes[j]);
                            else right.push(nodes[j]);
                        }
                        if (left.length !== right.length || left.length < 2) return null;
                        left.sort(function(a, b) { return a.y - b.y; });
                        right.sort(function(a, b) { return a.y - b.y; });
                        var markers = left.map(function(n, i) { n.marker.kind = 'card'; n.marker.index = i; return n.marker; })
                            .concat(right.map(function(n, i) { n.marker.kind = 'target'; n.marker.index = i; return n.marker; }));
                        return { left: left, right: right, markers: markers };
                    }
                    var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                    var pins = [];
                    var all = root.querySelectorAll('div, span, button, [role=""button""]');
                    for (var i = 0; i < all.length; i++) {
                        var el = all[i];
                        if (!isVisible(el)) continue;
                        var r = el.getBoundingClientRect();
                        if (r.width >= 10 && r.width <= 36 && r.height >= 10 && r.height <= 36) {
                            var st = window.getComputedStyle(el);
                            var cls = String(el.className || '').toLowerCase();
                            var isCircle = (st.borderRadius && st.borderRadius.indexOf('50%') >= 0) || cls.indexOf('dot') >= 0 || cls.indexOf('pin') >= 0 || cls.indexOf('point') >= 0 || cls.indexOf('circle') >= 0 || cls.indexOf('connector') >= 0;
                            if (isCircle || st.cursor === 'pointer' || st.cursor === 'grab') {
                                var lbl = getCardText(el);
                                if (lbl) {
                                    pins.push({ x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2), label: lbl, marker: marker(el, 'card', 0) });
                                }
                            }
                        }
                    }
                    var res = splitColumns(pins);
                    if (res) return JSON.stringify(res);

                    var cards = [];
                    for (var k = 0; k < all.length; k++) {
                        var cel = all[k];
                        if (!isVisible(cel)) continue;
                        var cr = cel.getBoundingClientRect();
                        if (cr.width >= 60 && cr.width <= 360 && cr.height >= 24 && cr.height <= 90) {
                            if (cel.querySelector('div, span, button') && clean(cel.innerText) === '') continue;
                            var cst = window.getComputedStyle(cel);
                            if (cst.cursor === 'pointer' || cst.cursor === 'grab' || cel.getAttribute('draggable') === 'true') {
                                var ctxt = clean(cel.innerText);
                                if (ctxt && ctxt.length <= 100) {
                                    cards.push({ x: Math.round(cr.left + cr.width / 2), y: Math.round(cr.top + cr.height / 2), label: ctxt, marker: marker(cel, 'card', 0) });
                                }
                            }
                        }
                    }
                    res = splitColumns(cards);
                    return res ? JSON.stringify(res) : '';
                })()";

                try
                {
                    object matchRaw = await _cdp.EvaluateAsync(matchScript, state.TargetContextId, ct).ConfigureAwait(false);
                    string matchJson = Convert.ToString(matchRaw);
                    if (!string.IsNullOrEmpty(matchJson))
                    {
                        var matchDict = _json.Deserialize<Dictionary<string, object>>(matchJson);
                        if (matchDict != null && matchDict.ContainsKey("left") && matchDict.ContainsKey("right"))
                        {
                            var leftArr = matchDict["left"] as ArrayList;
                            var rightArr = matchDict["right"] as ArrayList;
                            if (leftArr != null && rightArr != null && leftArr.Count == rightArr.Count && leftArr.Count >= 2)
                            {
                                state.Controls.Clear();
                                state.Markers = ReadMarkers(matchDict);
                                state.IsReorderList = false;
                                for (int i = 0; i < leftArr.Count; i++)
                                {
                                    var l = leftArr[i] as Dictionary<string, object>;
                                    var r = rightArr[i] as Dictionary<string, object>;
                                    if (l == null || r == null) continue;
                                    state.DragItems.Add(new DragNode
                                    {
                                        Index = i,
                                        Label = GetString(l, "label"),
                                        X = Convert.ToInt32(l["x"]),
                                        Y = Convert.ToInt32(l["y"])
                                    });
                                    state.DropTargets.Add(new DragNode
                                    {
                                        Index = i,
                                        Label = GetString(r, "label"),
                                        X = Convert.ToInt32(r["x"]),
                                        Y = Convert.ToInt32(r["y"])
                                    });
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            if (state.HasSubmit && (state.HasVisuals || state.DragItems.Count > 0))
            {
                try
                {
                    if (state.IsImageChoice)
                    {
                        const string image = @"(function() {
                            var images = Array.from(document.querySelectorAll('.MarkerChooseImage .MarkerChooseImage-Background')).filter(function(image) {
                                return image.complete && image.naturalWidth && image.getClientRects().length && getComputedStyle(image).visibility !== 'hidden';
                            });
                            return images.length === 1 ? images[0] : null;
                        })()";
                        state.ScreenshotBase64 = await _cdp.CaptureElementScreenshotBase64Async(image, state.TargetContextId, ct).ConfigureAwait(false);
                    }
                    if (string.IsNullOrEmpty(state.ScreenshotBase64))
                        state.ScreenshotBase64 = await _cdp.CaptureScreenshotBase64Async(ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            return state;
        }

        internal async Task<string> GenerateAnswerAsync(
            PageTaskState state,
            AppSettings settings,
            string retryNote,
            CancellationToken ct,
            Action<string, string> progress = null,
            Action<ApiDiagnostic> completed = null,
            bool explain = false)
        {
            string prompt = BuildPrompt(state, retryNote, explain);
            Task<string> llmTask = Task.Run(() =>
                NativeSolverBridge.SolveTask(
                    settings.Provider,
                    settings.BaseUrl,
                    settings.ApiKey,
                    settings.Model,
                    explain ? "Объясняй по-русски. Верни JSON с единственным текстовым полем explanation. Не возвращай команды для браузера." : settings.CustomSystemPrompt,
                    prompt,
                    settings.Temperature,
                    state.ScreenshotBase64,
                    (kind, value) => { if (!ct.IsCancellationRequested && progress != null) progress(kind, value); },
                    report => { if (!ct.IsCancellationRequested && completed != null) completed(report); }));

            var cancelTcs = new TaskCompletionSource<bool>();
            using (ct.Register(() => cancelTcs.TrySetResult(true)))
            {
                Task finished = await Task.WhenAny(llmTask, cancelTcs.Task).ConfigureAwait(false);
                if (finished == cancelTcs.Task)
                {
                    ObserveCancelledRequest(llmTask);
                    ct.ThrowIfCancellationRequested();
                }
            }

            string llmRaw = await llmTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            LastLlmResponse = llmRaw;
            return llmRaw;
        }

        private static void ObserveCancelledRequest(Task task)
        {
            task.ContinueWith(failed => GC.KeepAlive(failed.Exception), TaskContinuationOptions.OnlyOnFaulted);
        }

        public async Task<string> ApplyAnswerJsonAsync(PageTaskState state, string llmRaw, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ActionPlan.Create(state, llmRaw);
            LastLlmResponse = llmRaw;
            var answerDict = _json.Deserialize<Dictionary<string, object>>(llmRaw);
            if (answerDict == null)
            {
                throw new InvalidOperationException("Модель вернула некорректный JSON: " + llmRaw);
            }

            string ansType = GetString(answerDict, "type");
            if (state.IsProgramTask)
                return await ApplyProgramAsync(state, (string)((ArrayList)answerDict["values"])[0], ct).ConfigureAwait(false);
            if (state.IsImageChoice)
                return await ApplyImageChoiceAsync(state, (ArrayList)answerDict["indices"], ct).ConfigureAwait(false);
            if (ansType == "reorder" && answerDict.ContainsKey("order") && answerDict["order"] is ArrayList)
            {
                var desiredOrder = new List<int>();
                foreach (object o in (ArrayList)answerDict["order"])
                {
                    int idx = Convert.ToInt32(o);
                    if (idx >= 0 && idx < state.DragItems.Count && !desiredOrder.Contains(idx))
                    {
                        desiredOrder.Add(idx);
                    }
                }

                var currentOrder = new List<int>();
                for (int i = 0; i < state.DragItems.Count; i++)
                {
                    currentOrder.Add(i);
                }

                int moved = 0;
                for (int pos = 0; pos < desiredOrder.Count; pos++)
                {
                    int wantedInitialIdx = desiredOrder[pos];
                    int curPos = currentOrder.IndexOf(wantedInitialIdx);
                    if (curPos < 0 || curPos == pos) continue;

                    List<DragNode> liveNodes = await GetCurrentDragNodesAsync(ct).ConfigureAwait(false);
                    if (liveNodes.Count != state.DragItems.Count)
                    {
                        liveNodes = state.DragItems;
                    }

                    string wantedLabel = state.DragItems[wantedInitialIdx].Label;
                    int liveSrcIdx = -1;
                    for (int k = pos; k < liveNodes.Count; k++)
                    {
                        if (string.Equals(liveNodes[k].Label, wantedLabel, StringComparison.Ordinal))
                        {
                            liveSrcIdx = k;
                            break;
                        }
                    }
                    if (liveSrcIdx < 0) liveSrcIdx = curPos;

                    if (liveSrcIdx != pos && liveSrcIdx < liveNodes.Count && pos < liveNodes.Count)
                    {
                        DragNode src = liveNodes[liveSrcIdx];
                        DragNode dst = liveNodes[pos];
                        await _cdp.DragAsync(src.X, src.Y, dst.X, dst.Y, ct).ConfigureAwait(false);
                        moved++;
                        await Task.Delay(250, ct).ConfigureAwait(false);
                    }

                    currentOrder.RemoveAt(curPos);
                    currentOrder.Insert(pos, wantedInitialIdx);
                }
                return "reorder:" + moved;
            }

            if (ansType == "drag" && answerDict.ContainsKey("moves") && answerDict["moves"] is ArrayList)
            {
                if (state.IsDragImage)
                    return await ApplyDragImageAsync(state, (ArrayList)answerDict["moves"], ct).ConfigureAwait(false);
                int moved = 0;
                foreach (object mObj in (ArrayList)answerDict["moves"])
                {
                    var m = mObj as Dictionary<string, object>;
                    if (m == null) continue;
                    int srcIdx = Convert.ToInt32(m["itemIndex"]);
                    int dstIdx = Convert.ToInt32(m["targetIndex"]);
                    if (srcIdx >= 0 && srcIdx < state.DragItems.Count && dstIdx >= 0 && dstIdx < state.DropTargets.Count)
                    {
                        DragNode src = state.DragItems[srcIdx];
                        DragNode dst = state.DropTargets[dstIdx];
                        await _cdp.DragAsync(src.X, src.Y, dst.X, dst.Y, ct).ConfigureAwait(false);
                        moved++;
                        await Task.Delay(220, ct).ConfigureAwait(false);
                    }
                }
                return "drag:" + moved;
            }

            if (ansType == "inputs" && answerDict.ContainsKey("values") && answerDict["values"] is ArrayList && state.Controls.Exists(c => c.Kind == "dropdown"))
            {
                var vals = (ArrayList)answerDict["values"];
                int appliedDrops = 0;
                for (int m = 0; m < vals.Count && m < state.Controls.Count; m++)
                {
                    string targetVal = Convert.ToString(vals[m]) ?? string.Empty;
                    string clickTriggerJs = @"(function(idx) {
                        function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                        function isVisible(el) {
                            if (!el) return false;
                            var r = el.getBoundingClientRect();
                            if (r.width <= 0 || r.height <= 0) return false;
                            var st = window.getComputedStyle(el);
                            return st.visibility !== 'hidden' && st.display !== 'none';
                        }
                        function collect() {
                            var list = [];
                            var cmEls = document.querySelectorAll('.CodeMirror');
                            for (var c = 0; c < cmEls.length; c++) { if (isVisible(cmEls[c]) && cmEls[c].CodeMirror) list.push(cmEls[c]); }
                            function isDup(el) {
                                var er = el.getBoundingClientRect();
                                for (var p = 0; p < list.length; p++) {
                                    var prev = list[p];
                                    if (prev.contains(el) || el.contains(prev)) return true;
                                    var pr = prev.getBoundingClientRect();
                                    if (Math.abs((er.left + er.width / 2) - (pr.left + pr.width / 2)) < 10 && Math.abs((er.top + er.height / 2) - (pr.top + pr.height / 2)) < 10) return true;
                                }
                                return false;
                            }
                            var ySelects = document.querySelectorAll('.problem__block-list .select, main .select');
                            for (var ys = 0; ys < ySelects.length; ys++) {
                                var sb = ySelects[ys];
                                if (isVisible(sb) && sb.querySelector('.select__control') && !isDup(sb)) list.push(sb);
                            }
                            var taskRoot = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                            var raw = taskRoot.querySelectorAll('input, textarea, select, [role=""radio""], [role=""checkbox""], [role=""combobox""], [aria-haspopup=""listbox""], [aria-haspopup=""menu""], [aria-expanded], button.Select2-Button');
                            var hasNamedDrops = taskRoot.querySelectorAll('[aria-label=""Выберите вариант""]').length >= 2;
                            for (var i = 0; i < raw.length; i++) {
                                var el = raw[i];
                                if (el.closest('.CodeMirror, [role=""listbox""], [role=""menu""], [role=""option""], header, nav, footer, .A11yHidden') || !isVisible(el) || isDup(el)) continue;
                                var tag = el.tagName.toLowerCase();
                                var roleAttr = (el.getAttribute('role') || '').toLowerCase();
                                var hasPopup = (el.getAttribute('aria-haspopup') || '').toLowerCase();
                                var cls = String(el.className || '');
                                var isDrop = tag === 'select' || roleAttr === 'combobox' || hasPopup === 'listbox' || hasPopup === 'menu' || el.hasAttribute('aria-expanded') || /select2-button/i.test(cls);
                                if (hasNamedDrops && isDrop && clean(el.getAttribute('aria-label') || '').toLowerCase() !== 'выберите вариант') continue;
                                var t = (isDrop ? 'dropdown' : (el.getAttribute('type') || roleAttr || tag)).toLowerCase();
                                if (!isDrop && (t === 'hidden' || t === 'submit' || t === 'button')) continue;
                                list.push(el);
                            }
                            if (list.length === 0) {
                                var dropRoot = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                                var cand = dropRoot.querySelectorAll('button, [role=""button""], [tabindex], div, span');
                                var ignoreBtns = ['ответить', 'проверить', 'дальше', 'далее', 'продолжить', 'завершить', 'ещё раз', 'еще раз', 'сбросить', 'закрыть', 'подсказка', 'продолжение', 'закрыть подсказку'];
                                for (var d = 0; d < cand.length; d++) {
                                    var cel = cand[d];
                                    if (!isVisible(cel) || cel.disabled || cel.closest('header, nav, footer')) continue;
                                    var ctag = cel.tagName.toLowerCase();
                                    var crole = (cel.getAttribute('role') || '').toLowerCase();
                                    if ((ctag === 'div' || ctag === 'span') && crole !== 'button' && !cel.hasAttribute('tabindex')) {
                                        var cst = window.getComputedStyle(cel);
                                        if (cst.cursor !== 'pointer' && !cel.querySelector('svg')) continue;
                                        if (cel.querySelector('button, input, select, textarea, [role=""button""], [tabindex]')) continue;
                                    }
                                    var cr = cel.getBoundingClientRect();
                                    if (cr.width < 24 || cr.width > 340 || cr.height < 18 || cr.height > 64) continue;
                                    var ctxt = clean(cel.innerText);
                                    var clow = ctxt.toLowerCase();
                                    if (!ctxt || ctxt.length > 45) continue;
                                    var ig = false;
                                    for (var k = 0; k < ignoreBtns.length; k++) { if (clow === ignoreBtns[k] || clow.indexOf(ignoreBtns[k]) >= 0) { ig = true; break; } }
                                    if (!ig) list.push(cel);
                                }
                            }
                            return list;
                        }
                        if (idx === 0 || !window.__ysDrops) { window.__ysDrops = collect(); }
                        var els = window.__ysDrops;
                        var el = els[idx];
                        if (!el) return JSON.stringify({ status: 'missing' });
                        var sel = (el.tagName.toLowerCase() === 'select') ? el : (el.querySelector ? el.querySelector('select') : null);
                        if (sel) {
                            window.__ysActiveSelect = sel;
                            return JSON.stringify({ status: 'native-select' });
                        }
                        var clickTarget = el.querySelector('.select__control') || el;
                        clickTarget.scrollIntoView({ block: 'center' });
                        var rr = clickTarget.getBoundingClientRect();
                        return JSON.stringify({ status: 'opened', x: Math.round(rr.left + rr.width / 2), y: Math.round(rr.top + rr.height / 2) });
                    })(" + m + ")";

                    object trigRaw = await _cdp.EvaluateAsync(clickTriggerJs, state.TargetContextId, ct).ConfigureAwait(false);
                    var trigDict = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(trigRaw));
                    string trigStatus = GetString(trigDict, "status");
                    if (trigStatus == "native-select")
                    {
                        string selectJs = @"(function(val) {
                            var el = window.__ysActiveSelect;
                            if (!el) return false;
                            var target = String(val || '').trim().toLowerCase();
                            var matchIdx = -1;
                            for (var o = 0; o < el.options.length; o++) {
                                var ot = el.options[o].text.trim().toLowerCase();
                                var ov = el.options[o].value.trim().toLowerCase();
                                if (ot === target || ov === target) { matchIdx = o; break; }
                                if (matchIdx < 0 && target.length >= 2 && (ot.indexOf(target) >= 0 || ov.indexOf(target) >= 0)) matchIdx = o;
                            }
                            if (matchIdx < 0) return false;
                            var desc = Object.getOwnPropertyDescriptor(window.HTMLSelectElement.prototype, 'value');
                            if (desc && desc.set) desc.set.call(el, el.options[matchIdx].value);
                            el.selectedIndex = matchIdx;
                            el.dispatchEvent(new Event('input', { bubbles: true }));
                            el.dispatchEvent(new Event('change', { bubbles: true }));
                            return true;
                        })(" + _json.Serialize(targetVal) + ")";
                        object selected = await _cdp.EvaluateAsync(selectJs, state.TargetContextId, ct).ConfigureAwait(false);
                        if (!(selected is bool) || !(bool)selected)
                            throw new InvalidOperationException("Нужный пункт списка не найден. Отправка ответа отменена.");
                        appliedDrops++;
                        continue;
                    }

                    if (trigStatus == "opened")
                    {
                        int tx = Convert.ToInt32(trigDict["x"]);
                        int ty = Convert.ToInt32(trigDict["y"]);
                        await _cdp.ClickAtAsync(tx, ty, ct).ConfigureAwait(false);
                        await Task.Delay(140, ct).ConfigureAwait(false);
                        string pickJs = @"(function(activeIdx, val) {
                            function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                            function isVisible(el) {
                            if (!el) return false;
                            var r = el.getBoundingClientRect();
                            if (r.width <= 0 || r.height <= 0) return false;
                            var st = window.getComputedStyle(el);
                            return st.visibility !== 'hidden' && st.display !== 'none';
                        }
                            var activeTrig = window.__ysDrops ? window.__ysDrops[activeIdx] : null;
                            var trigRect = activeTrig ? activeTrig.getBoundingClientRect() : null;
                            function isOtherTrigger(el) {
                                if (!window.__ysDrops) return false;
                                for (var i = 0; i < window.__ysDrops.length; i++) {
                                    var tr = window.__ysDrops[i];
                                    if (tr === el || el.contains(tr)) return true;
                                    if (i !== activeIdx && tr.contains(el)) return true;
                                }
                                return false;
                            }
                            function isOptionNode(el) {
                                var role = (el.getAttribute('role') || '').toLowerCase();
                                if (role === 'option' || role === 'menuitem') return true;
                                if (el.tagName === 'LI') return true;
                                var cls = String(el.className || '');
                                return /select2-item|menu-item|menu__item|select__item/i.test(cls);
                            }
                            var target = String(val || '').trim().toLowerCase();
                            function findIn(nodeList) {
                                var exactPopup = null;
                                var exactAny = null;
                                var partial = null;
                                for (var k = 0; k < nodeList.length; k++) {
                                    var it = nodeList[k];
                                    if (!isVisible(it) || isOtherTrigger(it)) continue;
                                    if (it.closest('.A11yHidden, .selected, .select__control')) continue;
                                    var r = it.getBoundingClientRect();
                                    if (r.height < 12 || r.height > 80 || r.width < 8 || r.width > 420) continue;
                                    var inPortal = !it.closest('.problem__block-list');
                                    var inPopup = inPortal || !!(it.closest('[role=""listbox""], [role=""menu""], [class*=""popup"" i], [class*=""menu"" i], [class*=""dropdown"" i]'));
                                    if (!inPopup && trigRect && Math.abs(r.top - trigRect.top) < 6 && Math.abs(r.left - trigRect.left) < 12) continue;
                                    var txt = clean(it.innerText).toLowerCase();
                                    if (!txt) continue;
                                    if (!isOptionNode(it)) {
                                        var hasMatchingChild = false;
                                        for (var c = 0; c < it.children.length; c++) {
                                            if (clean(it.children[c].innerText).toLowerCase() === txt) { hasMatchingChild = true; break; }
                                        }
                                        if (hasMatchingChild) continue;
                                    }
                                    if (txt === target) {
                                        if (inPopup) {
                                            if (!exactPopup || isOptionNode(it)) exactPopup = it;
                                        }
                                        if (!exactAny || isOptionNode(it)) exactAny = it;
                                    } else if (!partial && target.length >= 2 && txt.indexOf(target) >= 0 && txt.length <= target.length + 20) {
                                        partial = it;
                                    }
                                }
                                return exactPopup || exactAny || partial;
                            }
                            var chosen = findIn(document.querySelectorAll('[role=""option""], [role=""menuitem""], .Select2-Item, .Menu-Item, .select__popup *, .popup *, [class*=""popup"" i] *, [class*=""select__menu"" i] *, [role=""listbox""] *, [role=""menu""] *, ol li, ul li'));
                            if (!chosen) {
                                var allDivs = document.querySelectorAll('body > div *, [class*=""select_opened""] *');
                                chosen = findIn(allDivs);
                            }
                            if (chosen) {
                                chosen.scrollIntoView({ block: 'nearest' });
                                var rr = chosen.getBoundingClientRect();
                                return JSON.stringify({ found: true, x: Math.round(rr.left + rr.width / 2), y: Math.round(rr.top + rr.height / 2) });
                            }
                            return JSON.stringify({ found: false });
                        })(" + m + ", " + _json.Serialize(targetVal) + ")";
                        object pickRaw = await _cdp.EvaluateAsync(pickJs, state.TargetContextId, ct).ConfigureAwait(false);
                        var pickDict = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(pickRaw));
                        if (pickDict == null || !GetBool(pickDict, "found"))
                        {
                            await Task.Delay(120, ct).ConfigureAwait(false);
                            pickRaw = await _cdp.EvaluateAsync(pickJs, state.TargetContextId, ct).ConfigureAwait(false);
                            pickDict = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(pickRaw));
                        }
                        if (pickDict != null && GetBool(pickDict, "found"))
                        {
                            int ox = Convert.ToInt32(pickDict["x"]);
                            int oy = Convert.ToInt32(pickDict["y"]);
                            await _cdp.ClickAtAsync(ox, oy, ct).ConfigureAwait(false);
                            appliedDrops++;
                        }
                        else
                        {
                            await _cdp.EvaluateAsync("document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }))", state.TargetContextId, ct).ConfigureAwait(false);
                            throw new InvalidOperationException("Нужный пункт списка не найден. Отправка ответа отменена.");
                        }
                        await Task.Delay(80, ct).ConfigureAwait(false);
                    }
                    else if (trigStatus != "native-select")
                        throw new InvalidOperationException("Поле списка больше недоступно. Отправка ответа отменена.");
                }
                return "inputs:" + appliedDrops;
            }

            string actionJson = _json.Serialize(answerDict);
            string applyScript = @"(function(ans, expectedCount) {
                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0) return false;
                    var st = window.getComputedStyle(el);
                    return st.visibility !== 'hidden' && st.display !== 'none';
                }
                function setDropdownOrSelect(el, val) {
                    var target = String(val || '').trim().toLowerCase();
                    if (el.tagName.toLowerCase() === 'select') {
                        for (var o = 0; o < el.options.length; o++) {
                            if (el.options[o].text.trim().toLowerCase() === target || el.options[o].value.trim().toLowerCase() === target) {
                                el.selectedIndex = o;
                                el.dispatchEvent(new Event('change', { bubbles: true }));
                                return true;
                            }
                        }
                        return false;
                    }
                    el.click();
                    var items = document.querySelectorAll('[role=""option""], .Select2-Item, .Menu-Item');
                    for (var k = 0; k < items.length; k++) {
                        var txt = (items[k].innerText || '').trim().toLowerCase();
                        if (txt === target || txt.indexOf(target) >= 0) {
                            items[k].click();
                            return true;
                        }
                    }
                    return false;
                }
                function setNativeValue(el, val) {
                    if (el.tagName.toLowerCase() === 'select' || el.getAttribute('role') === 'combobox' || el.getAttribute('aria-haspopup') === 'listbox' || (el.className && String(el.className).indexOf('Select2-Button') >= 0)) {
                        setDropdownOrSelect(el, val);
                        return;
                    }
                    if (el && el.CodeMirror) {
                        el.CodeMirror.setValue(val);
                        return;
                    }
                    var cm = el.closest ? el.closest('.CodeMirror') : null;
                    if (cm && cm.CodeMirror) {
                        cm.CodeMirror.setValue(val);
                        return;
                    }
                    if (window.ace && el.closest && el.closest('.ace_editor')) {
                        window.ace.edit(el.closest('.ace_editor')).setValue(val, -1);
                        return;
                    }
                    var proto = el.tagName.toLowerCase() === 'textarea'
                        ? window.HTMLTextAreaElement.prototype
                        : window.HTMLInputElement.prototype;
                    var desc = Object.getOwnPropertyDescriptor(proto, 'value');
                    if (desc && desc.set) desc.set.call(el, val);
                    else el.value = val;
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                }
                var els = [];
                function isDup(el) {
                    var er = el.getBoundingClientRect();
                    for (var p = 0; p < els.length; p++) {
                        var prev = els[p];
                        if (prev.contains(el) || el.contains(prev)) return true;
                        var pr = prev.getBoundingClientRect();
                        if (Math.abs((er.left + er.width / 2) - (pr.left + pr.width / 2)) < 10 && Math.abs((er.top + er.height / 2) - (pr.top + pr.height / 2)) < 10) return true;
                    }
                    return false;
                }
                var cmEls = document.querySelectorAll('.CodeMirror');
                for (var c = 0; c < cmEls.length; c++) {
                    if (isVisible(cmEls[c]) && cmEls[c].CodeMirror) els.push(cmEls[c]);
                }
                var taskRoot = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                var raw = taskRoot.querySelectorAll('input, textarea, select, [role=""radio""], [role=""checkbox""], [role=""combobox""], [aria-haspopup=""listbox""], [aria-haspopup=""menu""], [aria-expanded], button.Select2-Button');
                var hasNamedDrops = taskRoot.querySelectorAll('[aria-label=""Выберите вариант""]').length >= 2;
                for (var i = 0; i < raw.length; i++) {
                    var el = raw[i];
                    if (el.closest('.CodeMirror, [role=""listbox""], [role=""menu""], [role=""option""], header, nav, footer, .A11yHidden')) continue;
                    if (!isVisible(el) || isDup(el)) continue;
                    var tag = el.tagName.toLowerCase();
                    var roleAttr = (el.getAttribute('role') || '').toLowerCase();
                    var hasPopup = (el.getAttribute('aria-haspopup') || '').toLowerCase();
                    var cls = String(el.className || '');
                    var isDrop = tag === 'select' || roleAttr === 'combobox' || hasPopup === 'listbox' || hasPopup === 'menu' || el.hasAttribute('aria-expanded') || /select2-button/i.test(cls);
                    if (hasNamedDrops && isDrop && (el.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim().toLowerCase() !== 'выберите вариант') continue;
                    var t = (isDrop ? 'dropdown' : (el.getAttribute('type') || roleAttr || tag)).toLowerCase();
                    if (!isDrop && (t === 'hidden' || t === 'submit' || t === 'button')) continue;
                    els.push(el);
                }
                if (els.length === 0) {
                    var cand = taskRoot.querySelectorAll('button, [role=""button""], [tabindex], div, span');
                    var ignoreBtns = ['ответить', 'проверить', 'дальше', 'далее', 'продолжить', 'завершить', 'ещё раз', 'еще раз', 'сбросить', 'закрыть', 'подсказка', 'продолжение', 'закрыть подсказку'];
                    for (var d = 0; d < cand.length; d++) {
                        var cel = cand[d];
                        if (!isVisible(cel) || cel.disabled || cel.closest('header, nav, footer')) continue;
                        var ctag = cel.tagName.toLowerCase();
                        var crole = (cel.getAttribute('role') || '').toLowerCase();
                        if ((ctag === 'div' || ctag === 'span') && crole !== 'button' && !cel.hasAttribute('tabindex')) {
                            var cst = window.getComputedStyle(cel);
                            if (cst.cursor !== 'pointer' && !cel.querySelector('svg')) continue;
                            if (cel.querySelector('button, input, select, textarea, [role=""button""], [tabindex]')) continue;
                        }
                        var cr = cel.getBoundingClientRect();
                        if (cr.width < 24 || cr.width > 340 || cr.height < 18 || cr.height > 64) continue;
                        var ctxt = (cel.innerText || '').replace(/\s+/g, ' ').trim();
                        var clow = ctxt.toLowerCase();
                        if (!ctxt || ctxt.length > 45) continue;
                        var ig = false;
                        for (var kg = 0; kg < ignoreBtns.length; kg++) { if (clow === ignoreBtns[kg] || clow.indexOf(ignoreBtns[kg]) >= 0) { ig = true; break; } }
                        if (!ig) els.push(cel);
                    }
                }

                if (els.length !== expectedCount) throw new Error('Набор полей изменился. Ответ не применён.');
                if (ans.type === 'choice' && Array.isArray(ans.indices)) {
                    for (var k = 0; k < els.length; k++) {
                        var chosen = ans.indices.indexOf(k) >= 0;
                        var kind = (els[k].getAttribute('type') || els[k].getAttribute('role') || '').toLowerCase();
                        var checked = els[k].checked === true || els[k].getAttribute('aria-checked') === 'true';
                        if (kind === 'checkbox') {
                            if (chosen !== checked) els[k].click();
                        } else if (chosen && !checked) els[k].click();
                    }
                    return 'choice:' + ans.indices.join(',');
                }
                if (ans.type === 'inputs' && Array.isArray(ans.values)) {
                    for (var m = 0; m < ans.values.length && m < els.length; m++) {
                        setNativeValue(els[m], String(ans.values[m]));
                    }
                    return 'inputs:' + ans.values.length;
                }
                return 'noop';
            })(" + actionJson + ", " + state.Controls.Count + ")";

            object applied = await _cdp.EvaluateAsync(applyScript, state.TargetContextId, ct).ConfigureAwait(false);
            return Convert.ToString(applied);
        }

        public async Task<bool> FillYandexKidsLoginAsync(string schoolCode, string login, CancellationToken ct)
        {
            string argsJson = _json.Serialize(new Dictionary<string, object>
            {
                { "school", schoolCode ?? string.Empty },
                { "login", login ?? string.Empty }
            });
            string script = @"(function(creds) {
                function setNativeValue(el, val) {
                    var desc = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value');
                    if (desc && desc.set) desc.set.call(el, val);
                    else el.value = val;
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                }
                var inputs = Array.prototype.slice.call(document.querySelectorAll('input'));
                var visible = inputs.filter(function(el) {
                    var r = el.getBoundingClientRect();
                    return r.width > 0 && r.height > 0 && el.type !== 'hidden';
                });
                if (visible.length === 0) return false;
                var filled = false;
                for (var i = 0; i < visible.length; i++) {
                    var el = visible[i];
                    var hint = ((el.placeholder || '') + ' ' + (el.name || '') + ' ' + (el.getAttribute('aria-label') || '')).toLowerCase();
                    if ((hint.indexOf('школ') >= 0 || hint.indexOf('код') >= 0) && creds.school) {
                        setNativeValue(el, creds.school);
                        filled = true;
                    } else if ((hint.indexOf('логин') >= 0 || hint.indexOf('имя') >= 0 || hint.indexOf('login') >= 0) && creds.login) {
                        setNativeValue(el, creds.login);
                        filled = true;
                    }
                }
                if (!filled && visible.length >= 2) {
                    if (creds.login) setNativeValue(visible[0], creds.login);
                    if (creds.school) setNativeValue(visible[1], creds.school);
                    filled = true;
                }
                return filled;
            })(" + argsJson + ")";

            object res = await _cdp.EvaluateAsync(script, ct).ConfigureAwait(false);
            return res is bool && (bool)res;
        }

        public async Task<string> ExtractDebugDomAsync(CancellationToken ct)
        {
            const string script = @"(function() {
                var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                return JSON.stringify({
                    url: location.href,
                    text: root ? (root.innerText || '').slice(0, 4000) : '',
                    html: root ? (root.outerHTML || '').slice(0, 14000) : ''
                });
            })()";
            object raw = await _cdp.EvaluateAsync(script, ct).ConfigureAwait(false);
            return Convert.ToString(raw) ?? string.Empty;
        }

        public async Task<bool> ClickButtonAsync(string[] titles, CancellationToken ct, int? contextId = null)
        {
            return !string.IsNullOrEmpty(await FindButtonAsync(titles, ct, true, contextId).ConfigureAwait(false));
        }

        public async Task<string> FindButtonAsync(string[] titles, CancellationToken ct, bool click = false, int? contextId = null)
        {
            string titlesJson = _json.Serialize(titles);
            string script = @"(function(targets, click) {
                function clean(s) { return (s || '').replace(/\s+/g, ' ').trim().toLowerCase(); }
                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0) return false;
                    var st = window.getComputedStyle(el);
                    return st.visibility !== 'hidden' && st.display !== 'none';
                }
                var btns = document.querySelectorAll('button, [role=""button""]');
                var matches = [];
                for (var i = 0; i < btns.length; i++) {
                    var b = btns[i];
                    if (!isVisible(b) || b.disabled || b.getAttribute('aria-disabled') === 'true') continue;
                    var t = clean(b.innerText || b.getAttribute('aria-label'));
                    for (var k = 0; k < targets.length; k++) {
                        if (t === clean(targets[k]) || (!click && t.indexOf(clean(targets[k])) >= 0)) {
                            matches.push(b);
                            break;
                        }
                    }
                }
                if (matches.length !== 1) return '';
                var title = (matches[0].innerText || matches[0].getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim();
                if (click) matches[0].click();
                return title;
            })(" + titlesJson + ", " + (click ? "true" : "false") + ")";

            object res = await _cdp.EvaluateAsync(script, contextId, ct).ConfigureAwait(false);
            return Convert.ToString(res) ?? string.Empty;
        }

        private static List<TaskControl> ReadControls(Dictionary<string, object> data)
        {
            var controls = new List<TaskControl>();
            if (data == null || !data.ContainsKey("controls") || !(data["controls"] is ArrayList)) return controls;
            foreach (object item in (ArrayList)data["controls"])
            {
                var control = item as Dictionary<string, object>;
                if (control == null) continue;
                controls.Add(new TaskControl
                {
                    Index = Convert.ToInt32(control["index"]),
                    Kind = GetString(control, "kind"),
                    Label = GetString(control, "label"),
                    Value = GetString(control, "value"),
                    Checked = GetBool(control, "checked")
                });
            }
            return controls;
        }

        private async Task<PageTaskState> ReadImageChoiceAsync(int? contextId, CancellationToken ct)
        {
            object raw = await _cdp.EvaluateAsync(ImageChoiceScript, contextId, ct).ConfigureAwait(false);
            var data = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(raw));
            return new PageTaskState
            {
                IsImageChoice = true,
                ImageChoiceSource = GetString(data, "source"),
                Controls = ReadControls(data),
                Markers = ReadMarkers(data),
                TargetContextId = contextId
            };
        }

        private async Task<string> ApplyImageChoiceAsync(PageTaskState state, ArrayList indices, CancellationToken ct)
        {
            var selected = new HashSet<int>();
            foreach (object index in indices) selected.Add((int)index);
            var expected = state.Controls.ConvertAll(control => control.Checked);
            for (int i = 0; i < state.Controls.Count; i++)
            {
                PageTaskState live = await ReadImageChoiceAsync(state.TargetContextId, ct).ConfigureAwait(false);
                if (live.ImageChoiceSource != state.ImageChoiceSource || live.Controls.Count != state.Controls.Count)
                    throw new InvalidOperationException("Картинка или области изменились. Распознайте задание заново.");
                for (int j = 0; j < expected.Count; j++)
                    if (live.Controls[j].Checked != expected[j])
                        throw new InvalidOperationException("Отметки на картинке изменились после предпросмотра. Выбор остановлен.");
                bool chosen = selected.Contains(i);
                if (chosen == expected[i]) continue;
                string target = @"(function(selector, value, checked) {
                    var live = JSON.parse(" + ImageChoiceScript + @");
                    if (live.source !== " + _json.Serialize(state.ImageChoiceSource) + @")
                        throw new Error('Картинка или области изменились.');
                    var area = document.querySelector(selector);
                    var input = area && area.querySelector('input[type=checkbox]');
                    if (!input || input.value !== value || input.checked !== checked || input.disabled || input.readOnly ||
                        area.classList.contains('HitArea_disabled') || area.classList.contains('HitArea_readOnly'))
                        throw new Error('Область недоступна для выбора.');
                    return area;
                })(" + _json.Serialize(live.Markers[i].Selector) + "," + _json.Serialize(live.Controls[i].Value) + "," + _json.Serialize(expected[i]) + ")";
                await _cdp.ClickElementAsync(target, state.TargetContextId, ct).ConfigureAwait(false);
                expected[i] = chosen;
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(600);
                while (true)
                {
                    PageTaskState after = await ReadImageChoiceAsync(state.TargetContextId, ct).ConfigureAwait(false);
                    if (after.ImageChoiceSource != state.ImageChoiceSource || after.Controls.Count != expected.Count)
                        throw new InvalidOperationException("Картинка изменилась после клика. Выбор остановлен, ответ не отправлен.");
                    for (int j = 0; j < expected.Count; j++)
                        if (j != i && after.Controls[j].Checked != expected[j])
                            throw new InvalidOperationException("Изменилась другая отметка на картинке. Ответ не отправлен.");
                    if (after.Controls[i].Checked == chosen) break;
                    if (DateTime.UtcNow >= deadline)
                        throw new InvalidOperationException("Клик не изменил нужную отметку на картинке. Ответ не отправлен.");
                    await Task.Delay(30, ct).ConfigureAwait(false);
                }
            }
            return "choice:" + string.Join(",", indices.ToArray());
        }

        private static List<TaskMarker> ReadMarkers(Dictionary<string, object> data)
        {
            var markers = new List<TaskMarker>();
            if (data == null || !data.ContainsKey("markers") || !(data["markers"] is ArrayList)) return markers;
            foreach (Dictionary<string, object> marker in (ArrayList)data["markers"])
                markers.Add(new TaskMarker
                {
                    Kind = GetString(marker, "kind"),
                    Index = Convert.ToInt32(marker["index"]),
                    Selector = GetString(marker, "selector")
                });
            return markers;
        }

        private async Task<PageTaskState> ReadDragImageAsync(int? contextId, bool includeImages, CancellationToken ct)
        {
            object raw = await _cdp.EvaluateAsync(DragImageScript + (includeImages ? "(true)" : "(false)"), contextId, ct).ConfigureAwait(false);
            var data = _json.Deserialize<Dictionary<string, object>>(Convert.ToString(raw));
            var state = new PageTaskState
            {
                IsDragImage = GetBool(data, "hasDragImage"),
                IsDragInProgress = GetBool(data, "dragging"),
                DragImageSource = GetString(data, "source")
            };
            state.Markers = ReadMarkers(data);
            if (!state.IsDragImage) return state;
            var groups = new Dictionary<int, string>();
            if (includeImages)
            {
                foreach (Dictionary<string, object> group in (ArrayList)data["groups"])
                {
                    ct.ThrowIfCancellationRequested();
                    groups.Add(Convert.ToInt32(group["index"]), await OcrHelper.RecognizePngBase64Async(GetString(group, "img"), true).ConfigureAwait(false));
                }
            }
            foreach (Dictionary<string, object> item in (ArrayList)data["items"])
            {
                ct.ThrowIfCancellationRequested();
                string label = GetString(item, "label");
                if (includeImages && string.IsNullOrEmpty(label))
                    label = await OcrHelper.RecognizePngBase64Async(GetString(item, "img")).ConfigureAwait(false);
                state.DragItems.Add(new DragNode
                {
                    Index = Convert.ToInt32(item["index"]),
                    Key = GetString(item, "key"),
                    Label = string.IsNullOrEmpty(label) ? "Карточка " + (Convert.ToInt32(item["index"]) + 1) : label,
                    TargetIndex = item["targetIndex"] == null ? (int?)null : Convert.ToInt32(item["targetIndex"]),
                    X = Convert.ToInt32(item["x"]),
                    Y = Convert.ToInt32(item["y"])
                });
            }
            foreach (Dictionary<string, object> target in (ArrayList)data["targets"])
            {
                ct.ThrowIfCancellationRequested();
                string label = GetString(target, "label");
                int group = Convert.ToInt32(target["group"]);
                if (string.IsNullOrEmpty(label) && group >= 0)
                {
                    string title;
                    groups.TryGetValue(group, out title);
                    label = (string.IsNullOrEmpty(title) ? "Группа " + (group + 1) + " слева направо" : title) +
                        ", место " + (Convert.ToInt32(target["row"]) + 1);
                }
                if (includeImages && string.IsNullOrEmpty(label))
                    label = await OcrHelper.RecognizePngBase64Async(GetString(target, "img")).ConfigureAwait(false);
                state.DropTargets.Add(new DragNode
                {
                    Index = Convert.ToInt32(target["index"]),
                    Label = string.IsNullOrEmpty(label) ? "Место " + (Convert.ToInt32(target["index"]) + 1) : label,
                    X = Convert.ToInt32(target["x"]),
                    Y = Convert.ToInt32(target["y"])
                });
            }
            return state;
        }

        private async Task<string> ApplyDragImageAsync(PageTaskState state, ArrayList moves, CancellationToken ct)
        {
            var pending = new List<KeyValuePair<int, int>>();
            foreach (Dictionary<string, object> move in moves)
                pending.Add(new KeyValuePair<int, int>(Convert.ToInt32(move["itemIndex"]), Convert.ToInt32(move["targetIndex"])));
            int moved = 0;
            while (pending.Count > 0)
            {
                PageTaskState live = await ReadDragImageAsync(state.TargetContextId, false, ct).ConfigureAwait(false);
                if (!live.IsDragImage || live.IsDragInProgress || live.DragImageSource != state.DragImageSource ||
                    live.DragItems.Count != state.DragItems.Count || live.DropTargets.Count != state.DropTargets.Count)
                    throw new InvalidOperationException("Карточки или места изменились. Распознайте задание заново и подтвердите новый план.");
                var cards = new Dictionary<string, DragNode>(StringComparer.Ordinal);
                foreach (DragNode card in live.DragItems)
                {
                    if (cards.ContainsKey(card.Key))
                        throw new InvalidOperationException("Не удалось однозначно различить одинаковые карточки. Перетаскивание остановлено.");
                    cards.Add(card.Key, card);
                }
                foreach (DragNode card in state.DragItems)
                    if (!cards.ContainsKey(card.Key))
                        throw new InvalidOperationException("Набор карточек изменился. Распознайте задание заново.");
                int next = pending.FindIndex(move => !live.DragItems.Exists(card =>
                    card.TargetIndex == move.Value && card.Key != state.DragItems[move.Key].Key));
                if (next < 0)
                    throw new InvalidOperationException("Целевые места заняты другими карточками. Освободите их и распознайте задание заново.");
                KeyValuePair<int, int> step = pending[next];
                DragNode source = cards[state.DragItems[step.Key].Key];
                DragNode target = live.DropTargets[step.Value];
                if (source.TargetIndex != step.Value)
                {
                    await _cdp.DragAsync(source.X, source.Y, target.X, target.Y, ct).ConfigureAwait(false);
                    await Task.Delay(220, ct).ConfigureAwait(false);
                    PageTaskState after = await ReadDragImageAsync(state.TargetContextId, false, ct).ConfigureAwait(false);
                    DragNode placed = after.DragItems.Find(card => card.Key == source.Key);
                    if (placed == null || placed.TargetIndex != step.Value)
                        throw new InvalidOperationException("Карточка не попала в выбранное место. Перетаскивание остановлено, ответ не отправлен.");
                    moved++;
                }
                pending.RemoveAt(next);
            }
            return "drag:" + moved;
        }

        private async Task<List<DragNode>> GetCurrentDragNodesAsync(CancellationToken ct)
        {
            const string script = @"(function() {
                function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    return r.width > 12 && r.height > 12;
                }
                var root = document.querySelector('.problem__block-list') || document.querySelector('main') || document.body;
                var items = [];
                var all = root.querySelectorAll('div, span, li');
                for (var i = 0; i < all.length; i++) {
                    var el = all[i];
                    if (!isVisible(el)) continue;
                    var st = window.getComputedStyle(el);
                    var r = el.getBoundingClientRect();
                    var txt = clean(el.innerText);
                    if ((el.getAttribute('draggable') === 'true' || st.cursor === 'grab' || st.cursor === '-webkit-grab') && txt && txt.length <= 120 && r.width < 450 && r.height < 120) {
                        items.push({ index: items.length, label: txt, x: Math.round(r.x + r.width / 2), y: Math.round(r.y + r.height / 2) });
                    }
                }
                items.sort(function(a, b) {
                    if (Math.abs(a.y - b.y) > 10) return a.y - b.y;
                    return a.x - b.x;
                });
                for (var k = 0; k < items.length; k++) items[k].index = k;
                return JSON.stringify(items);
            })()";

            var nodes = new List<DragNode>();
            try
            {
                object raw = await _cdp.EvaluateAsync(script, ct).ConfigureAwait(false);
                var arr = _json.Deserialize<ArrayList>(Convert.ToString(raw));
                if (arr != null)
                {
                    foreach (object obj in arr)
                    {
                        var d = obj as Dictionary<string, object>;
                        if (d == null) continue;
                        nodes.Add(new DragNode
                        {
                            Index = Convert.ToInt32(d["index"]),
                            Label = GetString(d, "label"),
                            X = Convert.ToInt32(d["x"]),
                            Y = Convert.ToInt32(d["y"])
                        });
                    }
                }
            }
            catch
            {
            }
            return nodes;
        }

        private static string BuildPrompt(PageTaskState state, string retryNote, bool explain = false)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Реши задание из Яндекс Учебника.");
            sb.AppendLine("Условие:");
            sb.AppendLine(state.QuestionText);
            sb.AppendLine();
            sb.AppendLine(state.IsImageChoice ? "Области для выбора на картинке:" : "Доступные элементы ввода:");
            foreach (TaskControl ctrl in state.Controls)
            {
                sb.AppendFormat("- index={0}, kind={1}, label=\"{2}\", value=\"{3}\"",
                    ctrl.Index, ctrl.Kind, ctrl.Label, ctrl.Value);
                sb.AppendLine();
            }
            if (state.IsImageChoice)
                sb.AppendLine("Это выбор областей кликами, не ввод текста и не перетаскивание. x/y задают левый верхний угол области в процентах от картинки. Сопоставь области с изображением. Номер области начинается с 1, а indices с 0: область 1 = index 0. Верни все подходящие индексы; их количество определяется условием.");
            if (state.DragItems.Count > 0)
            {
                if (state.IsReorderList)
                {
                    sb.AppendLine("Элементы для расстановки в правильном порядке (сейчас сверху вниз / слева направо):");
                    foreach (DragNode d in state.DragItems)
                    {
                        sb.AppendFormat("- itemIndex={0}, text=\"{1}\"", d.Index, d.Label);
                        sb.AppendLine();
                    }
                }
                else
                {
                    sb.AppendLine("Перетаскиваемые карточки (dragItems):");
                    foreach (DragNode d in state.DragItems)
                    {
                        sb.AppendFormat("- itemIndex={0}, text=\"{1}\", x={2}, y={3}, currentTargetIndex={4}",
                            d.Index, d.Label, d.X, d.Y, d.TargetIndex.HasValue ? d.TargetIndex.Value.ToString() : "none");
                        sb.AppendLine();
                    }
                    sb.AppendLine("Целевые зоны (dropTargets):");
                    foreach (DragNode t in state.DropTargets)
                    {
                        sb.AppendFormat("- targetIndex={0}, label=\"{1}\", x={2}, y={3}", t.Index, t.Label, t.X, t.Y);
                        sb.AppendLine();
                    }
                    sb.AppendLine("Координаты x/y заданы в пикселях от левого верхнего угла видимой страницы. Сопоставь места с подписями групп на скриншоте.");
                    if (state.IsDragImage)
                        sb.AppendLine("Каждый targetIndex обозначает отдельное место для одной карточки, а не всю группу. Не используй одно место дважды; внутри нужной группы выбирай разные места. Карточки с currentTargetIndex уже размещены, но их можно перенести в другое место.");
                }
            }
            if (!string.IsNullOrEmpty(retryNote))
            {
                sb.AppendLine();
                sb.AppendLine("Примечание к прошлой попытке: " + retryNote);
            }
            sb.AppendLine();
            if (state.IsProgramTask)
            {
                if (!string.IsNullOrWhiteSpace(state.ProgramExample))
                {
                    sb.AppendLine("Пример стандартного ввода в текущем тесте:");
                    sb.AppendLine(state.ProgramExample);
                }
                if (explain)
                    sb.AppendLine("Объясни формат ввода и вывода, алгоритм и проверку примеров. Верни только JSON {\"explanation\":\"текст объяснения\"}.");
                else
                    sb.AppendLine("Напиши полную программу на языке редактора или на языке, указанном в условии. Если язык не указан и редактор пуст, используй Python 3. Сохрани нужный шаблон. Программа читает входные данные из стандартного ввода и выводит только результат в требуемом формате. Не зашивай пример в код. Верни только JSON {\"type\":\"inputs\",\"values\":[\"полный исходный код с переносами строк\"]}, без Markdown.");
                return sb.ToString();
            }
            if (explain)
            {
                sb.AppendLine("Вместо действий дай понятное учебное объяснение по-русски: правило, основные шаги и проверку результата. Не раскрывай внутренний ход размышлений. Верни только JSON {\"explanation\":\"текст объяснения\"}. Не используй type, indices, values, moves или order.");
                return sb.ToString();
            }
            sb.AppendLine("Верни строго JSON одного из форматов:");
            sb.AppendLine("1) Для выбора вариантов (radio/checkbox): {\"type\":\"choice\",\"indices\":[0]}");
            sb.AppendLine("   - Если kind=radio: выбери ровно 1 индекс.");
            sb.AppendLine(state.IsImageChoice ? "   - Для областей на картинке укажи только подходящие индексы, даже если подходит одна область." : "   - Если kind=checkbox (квадратики): в Яндекс Учебнике обычно 2 и более верных ответа — обязательно укажи ВСЕ подходящие индексы (не меньше 2).");
            sb.AppendLine("2) Для ввода текста/чисел/кода/списков по порядку: {\"type\":\"inputs\",\"values\":[\"ответ\"]}");
            sb.AppendLine("   - Для kind=dropdown укажи в values точный текст выбранного пункта для каждого выпадающего списка по порядку.");
            sb.AppendLine("   - ВАЖНО для kind=code: поле value содержит ВЕСЬ код файла! Верни в values ПОЛНЫЙ обновлённый код всего файла целиком (сохранив <html>, <head>, <style>, <body> и прочий шаблон), а не только добавленный фрагмент.");
            if (state.IsReorderList)
            {
                sb.AppendLine("3) Для расстановки элементов списка в правильном порядке: {\"type\":\"reorder\",\"order\":[0,1,2]}");
                sb.AppendLine("   - В массиве order перечисли ВСЕ itemIndex в нужном итоговом порядке (от первого к последнему, сверху вниз).");
            }
            else
            {
                sb.AppendLine("3) Для перетаскивания карточек в зоны: {\"type\":\"drag\",\"moves\":[{\"itemIndex\":0,\"targetIndex\":0}]}");
            }
            return sb.ToString();
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return string.Empty;
            return Convert.ToString(dict[key]);
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return false;
            return Convert.ToBoolean(dict[key]);
        }
    }
}
