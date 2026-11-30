import json
import pathlib
import socket
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from ApiChecks import event, response


class FixtureServer(BaseHTTPRequestHandler):
    def do_GET(self):
        html = """<!doctype html><meta charset="utf-8"><style>body{font:20px Arial;padding:40px}input,button{font:20px Arial;padding:10px;margin:12px}details{margin:20px}</style><main class="problem__block-list"><p>Сколько будет 2 + 2?</p><label for="answer">Ответ</label><input id="answer" type="text"><details><summary>Подсказка</summary><p>Сложение чисел</p></details><button id="submit" onclick="submissions++;document.getElementById('verdict').textContent='Правильно'">Ответить</button><p id="verdict"></p></main><script>var submissions=0;</script>"""
        if self.path.startswith("/frame"):
            html = '<!doctype html><meta charset="utf-8"><iframe src="/task" style="width:900px;height:650px;border:0"></iframe>'
        if self.path.startswith("/imageframe"):
            html = '<!doctype html><meta charset="utf-8"><body style="margin:0;padding:260px 35px;min-height:1900px"><iframe src="/imagechoice" style="width:650px;height:420px;border:3px solid #ccc"></iframe>'
        if self.path.startswith("/dragimage"):
            data = pathlib.Path(__file__).with_name("DragImage.html").read_bytes()
        elif self.path.startswith("/imagechoice"):
            data = pathlib.Path(__file__).with_name("ImageChoice.html").read_bytes()
        elif self.path.startswith("/programtask"):
            data = pathlib.Path(__file__).with_name("ProgramTask.html").read_bytes()
        else:
            data = html.encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.requests.append(body)
        explanation = "explanation" in body.get("instructions", "")
        answer = {"explanation": "Сложите 2 и 2. Получится 4. Проверьте сложением единиц."} if explanation else {"type": "inputs", "values": ["4"]}
        if not explanation and "Перетаскиваемые карточки" in json.dumps(body, ensure_ascii=False):
            answer = {"type": "drag", "moves": [{"itemIndex": index, "targetIndex": slot}
                      for index, slot in enumerate([1, 2, 3, 4, 7, 8, 0, 9, 10])]}
        if not explanation and "Области для выбора на картинке" in json.dumps(body, ensure_ascii=False):
            answer = {"type": "choice", "indices": [0, 4, 8]}
        if not explanation and "полный исходный код" in json.dumps(body, ensure_ascii=False):
            contents = json.dumps(body, ensure_ascii=False)
            assert "Сравните тактовые частоты" in contents and "3600" in contents and "1.02" in contents
            answer = {"type": "inputs", "values": ["input()\nprint(float(input()) / float(input()))"]}
        stream = event("response.reasoning_summary_text.delta", delta="Краткое резюме: проверка сложения.")
        stream += event("response.reasoning_text.delta", delta="hidden reasoning")
        stream += event("response.completed", response=response(json.dumps(answer, ensure_ascii=False)))
        data = stream.encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, format, *args):
        pass


server = ThreadingHTTPServer(("127.0.0.1", 0), FixtureServer)
server.requests = []
thread = threading.Thread(target=server.serve_forever, daemon=True)
thread.start()
with socket.socket() as reservation:
    reservation.bind(("127.0.0.1", 0))
    cdp_port = reservation.getsockname()[1]
directory = pathlib.Path(sys.argv[2])
settings = directory / "settings.ini"
settings.write_text(f"provider=Custom\nbase_url=http://127.0.0.1:{server.server_port}/v1/responses\napi_key=local-test-token\nmodel=test-model\ncdp_port={cdp_port}\nconfirm_actions=True\nauto_advance=False\nretry_on_wrong=False\nmax_steps=1\nsubmit_delay_ms=0\nportable_mode=True\nboss_hotkey=False\n", encoding="utf-8")
profile = pathlib.Path(tempfile.mkdtemp(prefix="edutools-ui-profile-", dir=directory))
browser = subprocess.Popen([sys.argv[1], "--headless=new", "--disable-gpu", "--no-first-run", "--disable-background-networking", f"--remote-debugging-port={cdp_port}", f"--user-data-dir={profile}", f"http://127.0.0.1:{server.server_port}/task"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    deadline = time.monotonic() + 20
    while True:
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{cdp_port}/json", timeout=1) as reply:
                targets = json.load(reply)
                if any(target.get("type") == "page" for target in targets):
                    break
        except (OSError, ValueError):
            if time.monotonic() > deadline:
                raise TimeoutError("Test browser CDP did not start")
        time.sleep(0.1)
    result = subprocess.run([str(directory / "edutools-ui-checks.exe"), str(cdp_port), str(directory), f"http://127.0.0.1:{server.server_port}/task"], cwd=directory, timeout=300)
    if result.returncode:
        raise SystemExit(result.returncode)
    assert all(request["model"] == "test-model" for request in server.requests)
    print(f"PASS: UI fixture used {len(server.requests)} loopback model requests and isolated browser profile")
finally:
    browser.terminate()
    browser.wait(timeout=15)
    server.shutdown()
    server.server_close()
    thread.join()
