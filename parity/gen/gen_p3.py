import asyncio
import ipaddress
import json
import sys
from urllib.parse import urljoin, urlsplit

sys.path.insert(0, sys.argv[1])

import agent
import decide
import watch
import llm
import progress
import screen
import services
import webtools


class Res:
    def __init__(self, status, body, kind="application/json"):
        self.status = status
        self.body = body
        self.content_type = kind

    async def __aenter__(self):
        return self

    async def __aexit__(self, *exc):
        return False

    async def json(self):
        return json.loads(self.body)

    async def read(self):
        return self.body


class Session:
    def __init__(self, status=200, body=b'{"message": {"role": "assistant", "content": "hi"}, "eval_count": 30, "eval_duration": 1500000000, "prompt_eval_count": 7, "total_duration": 2345678901, "model": "m"}', kind="application/json"):
        self.sent = []
        self.status = status
        self.body = body
        self.kind = kind

    def post(self, url, json=None, headers=None, timeout=None):
        self.sent.append({"method": "POST", "url": url, "body": __import__("json").dumps(json), "headers": headers})
        return Res(self.status, self.body, self.kind)

    def request(self, method, url, timeout=None, **kw):
        body = __import__("json").dumps(kw["json"]) if "json" in kw else None
        self.sent.append({"method": method, "url": url, "body": body, "headers": kw.get("headers"), "data": None if kw.get("data") is None else len(kw["data"])})
        return Res(self.status, self.body, self.kind)


def run(coro):
    return asyncio.run(coro)


def ollama_cases():
    out = []
    msgs = [{"role": "system", "content": "be nice \U0001f43e é"}, {"role": "user", "content": "mia: hi \"there\"\n\\ok"}]
    tools = [{"type": "function", "function": {"name": "react", "description": "x", "parameters": {"type": "object", "properties": {"emoji": {"type": "string"}}, "required": ["emoji"]}}}]
    for kw in ({}, {"tools": tools}, {"think": True}, {"think": False, "max_tokens": 4}, {"temperature": 1.05, "tools": tools}, {"temperature": 0.95, "max_tokens": 300, "think": False}, {"tools": []}, {"max_tokens": 0}):
        s = Session()
        c = llm.OllamaClient("http://x:11434/", "qwen3:8b", session=s)
        reply = run(c.chat(msgs, **kw))
        out.append({"kw": {k: v for k, v in kw.items()}, "sent": s.sent, "reply": reply, "stats": c.last_stats})
    s = Session()
    c = llm.OllamaClient("http://x:11434", "m", session=s, keep_alive="5m", num_ctx=4096)
    run(c.load())
    run(c.unload())
    out.append({"kw": "load_unload", "sent": s.sent})
    return out


def ollama_errors():
    out = []
    for status, body in ((404, b'{"error": "model \'m\' not found"}'), (200, b'{"done": true}'), (500, b'{"error": "x", "n": [1, 2.5, null, true]}')):
        c = llm.OllamaClient("http://x", "m", session=Session(status, body))
        try:
            run(c.chat([]))
            out.append({"status": status, "body": body.decode(), "error": None})
        except llm.LLMError as err:
            out.append({"status": status, "body": body.decode(), "error": str(err)})
    return out


def stats_cases():
    out = []
    for body in ({}, {"eval_count": 10, "eval_duration": 0}, {"eval_count": "12", "eval_duration": "3000000000", "total_duration": 1999999999}, {"eval_count": 7.9, "eval_duration": 2e9, "model": ""}, {"eval_count": "x"}):
        c = llm.OllamaClient("http://x", "m")
        c.note(body)
        out.append({"body": body, "stats": c.last_stats})
    return out


def deepseek():
    s = Session(body=b'{"choices": [{"message": {"role": "assistant", "content": "  forty two\\n"}}]}')
    c = llm.DeepSeekClient("sk-1", "https://api.deepseek.com/", session=s)
    answer = run(c.ask("what is 6*7 é?"))
    out = {"sent": s.sent, "answer": answer}
    errs = []
    for status, body in ((401, b'{"error": {"message": "bad key"}}'), (200, b'{"choices": []}')):
        try:
            run(llm.DeepSeekClient("k", session=Session(status, body)).ask("q"))
            errs.append(None)
        except llm.LLMError as err:
            errs.append(str(err))
    try:
        run(llm.DeepSeekClient("").ask("q"))
    except llm.LLMError as err:
        errs.append(str(err))
    out["errors"] = errs
    return out


def service_cases():
    out = []
    s = Session(body=b"png")
    img = services.ImageClient("http://img/", session=s)
    run(img.generate("a cat \U0001f431", self_portrait=True, refs=["a", "b", "c", "d", "e"], ref_scale=1))
    run(img.generate("y", width=1024, height=768, refs=[], ref_scale=0.3))
    run(img.load())
    run(img.unload())
    tts = services.TTSClient("http://tts", session=s)
    run(tts.speak("hi"))
    run(tts.speak("hi", tune={"pitch": 1, "tempo": None, "length": "0.9"}))
    tts.tuning = lambda: {"tempo": 1.25}
    run(tts.speak("yo"))
    out.append({"sent": s.sent})
    errs = []
    for status, body in ((500, b"CUDA out of memory \xff\x00 " + b"x" * 300), (404, b"nope"), (422, b"it's \"bad\"")):
        try:
            run(services.ImageClient("http://img", session=Session(status, body, "text/plain")).generate("p"))
        except services.ServiceError as err:
            errs.append({"text": str(err), "status": err.status})
    out.append({"errors": errs})
    return out


def text_call_cases():
    names = {"reply_to", "send_message", "react"}
    raws = [
        'reply_to\n{"name": "reply_to", "arguments": {"message_id": 5, "text": "hey"}}',
        "just chatting {not json}",
        '{"name": "wipe", "arguments": {}}',
        'react {"message_id": 5, "emoji": "x"}',
        '<tool_call>{"name": "react", "arguments": {"message_id": 1, "emoji": "\U0001f62d"}}</tool_call>',
        'react\n</tool_call>\n{"name": "react", "arguments": {"message_id": 500, "emoji": "\U0001f62d"}}\n</tool_call>',
        'ok <tool_call>{"name": "react", "arguments": {"emoji": "a"}}</tool_call> and <tool_call>{"name": "send_message", "arguments": {"text": "b"}}</tool_call> {bad} {"name": "nope"}',
        '<tool_call>{"name": "reply_to"}</tool_call> é\U0001f600 {"name": "send_message", "arguments": null}',
        '{"name": "react", "message_id": 3, "emoji": "y"}',
        '{"arguments": {"text": "z"}}',
        'send_message {"arguments": {"text": "z"}, "name": 5}',
        "",
        None,
        "[1, 2]",
        '<tool_call>[{"name": "react"}]</tool_call>',
    ]
    return [{"text": t, "one": agent.text_call(t, names), "many": agent.text_calls(t, names)} for t in raws]


def decide_cases():
    d = decide.Decider(None)
    out = []
    for transcript, hint in (("mia: hi", ""), ("\n".join("joe: line %d" % i for i in range(30)), "be quiet"), ("  a: 1\r\nb: 2\n\n", ""), ("x y", "")):
        out.append({"transcript": transcript, "hint": hint, "messages": d.messages(transcript, hint)})
    return out


def line_cases():
    snaps = [None, [], {"phase": "loading", "percent": 42}, {"phase": "generating", "percent": 57.9}, {"phase": "loading", "percent": 250}, {"phase": "loading", "percent": -3},
             {"phase": "idle"}, {"phase": "loading", "percent": "12"}, {"phase": "loading", "percent": "x"}, {"phase": "generating"}, {"phase": "loading", "percent": True}, {"phase": "loading", "percent": [1]}]
    return [{"snap": s, "line": progress.line(s, "sfw")} for s in snaps]


def url_cases():
    urls = ["https://example.com/page", "http://example.com:80/", "http://93.184.216.34/", "ftp://example.com/x", "file:///etc/passwd", "javascript:alert(1)",
            "http://example.com:8080/", "http://user:pw@example.com/", "http://[::1]/", "http://[::ffff:127.0.0.1]/", "HTTP://Example.COM./A?b#c", "http://example.com:99999/",
            "http://example.com:abc/", "http://[bad/", "//example.com/x", "  https://example.com/x  ", "http://@example.com/", "http://exa\tmple.com/", "https://[2001:db8::1]:443/",
            "http://example.com:/", "mailto:x@y.z", "http://%41.com/"]
    out = []
    for u in urls:
        row = {"url": u}
        try:
            p = urlsplit(u.strip())
            row.update(scheme=p.scheme, netloc=p.netloc, hostname=p.hostname, username=p.username, password=p.password)
            try:
                row["port"] = p.port
            except ValueError as err:
                row["port_error"] = str(err)
        except ValueError as err:
            row["error"] = str(err)
        out.append(row)
    return out


def join_cases():
    pairs = [("https://example.com/a", "/b"), ("https://example.com/a/b/c", "../d"), ("https://example.com/a/b/c", "d?x=1"), ("https://example.com/a?q", "?z"), ("https://example.com/a?q#f", "#g"),
             ("https://example.com/a", "http://evil.example/"), ("https://example.com/a", "//other.example/x"), ("https://example.com/0", "/1"), ("https://example.com", "x"),
             ("https://example.com/a/", "./"), ("https://example.com/a/b", "../../../x"), ("https://example.com/a/b", ".."), ("http://x.com/a", "https:/b")]
    return [{"base": b, "url": u, "joined": urljoin(b, u)} for b, u in pairs]


def ip_cases():
    ips = ["93.184.216.34", "10.0.0.5", "127.0.0.1", "169.254.169.254", "::ffff:192.168.1.1", "::1", "100.64.0.1", "0.0.0.0", "192.0.0.9", "192.0.0.1", "224.0.0.1", "8.8.8.8",
           "2606:4700::1111", "fe80::1%eth0", "ff02::1", "2001:db8::1", "2001:4:112::1", "1.2.3", "01.2.3.4", "1.2.3.256", "", "abc", "::", "64:ff9b::1.2.3.4", "172.32.0.1", "172.16.5.4"]
    out = []
    for ip in ips:
        try:
            ipaddress.ip_address(ip)
            literal = True
        except ValueError:
            literal = False
        out.append({"ip": ip, "public": webtools.public(ip), "literal": literal})
    return out


def misc():
    return {
        "rules": agent.RULES,
        "decide_prompt": decide.PROMPT,
        "shots": decide.SHOTS,
        "untrusted": webtools.UNTRUSTED,
        "nsfw": webtools.NSFW.pattern,
        "agent_ua": webtools.AGENT,
        "scale": screen.SCALE,
        "clamp": [[repr(v), screen.clamp_seconds(v)] for v in (0, 1, 3, 8, 15, 99, "7", "7.9", " 4 ", "junk", None, 2.5, True, "1e1", "-5")],
        "norm": [[n, watch.norm(n)] for n in ("Mia", " ned ", "bad name", "a" * 65, "x@y.z", "", None, "é", "MIA_01-x")],
        "wake_lines": ["Waking up my brain... %ds" % 3.7, "Brain's awake (%ds)" % 12],
    }


print(json.dumps({
    "ollama": ollama_cases(),
    "ollama_errors": ollama_errors(),
    "stats": stats_cases(),
    "deepseek": deepseek(),
    "services": service_cases(),
    "text_calls": text_call_cases(),
    "decide": decide_cases(),
    "lines": line_cases(),
    "urls": url_cases(),
    "joins": join_cases(),
    "ips": ip_cases(),
    "misc": misc(),
}, ensure_ascii=True, indent=1))
