import ctypes
import json
import sys
import threading
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class ApiServer(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.requests.append((self.path, dict(self.headers), body))
        status, kind, reply = self.server.replies.popleft()
        encoded = reply.encode("utf-8") if isinstance(reply, str) else json.dumps(reply, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(encoded)))
        self.end_headers()
        if kind == "text/event-stream":
            for byte in encoded:
                self.wfile.write(bytes([byte]))
            self.wfile.flush()
        else:
            self.wfile.write(encoded)

    def log_message(self, format, *args):
        pass


def response(answer, summary=None, status="completed"):
    output = [{"type": "message", "content": [{"type": "output_text", "text": answer}]}]
    if summary:
        output.insert(0, {"type": "reasoning", "summary": [{"type": "summary_text", "text": summary}]})
    return {"status": status, "output": output}


def event(kind, **fields):
    return "data: " + json.dumps({"type": kind, **fields}, ensure_ascii=False) + "\r\n\r\n"


def run(path):
    server = ThreadingHTTPServer(("127.0.0.1", 0), ApiServer)
    server.requests = []
    server.replies = deque()
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    dll = ctypes.CDLL(path)
    callback_type = ctypes.CFUNCTYPE(None, ctypes.c_char_p, ctypes.c_char_p)
    solve = dll.ys_solve_task_observed
    solve.argtypes = [ctypes.c_char_p] * 7 + [ctypes.c_double, ctypes.c_void_p, ctypes.c_int, callback_type]
    solve.restype = ctypes.c_int
    base = f"http://127.0.0.1:{server.server_port}"
    checks = 0
    answer = '{"type":"inputs","values":["4"]}'

    def check(condition, name):
        nonlocal checks
        if not condition:
            raise AssertionError(name)
        checks += 1

    def call(replies, endpoint="/v1/responses", image="", provider="openai", capacity=262144):
        server.requests.clear()
        server.replies.clear()
        server.replies.extend(replies)
        events = []
        observer = callback_type(lambda kind, text: events.append((kind.decode(), text.decode("utf-8"))))
        buffer = ctypes.create_string_buffer(capacity)
        values = (provider, base + endpoint, "local-test-token", "test-model", "", "Сколько 2 + 2?", image)
        rc = solve(*(value.encode("utf-8") for value in values), 0.0, buffer, capacity, observer)
        return rc, buffer.value.decode("utf-8"), list(server.requests), events

    try:
        stream = event("response.reasoning_summary_text.delta", delta="Краткое ")
        stream += event("response.reasoning_text.delta", delta="hidden reasoning")
        stream += event("response.reasoning_summary_text.delta", delta="резюме")
        stream += event("response.output_text.delta", delta="not the final answer")
        stream += event("response.completed", response=response(answer, "Краткое резюме"))
        rc, text, requests, events = call([(200, "text/event-stream", stream)])
        check(rc == 0 and text == answer, "stream returns completed answer only")
        check("".join(text for kind, text in events if kind == "summary_delta") == "Краткое резюме", "UTF-8 reasoning summary streamed separately")
        check(all("hidden reasoning" not in text for _, text in events), "raw internal reasoning is never exposed")
        check(requests[0][2]["stream"] is True and requests[0][2]["reasoning"] == {"summary": "auto"}, "observed Responses requests summaries and streaming")
        check(next(text for kind, text in events if kind == "request") == base + "/v1/responses", "diagnostic endpoint matches actual request")
        diagnostic = json.loads(next(text for kind, text in events if kind == "http_complete"))
        check(diagnostic["status"] == 200 and diagnostic["milliseconds"] >= 0, "actual status and elapsed milliseconds reported")
        rc, text, requests, events = call([(200, "application/json", response(answer))])
        check(rc == 0 and text == answer and not any(kind.startswith("summary") for kind, _ in events), "providers without summaries remain supported")
        rc, text, requests, events = call([(200, "text/event-stream", event("response.incomplete", response=response("partial", status="incomplete")))])
        check(rc != 0 and "did not complete" in text, "incomplete stream rejected")
        rc, text, requests, events = call([(200, "text/event-stream", event("response.output_text.delta", delta=answer))])
        check(rc != 0, "stream without completion cannot execute partial answer")
        rc, text, requests, events = call([
            (400, "application/json", {"error": {"message": "reasoning summary unsupported"}}),
            (200, "application/json", response(answer)),
        ])
        check(rc == 0 and len(requests) == 2 and "reasoning" not in requests[1][2], "unsupported summary option retried without it")
        check(sum(kind == "http_complete" for kind, _ in events) == 2, "all retry durations are observable")
        rc, text, requests, events = call([(403, "application/json", {"error": {"message": "client not allowed"}})], image="aW1hZ2U=")
        check(rc != 0 and len(requests) == 1 and "403" in text, "client denial is not retried without image")
        rc, text, requests, events = call([
            (400, "application/json", {"error": {"message": "image unsupported"}}),
            (200, "application/json", response(answer)),
        ], image="aW1hZ2U=")
        check(rc == 0 and len(requests) == 2 and len(requests[1][2]["input"][0]["content"]) == 1, "text fallback is explicit and removes image")
        gemini = {"candidates": [{"content": {"parts": [{"text": answer}]}}]}
        rc, text, requests, events = call([(200, "application/json", gemini)], endpoint="/v1beta", provider="gemini")
        check(rc == 0 and requests[0][0].endswith("?key=local-test-token"), "Gemini key query reaches actual request path")
        rc, text, requests, events = call([(200, "application/json", response(answer))], capacity=24)
        check(rc != 0, "oversized answer does not silently truncate into executable JSON")
        print(f"PASS: {checks} observed HTTP and SSE checks; traffic stayed on loopback")
    finally:
        server.shutdown()
        server.server_close()
        thread.join()


if __name__ == "__main__":
    run(sys.argv[1])
