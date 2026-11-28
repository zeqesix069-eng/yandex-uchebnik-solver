#include <cstdlib>
#include <iostream>
#include "../SolverCore/SolverCore.cpp"

static std::string summary;

static void __cdecl recordProgress(const char* type, const char* value) {
    if (std::string(type) == "summary_delta") summary += value;
}

int main() {
    int passed = 0;
    auto check = [&](bool condition, const char* name) {
        if (!condition) {
            std::cerr << "FAIL: " << name << '\n';
            std::exit(1);
        }
        ++passed;
    };
    std::string text;
    check(extractResponseText(R"({"status":"completed","output":[{"type":"reasoning","summary":[{"type":"summary_text","text":"summary only"}]},{"type":"message","content":[{"type":"output_text","text":"{\"answer\":42}"}]}]})", text) && text == "{\"answer\":42}", "summary never becomes an answer");
    check(extractTypedResponseText(R"({"status":"completed","output":[{"type":"reasoning","summary":[{"type":"summary_text","text":"summary only"}]},{"type":"message","content":[{"type":"output_text","text":"answer only"}]}]})", text, "summary_text") && text == "summary only", "summary is collected separately");
    check(extractResponseText(R"({"output":[{"content":[{"text":"one","type":"output_text"},{"type":"output_text","text":"two"}],"type":"message"}]})", text) && text == "onetwo", "ordered text parts and reordered fields");
    check(extractResponseText(R"({"output":[{"type":"message","content":[{"type":"output_text","text":"\u041e\u0442\u0432\u0435\u0442 \ud83d\ude00"}]}]})", text) && text == "Ответ 😀", "unicode and surrogate pairs");
    check(!extractResponseText(R"({"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"partial"}]}]})", text), "incomplete generation cannot be applied");
    check(!extractResponseText(R"({"output":[{"type":"message","content":[{"type":"refusal","refusal":"no"}]}]})", text), "refusal is not an answer");
    check(!extractResponseText(R"({"output":null,"metadata":[{"type":"output_text","text":"wrong"}]})", text), "metadata does not substitute for output");
    check(!extractResponseText(R"({"output":[{"type":"reasoning","content":[{"type":"output_text","text":"not an answer"}]}]})", text), "reasoning item cannot impersonate a message");
    check(!extractResponseText("{\"output\":[{\"type\":\"output_text\",\"text\":\"truncated", text), "truncated JSON is rejected");
    check(isXingchiUrl("https://API.XINGCHIAPI.COM:443/v1/responses"), "exact hostname is case insensitive");
    check(!isXingchiUrl("https://api.xingchiapi.com.attacker.test/v1"), "hostname suffix does not enable client identity");
    check(!isXingchiUrl("https://attacker.test/api.xingchiapi.com/v1"), "path does not enable client identity");
    ResponseStream stream;
    stream.progress = recordProgress;
    std::string events = ": ping\r\ndata: {\"type\":\"response.reasoning_summary_text.delta\",\"delta\":\"Краткое резюме\"}\r\n\r\n"
        "data: {\"type\":\"response.reasoning_text.delta\",\"delta\":\"hidden reasoning\"}\n\n"
        "data: {\"type\":\"response.output_text.delta\",\"delta\":\"partial answer\"}\n\n"
        "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"done\"}]}]}}\n\n";
    for (char byte : events) stream.append(std::string(1, byte));
    check(summary == "Краткое резюме", "only provider summary deltas are exposed across byte boundaries");
    check(extractResponseText(stream.response, text) && text == "done", "final answer comes from completed event only");
    check(stream.error.empty(), "complete stream has no error");
    ResponseStream failed;
    failed.append("data: {\"type\":\"response.incomplete\"}\n\n");
    check(!failed.error.empty() && failed.response.empty(), "incomplete stream has no executable answer");
    check(jsonObjectAt("{\"value\":{\"text\":\"} { \\\"\"}}", 9) == "{\"text\":\"} { \\\"\"}", "event object extraction respects quoted delimiters");
    std::cout << "PASS: " << passed << " native response and stream checks\n";
}
