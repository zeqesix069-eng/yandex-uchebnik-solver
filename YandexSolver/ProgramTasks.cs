// ProgramTasks.cs
using System;
using System.Threading;
using System.Threading.Tasks;

namespace YandexSolver
{
    public sealed partial class LessonAutomation
    {
        private const string ProgramEditorScript = @"
            var programRunLabels = /^(запустить|выполнить)( (код|программу))?$/i;
            var programBusyLabels = /^(запуск|запускается|выполняется|остановить)([.…]+)?$/i;
            var programSubmitLabels = /^(ответить|проверить)$/i;
            var editorSelector = '.CodeMirror, .cm-editor, .ace_editor, .monaco-editor, textarea';

            function programVisible(el) {
                if (!el || !el.getClientRects().length) return false;
                return getComputedStyle(el).visibility === 'visible';
            }

            function enabledProgramButton(el) {
                return el && !el.disabled && el.getAttribute('aria-disabled') !== 'true';
            }

            function programLabel(el) {
                return (el.innerText || el.getAttribute('aria-label') || '').trim().replace(/\s+/g, ' ');
            }

            function programText(text) {
                return String(text == null ? '' : text).replace(/\r\n?/g, '\n');
            }

            function viewFor(node) {
                var content = node.querySelector('.cm-content');
                if (!content) return null;
                var EditorView = window.EditorView;
                if (EditorView && typeof EditorView.findFromDOM === 'function')
                    return EditorView.findFromDOM(content);
                // Bundled CodeMirror modules can leave the view accessible only on the content node.
                var contentView = content.cmView;
                return contentView && (contentView.view || (contentView.rootView && contentView.rootView.view));
            }

            function editorFor(node) {
                if (node.CodeMirror) {
                    var cm = node.CodeMirror;
                    var mode = cm.getOption('mode');
                    return {
                        readOnly: !!cm.getOption('readOnly'),
                        language: typeof mode === 'string' ? mode : (mode && mode.name),
                        read: function() { return cm.getValue(); },
                        write: function(code) { cm.setValue(code); }
                    };
                }
                if (node.matches('.cm-editor')) {
                    var view = viewFor(node);
                    if (!view || !view.state || !view.state.doc || typeof view.dispatch !== 'function') return null;
                    return {
                        readOnly: view.state.readOnly || !view.contentDOM || !view.contentDOM.isContentEditable,
                        read: function() { return view.state.doc.toString(); },
                        write: function(code) { view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: code } }); }
                    };
                }
                if (node.matches('.ace_editor')) {
                    var ace = node.env && node.env.editor;
                    if (!ace) return null;
                    var aceMode = ace.session && ace.session.getMode();
                    return {
                        readOnly: ace.getReadOnly(),
                        language: aceMode && aceMode.$id && aceMode.$id.split('/').pop(),
                        read: function() { return ace.getValue(); },
                        write: function(code) { ace.setValue(code, 1); }
                    };
                }
                if (node.matches('.monaco-editor')) {
                    var api = window.monaco && window.monaco.editor;
                    var monaco = api && api.getEditors && api.getEditors().find(function(editor) {
                        return editor.getDomNode() === node;
                    });
                    var model = monaco && monaco.getModel();
                    if (!model) return null;
                    return {
                        readOnly: monaco.getRawOptions().readOnly,
                        language: model.getLanguageId(),
                        read: function() { return monaco.getValue(); },
                        write: function(code) { monaco.setValue(code); }
                    };
                }
                if (!node.matches('textarea') || node.closest('.CodeMirror, .cm-editor, .ace_editor, .monaco-editor'))
                    return null;
                return {
                    readOnly: node.readOnly || node.disabled,
                    read: function() { return node.value; },
                    write: function(code) {
                        Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(node, code);
                        node.dispatchEvent(new Event('input', { bubbles: true }));
                        node.dispatchEvent(new Event('change', { bubbles: true }));
                    }
                };
            }

            function findProgramWorkspace() {
                var buttons = Array.from(document.querySelectorAll('button, [role=""button""]')).filter(programVisible);
                var run = buttons.filter(function(el) {
                    var label = programLabel(el);
                    return programRunLabels.test(label) || programBusyLabels.test(label);
                });
                if (run.length !== 1) return null;
                var editors = [];
                Array.from(document.querySelectorAll(editorSelector)).filter(programVisible).forEach(function(node) {
                    var bounds = node.getBoundingClientRect();
                    if (bounds.width < 150 || bounds.height < 72) return;
                    var editor = editorFor(node);
                    if (editor && !editor.readOnly) editors.push({ node: node, editor: editor, area: bounds.width * bounds.height });
                });
                editors.sort(function(left, right) { return right.area - left.area; });
                if (!editors.length || (editors.length > 1 && editors[0].area < editors[1].area * 1.6)) return null;
                var submit = buttons.filter(function(el) { return programSubmitLabels.test(programLabel(el)); });
                return { code: editors[0], run: run[0], submit: submit.length === 1 ? submit[0] : null, buttons: buttons };
            }

            function programStatement(workspace) {
                var root = document.querySelector('.problem__block-list');
                if (root && !root.contains(workspace.code.node) && (root.innerText || '').trim()) return root.innerText;
                var headings = document.querySelectorAll('h1, h2, h3, h4, [role=""heading""], strong, div, span');
                for (var i = 0; i < headings.length; i++) {
                    var heading = headings[i];
                    if (!/^задание\s*\d*\s*[:.]?$/i.test(programLabel(heading)) || !programVisible(heading)) continue;
                    for (var node = heading.parentElement; node && node !== document.body && !node.contains(workspace.code.node); node = node.parentElement) {
                        var text = (node.innerText || '').trim();
                        if (text.length >= 60) return text;
                    }
                }
                var aside = Array.from(document.querySelectorAll('aside, [role=""complementary""]')).find(function(node) {
                    return programVisible(node) && !node.contains(workspace.code.node) && (node.innerText || '').trim().length >= 60;
                });
                return aside ? aside.innerText : '';
            }

            function programExample(workspace) {
                var nodes = document.querySelectorAll('[data-testid*=""test-input""], [data-test-input], label, h2, h3, h4, span, div');
                for (var i = 0; i < nodes.length; i++) {
                    var heading = nodes[i];
                    var explicitInput = heading.matches('[data-testid*=""test-input""], [data-test-input]');
                    if ((!explicitInput && !/^ввод$/i.test(programLabel(heading))) || !programVisible(heading)) continue;
                    for (var root = explicitInput ? heading : heading.parentElement; root &&
                        !root.contains(workspace.code.node) && !root.contains(workspace.run); root = root.parentElement) {
                        var sample = root.matches(editorSelector + ', pre') ? root : root.querySelector(editorSelector + ', pre');
                        if (!sample) continue;
                        var editor = editorFor(sample);
                        return programText(editor ? editor.read() : sample.innerText).slice(0, 3000);
                    }
                }
                return '';
            }

            function readProgramTask() {
                var workspace = findProgramWorkspace();
                if (!workspace) return null;
                var code = workspace.code;
                var language = code.node.getAttribute('data-language') || code.editor.language || '';
                if (/^(plain[ -]?text|text|null)$/i.test(language)) language = '';
                var statuses = Array.from(document.querySelectorAll('[role=""status""], [role=""alert""], [aria-live], [data-test-result], [data-testid*=""test-result""]'))
                    .filter(programVisible).map(programLabel).join('\n');
                var failed = /ошибка (выполнения|компиляции)|неверный (ответ|вывод)|тест.{0,30}не пройден/i.test(statuses);
                return {
                    url: location.href,
                    questionText: (programStatement(workspace).split(/Если ты вставляешь в редактор/i)[0] || '').trim().slice(0, 6000),
                    programExample: programExample(workspace),
                    isProgramTask: true,
                    hasSubmit: !!workspace.submit,
                    canRunProgram: !!enabledProgramButton(workspace.run) && programRunLabels.test(programLabel(workspace.run)),
                    canSubmitProgram: !!enabledProgramButton(workspace.submit),
                    programTestsFailed: failed,
                    isCorrectBanner: !failed && (/этот ответ правильный|ответ принят|^правильно$/im.test(statuses) ||
                        Array.from(document.querySelectorAll('.marker_theme_correct')).some(programVisible)),
                    isErrorBanner: /ответ неверный|^неправильно$/im.test(statuses) ||
                        Array.from(document.querySelectorAll('.marker_theme_incorrect')).some(programVisible),
                    hasNext: workspace.buttons.some(function(el) { return enabledProgramButton(el) && /^(дальше|далее|продолжить)$/i.test(programLabel(el)); }),
                    hasFinish: workspace.buttons.some(function(el) { return enabledProgramButton(el) && /^завершить/i.test(programLabel(el)); }),
                    hasRetry: workspace.buttons.some(function(el) { return enabledProgramButton(el) && /^ещ[ёе] раз$/i.test(programLabel(el)); }),
                    controls: [{ index: 0, kind: 'code', label: language ? 'Редактор кода (' + language + ')' : 'Редактор кода', value: programText(code.editor.read()), checked: false }],
                    markers: [marker(code.node, 'control', 0)]
                };
            }
";

        private async Task<string> ApplyProgramAsync(PageTaskState state, string code, CancellationToken ct)
        {
            const string script = @"(function(expected, replacement, selector) {" + MarkerScript + ProgramEditorScript + @"
                var workspace = findProgramWorkspace();
                if (!workspace) return false;
                var code = workspace.code;
                if (marker(code.node, 'control', 0).selector !== selector || programText(code.editor.read()) !== expected)
                    return false;
                code.editor.write(replacement);
                return programText(code.editor.read()) === replacement;
            })";
            string source = code.Replace("\r\n", "\n").Replace('\r', '\n');
            string args = _json.Serialize(state.Controls[0].Value) + ", " + _json.Serialize(source) + ", " +
                _json.Serialize(state.Markers[0].Selector);
            object applied = await _cdp.EvaluateAsync(script + "(" + args + ")", state.TargetContextId, ct).ConfigureAwait(false);
            if (!(applied is bool) || !(bool)applied)
                throw new InvalidOperationException("Код изменился или редактор не принял программу. Запуск отменён.");
            return "код";
        }
    }
}
