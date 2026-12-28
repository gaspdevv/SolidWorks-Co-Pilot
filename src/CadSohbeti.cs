using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Web.Script.Serialization;

namespace Pronom.Copilot.Odoo
{
    public static class CadSohbeti
    {
        const string NoPlan = "İşlem uygulanmadı. ";
        const int MaxTurns = 5;
        const int MaxHistoryText = 1200;
        static readonly ConditionalWeakTable<object, Conversation> Conversations =
            new ConditionalWeakTable<object, Conversation>();
        static readonly object TimingLock = new object();

        sealed class Conversation
        {
            internal readonly Queue<object> Turns = new Queue<object>();
            internal string Channel;
            internal KalinlikTaslagi ThicknessDraft;
        }

        public static object Plan(object planner, int provider, string model, string command, string context)
        {
            var conversation = Current(planner, provider, model);
            var stopwatch = Stopwatch.StartNew();
            var draft = conversation.ThicknessDraft;
            conversation.ThicknessDraft = null;
            if (draft != null && draft.TryUpdate(planner, command, context, out var local, out var updated)) {
                conversation.ThicknessDraft = updated;
                WriteTiming("Plan/LocalThickness", local is string ? "clarification" : "ok", stopwatch.ElapsedMilliseconds);
                return RememberReply(conversation, command, local);
            }
            if (draft != null)
                WriteTiming("Plan/ThicknessDraft", draft.Context == context ? "fallback" : "context_changed", stopwatch.ElapsedMilliseconds);
            string input = Compose(conversation, command);
            object result;
            try {
                result = Invoke(planner, "Plan", provider, model, input, context);
            }
            catch (InvalidOperationException error) when (error.Message.StartsWith(NoPlan, StringComparison.Ordinal)) {
                return Clarify(conversation, command, context, error);
            }
            catch (InvalidOperationException error) when (IsPlanValidation(error)) {
                string repair = input + "\n\n<cad_validation_error>" +
                    new JavaScriptSerializer().Serialize(Limit(error.Message)) + "</cad_validation_error>";
                try {
                    result = Invoke(planner, "Plan", provider, model, repair, context);
                }
                catch (InvalidOperationException retry) when (retry.Message.StartsWith(NoPlan, StringComparison.Ordinal)) {
                    return Clarify(conversation, command, context, retry);
                }
                catch (InvalidOperationException retry) when (IsPlanValidation(retry)) {
                    const string help = "Talebi güvenilir bir SolidWorks planına çeviremedim. İstediğin ilk işlemi veya değiştirmek istediğin ölçüyü belirtir misin?";
                    Remember(conversation, command, help, "clarification");
                    return help;
                }
            }
            conversation.ThicknessDraft = KisaCadPlani.LatestDraft;
            KisaCadPlani.LatestDraft = null;
            if (conversation.ThicknessDraft != null) {
                conversation.ThicknessDraft.Context = context;
                WriteTiming("Plan/ThicknessDraft", "ready", 0);
            }
            return RememberReply(conversation, command, result);
        }

        public static object Ask(object planner, int provider, string model, string command, string context)
        {
            var conversation = Current(planner, provider, model);
            var answer = (string)Invoke(planner, "Ask", provider, model, Compose(conversation, command), context);
            Remember(conversation, command, answer, "answer");
            return answer;
        }

        static Conversation Current(object planner, int provider, string model)
        {
            var conversation = Conversations.GetValue(planner, _ => new Conversation());
            var channel = provider + "/" + model;
            if (conversation.Channel != channel) {
                conversation.Turns.Clear();
                conversation.ThicknessDraft = null;
                conversation.Channel = channel;
            }
            return conversation;
        }

        static string Compose(Conversation conversation, string command)
        {
            if (conversation.Turns.Count == 0)
                return command;
            return "<conversation_history>\n" + new JavaScriptSerializer().Serialize(conversation.Turns.ToArray()) +
                "\n</conversation_history>\n\n<latest_user_message>\n" + command + "\n</latest_user_message>";
        }

        static string Clarify(Conversation conversation, string command, string context, InvalidOperationException error)
        {
            if (error is KalinlikSorusu question) {
                conversation.ThicknessDraft = question.Draft;
                question.Draft.Context = context;
                WriteTiming("Plan/ThicknessDraft", "awaiting_thickness", 0);
            }
            string message = error.Message.Substring(NoPlan.Length).Trim();
            if (message.Length == 0 || message.StartsWith("AI bir neden bildirmedi.", StringComparison.Ordinal))
                message = "Hangi parçayı veya özelliği oluşturmak istediğini ve gerekli ana ölçüleri belirtir misin?";
            Remember(conversation, command, message, "clarification");
            return message;
        }

        static object RememberReply(Conversation conversation, string command, object result)
        {
            if (result is string question)
                Remember(conversation, command, question, "clarification");
            else {
                var describe = result.GetType().GetMethod("Describe", Type.EmptyTypes);
                Remember(conversation, command, (string)describe.Invoke(result, null), "proposed_plan");
            }
            return result;
        }

        static bool IsPlanValidation(InvalidOperationException error) =>
            error.Message.StartsWith("Planın ", StringComparison.Ordinal) ||
            error.Message.StartsWith("AI çok uzun bir plan döndürdü", StringComparison.Ordinal);

        static void Remember(Conversation conversation, string command, string answer, string kind)
        {
            if (conversation.Turns.Count == MaxTurns)
                conversation.Turns.Dequeue();
            conversation.Turns.Enqueue(new { user = Limit(command), assistant = Limit(answer), kind });
        }

        static string Limit(string value) =>
            value != null && value.Length > MaxHistoryText ? value.Substring(0, MaxHistoryText) + "…" : value ?? "";

        static object Invoke(object planner, string name, int provider, string model, string command, string context)
        {
            var method = planner.GetType().GetMethod(name);
            var providerType = method.GetParameters()[0].ParameterType;
            string status = "ok";
            var timer = Stopwatch.StartNew();
            try {
                KisaCadPlani.LatestDraft = null;
                return method.Invoke(planner, new[] { Enum.ToObject(providerType, provider), model, command, context });
            }
            catch (TargetInvocationException error) when (error.InnerException != null) {
                var failure = error.InnerException as InvalidOperationException;
                status = failure?.Message.StartsWith(NoPlan, StringComparison.Ordinal) == true ? "clarification" :
                    failure != null && IsPlanValidation(failure) ? "validation" : "error";
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
            finally {
                WriteTiming(name + "/" + Enum.GetName(providerType, provider), status, timer.ElapsedMilliseconds);
            }
        }

        public static string MeasureContext(object controller)
        {
            var timer = Stopwatch.StartNew();
            try {
                return (string)controller.GetType().GetMethod("GetContext", Type.EmptyTypes).Invoke(controller, null);
            }
            catch (TargetInvocationException error) when (error.InnerException != null) {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
            finally {
                WriteTiming("SolidWorksContext", "-", timer.ElapsedMilliseconds);
            }
        }

        static void WriteTiming(string stage, string status, long elapsedMs)
        {
            try {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolidWorksCopilot");
                var file = Path.Combine(directory, "cad-performance.log");
                lock (TimingLock) {
                    Directory.CreateDirectory(directory);
                    string line = $"{DateTime.UtcNow:O} {stage} {status} {elapsedMs} ms" + Environment.NewLine;
                    if (File.Exists(file) && new FileInfo(file).Length >= 256 * 1024)
                        File.WriteAllText(file, line);
                    else
                        File.AppendAllText(file, line);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
