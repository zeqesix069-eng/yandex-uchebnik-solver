using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace YandexSolver
{
    internal sealed class ActionPlan
    {
        public string Json { get; private set; }
        public string Preview { get; private set; }
        public string Fingerprint { get; private set; }

        public static string GetFingerprint(PageTaskState state)
        {
            string text = new JavaScriptSerializer().Serialize(new
            {
                state.Url, state.QuestionText, state.TargetContextId,
                state.HasSubmit, state.HasNext, state.HasRetry, state.HasFinish,
                state.IsCorrectBanner, state.IsErrorBanner, state.IsReorderList,
                state.IsDragImage, state.IsDragInProgress, state.DragImageSource,
                state.IsImageChoice, state.ImageChoiceSource,
                state.IsProgramTask, state.CanRunProgram, state.CanSubmitProgram, state.ProgramTestsFailed, state.ProgramExample,
                ProgramEditor = state.IsProgramTask && state.Markers.Count == 1 ? state.Markers[0].Selector : null,
                Controls = state.IsImageChoice ? state.Controls.ConvertAll(control => new TaskControl
                {
                    Index = control.Index, Kind = control.Kind, Value = control.Value, Checked = control.Checked
                }) : state.Controls,
                state.DragItems, state.DropTargets
            });
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        public static ActionPlan Create(PageTaskState state, string answer)
        {
            var fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(answer);
            if (fields == null || !fields.ContainsKey("type")) throw InvalidAnswer();
            string type = Convert.ToString(fields["type"]);
            if (state.IsImageChoice && type != "choice") throw InvalidAnswer();
            if (state.IsProgramTask && type != "inputs") throw InvalidAnswer();
            var text = new StringBuilder();
            text.AppendLine("Действия с текущим заданием:");
            if (type == "inputs")
            {
                ArrayList values = ReadArray(fields, "values");
                if (values.Count != state.Controls.Count || values.Count == 0) throw InvalidAnswer();
                for (int i = 0; i < values.Count; i++)
                {
                    if (!(values[i] is string)) throw InvalidAnswer();
                    TaskControl control = state.Controls[i];
                    if (control.Kind == "radio" || control.Kind == "checkbox") throw InvalidAnswer();
                    if (state.IsProgramTask)
                    {
                        string source = (string)values[i];
                        if (string.IsNullOrWhiteSpace(source) || source.TrimStart().StartsWith("```", StringComparison.Ordinal))
                            throw InvalidAnswer();
                        text.AppendLine("Заполнить редактор следующим кодом:").AppendLine().AppendLine(source);
                        continue;
                    }
                    text.AppendLine((control.Kind == "dropdown" || control.Kind == "select" ? "Выбрать в списке " : "Заполнить поле ") +
                        (i + 1) + " «" + control.Label + "»: «" + Convert.ToString(values[i]) + "»");
                }
            }
            else if (type == "choice")
            {
                ArrayList indices = ReadArray(fields, "indices");
                if (indices.Count == 0) throw InvalidAnswer();
                var selected = new HashSet<int>();
                foreach (object value in indices)
                {
                    int index = ReadIndex(value, state.Controls.Count);
                    if (state.Controls[index].Kind != "radio" && state.Controls[index].Kind != "checkbox") throw InvalidAnswer();
                    if (!selected.Add(index)) throw InvalidAnswer();
                    text.AppendLine(state.IsImageChoice ? "Отметить область " + (index + 1) + " на картинке." : "Выбрать вариант " + (index + 1) + " «" + state.Controls[index].Label + "»");
                }
                if (state.Controls.Exists(c => c.Kind == "radio") && selected.Count != 1) throw InvalidAnswer();
                for (int i = 0; i < state.Controls.Count; i++)
                    if (state.Controls[i].Kind == "checkbox" && state.Controls[i].Checked && !selected.Contains(i))
                        text.AppendLine(state.IsImageChoice ? "Снять отметку с области " + (i + 1) + " на картинке." : "Снять отметку «" + state.Controls[i].Label + "»");
            }
            else if (type == "drag")
            {
                ArrayList moves = ReadArray(fields, "moves");
                if (moves.Count == 0) throw InvalidAnswer();
                var moved = new HashSet<int>();
                var occupied = new HashSet<int>();
                foreach (object value in moves)
                {
                    var move = value as Dictionary<string, object>;
                    if (move == null || !move.ContainsKey("itemIndex") || !move.ContainsKey("targetIndex")) throw InvalidAnswer();
                    int source = ReadIndex(move["itemIndex"], state.DragItems.Count);
                    int target = ReadIndex(move["targetIndex"], state.DropTargets.Count);
                    if (!moved.Add(source)) throw InvalidAnswer();
                    if (state.IsDragImage && !occupied.Add(target)) throw InvalidAnswer();
                    text.AppendLine("Перенести «" + state.DragItems[source].Label + "» в «" + state.DropTargets[target].Label + "»");
                }
            }
            else if (type == "reorder")
            {
                ArrayList order = ReadArray(fields, "order");
                if (!state.IsReorderList || order.Count != state.DragItems.Count || order.Count == 0) throw InvalidAnswer();
                var selected = new HashSet<int>();
                for (int i = 0; i < order.Count; i++)
                {
                    int index = ReadIndex(order[i], state.DragItems.Count);
                    if (!selected.Add(index)) throw InvalidAnswer();
                    text.AppendLine("Позиция " + (i + 1) + ": «" + state.DragItems[index].Label + "»");
                }
            }
            else throw InvalidAnswer();
            text.AppendLine(state.IsProgramTask ? "Запуск тестов и отправка ответа выполняются отдельно." :
                "Отправка ответа и переход будут показаны отдельно.");
            return new ActionPlan { Json = answer, Preview = text.ToString().TrimEnd(), Fingerprint = GetFingerprint(state) };
        }

        private static ArrayList ReadArray(Dictionary<string, object> fields, string name)
        {
            var values = fields.ContainsKey(name) ? fields[name] as ArrayList : null;
            if (values == null) throw InvalidAnswer();
            return values;
        }

        private static int ReadIndex(object value, int count)
        {
            if (!(value is int) || (int)value < 0 || (int)value >= count) throw InvalidAnswer();
            return (int)value;
        }

        private static InvalidOperationException InvalidAnswer()
        {
            return new InvalidOperationException("Ответ модели не соответствует полям задания. Действия не выполнены.");
        }
    }
}
